// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.Client.Offline.Models;
using CommunityToolkit.Datasync.Client.Offline.Operations;
using CommunityToolkit.Datasync.Client.Serialization;
using CommunityToolkit.Datasync.Client.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CommunityToolkit.Datasync.Client.Offline.OperationsQueue;

/// <summary>
/// The operations queue is a list of pending changes that have not
/// been sent to the remote service yet.
/// </summary>
internal class OperationsQueueManager : IOperationsQueueManager
{
    /// <summary>
    /// A lock object for locking against concurrent changes to the queue.
    /// </summary>
    private readonly Lock pushlock = new();

    /// <summary>
    /// The maximum number of times a <see cref="ConflictResolutionResult.Merged"/> resolution is
    /// retried when the server reports another conflict.
    /// </summary>
    internal const int MaxMergeAttempts = 5;

    /// <summary>
    /// The context used for storing the operations queue.
    /// </summary>
    internal OfflineDbContext _context;

    /// <summary>
    /// The map of valid entities that can be synchronized to the service.
    /// </summary>
    internal Dictionary<string, Type> _entityMap;

    /// <summary>
    /// The offline options for the service.
    /// </summary>
    internal Lazy<OfflineOptions> _offlineOptions;

    /// <summary>
    /// A reference to the internal operations queue.  This is not synchronized to
    /// the remote service.
    /// </summary>
    internal DbSet<DatasyncOperation> OperationsQueue => this._context.DatasyncOperationsQueue;

    /// <summary>
    /// A reference to the ChangeTracker for the context.
    /// </summary>
    internal ChangeTracker ChangeTracker => this._context.ChangeTracker;

    /// <summary>
    /// Creates a new <see cref="OperationsQueueManager"/> based on the context.
    /// </summary>
    /// <param name="context">The <see cref="OfflineDbContext"/> to use for storing the operations queue.</param>
    internal OperationsQueueManager(OfflineDbContext context)
    {
        this._context = context;
        this._entityMap = GetEntityMap(context);
        this._offlineOptions = new(context.BuildDatasyncOfflineOptions);
    }

    /// <summary>
    /// Retrieves the list of changes recorded in the <see cref="ChangeTracker"/> that are
    /// in scope for the operations queue.
    /// </summary>
    /// <returns>A list of <see cref="EntityEntry"/> values.</returns>
    [SuppressMessage("Style", "IDE0305:Simplify collection initialization", Justification = "Readability")]
    internal List<EntityEntry> GetChangedEntitiesInScope()
        => ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && this._entityMap.ContainsKey(e.Metadata.Name.AsNullableEmptyString()))
            .ToList();

    /// <summary>
    /// Determines if saving the context would add anything to the operations queue.
    /// </summary>
    /// <returns><c>true</c> if there are changes for the operations queue; <c>false</c> otherwise.</returns>
    internal bool HasChangesInScope()
    {
        this._context.CheckDisposed();
        return GetChangedEntitiesInScope().Count > 0;
    }

    /// <summary>
    /// Retrieves the list of synchronizable entities that are available for datasync operations.
    /// </summary>
    /// <remarks>
    /// <para>An entity is "synchronization ready" if:</para>
    /// <para>
    /// * It is a property on this context
    /// * The property is public and a <see cref="DbSet{TEntity}"/>.
    /// * The property does not have a <see cref="DoNotSynchronizeAttribute"/> specified.
    /// * The entity type is defined in the model.
    /// * The entity type has an Id, UpdatedAt, and Version property (according to the <see cref="EntityResolver"/>).
    /// </para>
    /// </remarks>
    [SuppressMessage("Style", "IDE0305:Simplify collection initialization", Justification = "Readability")]
    internal Dictionary<string, Type> GetEntityMap(OfflineDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        Type[] modelEntities = context.Model.GetEntityTypes().Select(m => m.ClrType).ToArray();
        Type[] synchronizableEntities = context.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(IsSynchronizationEntity)
            .Select(p => p.PropertyType.GetGenericArguments()[0])
            .ToArray();
        Dictionary<string, Type> entityMap = [];

        foreach (Type entityType in synchronizableEntities)
        {
            DatasyncException.ThrowIfNullOrEmpty(entityType.FullName, $"Offline entity {entityType.Name} must be a valid reference type.");
            EntityResolver.EntityPropertyInfo propInfo = EntityResolver.GetEntityPropertyInfo(entityType);
            DatasyncException.ThrowIfNull(propInfo.UpdatedAtPropertyInfo, $"Offline entity {entityType.Name} does not have an UpdatedAt property.");
            DatasyncException.ThrowIfNull(propInfo.VersionPropertyInfo, $"Offline entity {entityType.Name} does not have a Version property.");
            entityMap.Add(entityType.FullName!, entityType);
        }

        return entityMap;
    }

    /// <summary>
    /// Retrieves the existing operation that matches an operation for the provided entity.
    /// </summary>
    /// <param name="entityEntry">The entity entry being processed.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The operation entity or null if one does not exist.</returns>
    /// <exception cref="DatasyncException">Thrown if the entity ID of the provided entity is invalid.</exception>
    internal async ValueTask<DatasyncOperation?> GetExistingOperationAsync(EntityEntry entityEntry, CancellationToken cancellationToken = default)
    {
        Type entityType = entityEntry.Metadata.ClrType;
        EntityMetadata metadata = EntityResolver.GetEntityMetadata(entityEntry.Entity, entityType);
        if (!EntityResolver.EntityIdIsValid(metadata.Id))
        {
            throw new DatasyncException($"Entity ID for type {entityType.FullName} is invalid.");
        }

        DatasyncOperation? existingOperation = await this._context.DatasyncOperationsQueue
            .SingleOrDefaultAsync(x => x.EntityType == entityType.FullName && x.ItemId == metadata.Id, cancellationToken).ConfigureAwait(false);
        return existingOperation;
    }

    /// <summary>
    /// An asynchronous process for getting the last sequence ID used by the operations queue.
    /// </summary>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The last sequence ID in use, <c>0L</c> by default.</returns>
    internal Task<long> GetLastSequenceIdAsync(CancellationToken cancellationToken = default)
        => OperationsQueue.OrderByDescending(x => x.Sequence).Select(x => x.Sequence).FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Converts an EntryEntry change from the change tracker into a <see cref="DatasyncOperation"/>
    /// </summary>
    /// <param name="entry">The entry to process.</param>
    /// <returns>The operation definition.</returns>
    internal DatasyncOperation GetOperationForChangedEntity(EntityEntry entry)
    {
        Type entityType = entry.Metadata.ClrType;
        EntityMetadata metadata = EntityResolver.GetEntityMetadata(entry.Entity, entityType);
        if (!EntityResolver.EntityIdIsValid(metadata.Id))
        {
            throw new DatasyncException($"Entity ID for type {entityType.FullName} is invalid.");
        }

        return new DatasyncOperation()
        {
            Id = Guid.NewGuid().ToString("N"),
            Kind = entry.State.ToOperationKind(),
            State = OperationState.Pending,
            EntityType = entityType.FullName.AsNullableEmptyString(),
            ItemId = metadata.Id!,
            EntityVersion = metadata.Version ?? string.Empty,
            Item = JsonSerializer.Serialize(entry.Entity, entityType, this._context.JsonSerializerOptions),
            Sequence = 0,
            Version = 0
        };
    }

    /// <summary>
    /// Counts the number of operations enqueued in the operations queue for the given
    /// entity type.
    /// </summary>
    /// <param name="entityType">The entity type being processed.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The number of operations in queue for the entity.</returns>
    public Task<int> CountOperationsInQueueAsync(Type entityType, CancellationToken cancellationToken = default)
        => this._context.DatasyncOperationsQueue
            .Where(x => x.EntityType == entityType.FullName! && x.State != OperationState.Completed)
            .CountAsync(cancellationToken);

    /// <summary>
    /// Checks that a pull can store entities of the given type without overwriting changes that have not been pushed.
    /// </summary>
    /// <param name="entityType">The entity type being processed.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>A task that completes when the check is done.</returns>
    /// <exception cref="DatasyncException">Thrown if there are pending operations for the entity type.</exception>
    internal async Task ThrowIfOperationsInQueueAsync(Type entityType, CancellationToken cancellationToken = default)
    {
        if (await CountOperationsInQueueAsync(entityType, cancellationToken).ConfigureAwait(false) > 0)
        {
            throw new DatasyncException($"There are still pending operations in queue for table '{entityType.Name}'.");
        }
    }

    /// <summary>
    /// Retrieves the list of queued operations for the service.
    /// </summary>
    /// <param name="entityTypeNames">The list of entity types that are in scope.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The list of queued operations.</returns>
    internal Task<List<DatasyncOperation>> GetQueuedOperationsAsync(List<string> entityTypeNames, CancellationToken cancellationToken = default)
        => this._context.DatasyncOperationsQueue
            .Where(x => entityTypeNames.Contains(x.EntityType) && x.State != OperationState.Completed)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// Returns the associated type for the operation queue name.
    /// </summary>
    /// <param name="fullName">The name of the type.</param>
    /// <returns>The type.</returns>
    internal Type? GetSynchronizableEntityType(string fullName)
        => this._entityMap.TryGetValue(fullName, out Type? entityType) ? entityType : null;

    /// <summary>
    /// Returns the list of types  that are "synchronizable".
    /// </summary>
    /// <returns>The list of allowed synchronizable types.</returns>
    internal IEnumerable<Type> GetSynchronizableEntityTypes()
        => this._entityMap.Values;

    /// <summary>
    /// Returns the list of types from the allowed types that are "synchronizable".
    /// </summary>
    /// <param name="allowedTypes">The list of allowed types.</param>
    /// <returns>The list of allowed synchronizable types.</returns>
    internal IEnumerable<Type> GetSynchronizableEntityTypes(IEnumerable<Type> allowedTypes)
        => allowedTypes.Where(this._entityMap.ContainsValue);

    /// <summary>
    /// Determines if the provided property is a synchronizable property.
    /// </summary>
    /// <remarks>
    /// <para>An entity is "synchronization ready" if:</para>
    /// <para>
    /// * It is a property on this context
    /// * The property is public and a <see cref="DbSet{TEntity}"/>.
    /// * The property does not have a <see cref="DoNotSynchronizeAttribute"/> specified.
    /// </para>
    /// </remarks>
    /// <param name="property">The <see cref="PropertyInfo"/> for the property to check.</param>
    /// <returns><c>true</c> if the property is synchronizable; <c>false</c> otherwise.</returns>
    internal bool IsSynchronizationEntity(PropertyInfo property)
    {
        if (property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
        {
            if (property.GetCustomAttribute<DoNotSynchronizeAttribute>() == null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Discards queued operations matching the provided predicate from the operations queue
    /// without sending them to the remote service or modifying local entities.
    /// </summary>
    /// <param name="predicate">A predicate used to select the operations to discard.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The number of operations removed from the queue.</returns>
    [SuppressMessage("Style", "IDE0305:Simplify collection initialization", Justification = "Readability")]
    internal async Task<int> DiscardOperationsAsync(Expression<Func<DatasyncOperation, bool>> predicate, CancellationToken cancellationToken = default)
    {
        this._context.CheckDisposed();
        ArgumentNullException.ThrowIfNull(predicate);

        using IDisposable operationLock = await LockManager.AcquireOperationLockAsync(cancellationToken).ConfigureAwait(false);
        using IDisposable syncLock = await LockManager.AcquireSynchronizationLockAsync(cancellationToken).ConfigureAwait(false);

        List<EntityEntry<DatasyncOperation>> trackedEntries = ChangeTracker
            .Entries<DatasyncOperation>()
            .Where(e => e.State is EntityState.Unchanged or EntityState.Modified or EntityState.Deleted)
            .ToList();

        int deletedCount = await OperationsQueue.Where(predicate).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (deletedCount > 0 && trackedEntries.Count > 0)
        {
            // Reconcile the tracker even if cancellation is requested after the database delete.
            List<string> trackedIds = trackedEntries.Select(e => e.Entity.Id).ToList();
            List<string> remainingIds = await OperationsQueue
                .Where(o => trackedIds.Contains(o.Id))
                .Select(o => o.Id)
                .ToListAsync(CancellationToken.None)
                .ConfigureAwait(false);
            HashSet<string> remaining = remainingIds.ToHashSet(StringComparer.Ordinal);
            foreach (EntityEntry<DatasyncOperation> entry in trackedEntries)
            {
                if (!remaining.Contains(entry.Entity.Id))
                {
                    entry.State = EntityState.Detached;
                }
            }
        }

        return deletedCount;
    }

    /// <summary>
    /// Pushes entities from the selected entity types to the remote service.
    /// </summary>
    /// <param name="entityTypes">The entity types in scope for this push operation.</param>
    /// <param name="pushOptions">The options to use for this push operation.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The results of the push operation (asynchronously)</returns>
    [SuppressMessage("Style", "IDE0305:Simplify collection initialization", Justification = "Readability")]
    internal async Task<PushResult> PushAsync(IEnumerable<Type> entityTypes, PushOptions pushOptions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entityTypes);
        ArgumentValidationException.ThrowIfNotValid(pushOptions, nameof(pushOptions));
        PushResult pushResult = new();

        // Ensure we are actually allowed to push an entity type.
        List<string> entityTypeNames = GetSynchronizableEntityTypes(entityTypes).Select(x => x.FullName!).ToList();
        if (entityTypeNames.Count == 0)
        {
            return pushResult;
        }

        // Automatically save any changes to the context before we continue - this will update the queue.
        _ = await this._context.SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken).ConfigureAwait(false);

        // Lock against other synchronization events.
        using IDisposable operationLock = await LockManager.AcquireOperationLockAsync(cancellationToken).ConfigureAwait(false);
        using IDisposable syncLock = await LockManager.AcquireSynchronizationLockAsync(cancellationToken).ConfigureAwait(false);

        // Determine the list of queued operations in scope.
        List<DatasyncOperation> queuedOperations = await GetQueuedOperationsAsync(entityTypeNames, cancellationToken).ConfigureAwait(false);

        // Signal we started the push operation.
        this._context.SendSynchronizationEvent(new SynchronizationEventArgs()
        {
            EventType = SynchronizationEventType.PushStarted,
            ItemsTotal = queuedOperations.Count
        });

        if (queuedOperations.Count == 0)
        {
            // Signal we ended the push operation.
            this._context.SendSynchronizationEvent(new SynchronizationEventArgs()
            {
                EventType = SynchronizationEventType.PushEnded,
                ItemsProcessed = 0,
                ItemsTotal = 0
            });
            return pushResult;
        }

        int nrItemsProcessed = 0;

        // Push things in parallel, according to the PushOptions
        QueueHandler<DatasyncOperation> queueHandler = new(pushOptions.ParallelOperations, async operation =>
        {
            ServiceResponse? response;
            try
            {
                response = await PushOperationAsync(operation, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // The caller did not cancel, so this is a request timeout (HttpClient.Timeout).  Don't let it be
                // treated as cooperative cancellation (which drops the operation silently); fail the push instead.
                throw new TimeoutException($"The push of operation '{operation.Id}' timed out.", ex);
            }

            pushResult.AddOperationResult(operation, response);
            // We can run on multiple threads, so use Interlocked to update the number of items processed.
            int newItemsProcessed = Interlocked.Increment(ref nrItemsProcessed);
            this._context.SendSynchronizationEvent(new SynchronizationEventArgs()
            {
                EventType = SynchronizationEventType.PushItem,
                ItemsProcessed = newItemsProcessed,
                ItemsTotal = queuedOperations.Count,
                PushOperation = operation,
            });
        });

        // Enqueue and process all the queued operations in scope
        queueHandler.EnqueueRange(queuedOperations);
        Exception? pushException = null;
        try
        {
            await queueHandler.WhenComplete().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Operations that completed before the failure must still be persisted (removed from the queue),
            // otherwise they would be pushed again.  The failure is re-thrown after saving.
            pushException = ex;
        }

        // Save the changes, this time we don't update the queue.
        _ = await this._context.SaveChangesAsync(acceptAllChangesOnSuccess: true, addToQueue: false, pushException is null ? cancellationToken : CancellationToken.None).ConfigureAwait(false);

        if (pushException is not null)
        {
            ExceptionDispatchInfo.Capture(pushException).Throw();
        }

        this._context.SendSynchronizationEvent(new SynchronizationEventArgs()
        {
            EventType = SynchronizationEventType.PushEnded,
            ItemsProcessed = nrItemsProcessed,
            ItemsTotal = queuedOperations.Count,
        });

        return pushResult;
    }

    /// <summary>
    /// Pushes a single operation in the context of a lock, updating the database at the same time.
    /// </summary>
    /// <param name="operation">The operation to execute.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The result of the operation.</returns>
    internal async Task<ServiceResponse?> PushOperationAsync(DatasyncOperation operation, CancellationToken cancellationToken = default)
    {
        Type entityType = GetSynchronizableEntityType(operation.EntityType)
            ?? throw new DatasyncException($"Type '{operation.EntityType}' is not a synchronizable type.");

        EntityDatasyncOptions options = this._offlineOptions.Value.GetOptions(entityType);
        ExecutableOperation op = await ExecutableOperation.CreateAsync(operation, cancellationToken).ConfigureAwait(false);
        ServiceResponse response = await op.ExecuteAsync(options, cancellationToken).ConfigureAwait(false);

        bool isSuccessful = response.IsSuccessful;
        int mergeAttempts = 0;
        while (response.IsConflictStatusCode && options.ConflictResolver is not null)
        {
            object? serverEntity = JsonSerializer.Deserialize(response.ContentStream, entityType, DatasyncSerializer.JsonSerializerOptions);
            object? clientEntity = JsonSerializer.Deserialize(operation.Item, entityType, DatasyncSerializer.JsonSerializerOptions);
            ConflictResolution resolution = await options.ConflictResolver.ResolveConflictAsync(clientEntity, serverEntity, cancellationToken).ConfigureAwait(false);

            if (resolution.Result is ConflictResolutionResult.Client or ConflictResolutionResult.Merged)
            {
                bool isMerge = resolution.Result is ConflictResolutionResult.Merged;
                string? mergeVersion = null;
                if (isMerge)
                {
                    // A merge must stay conditional: it is only valid against the server version that the resolver saw.
                    mergeVersion = serverEntity is null ? null : EntityResolver.GetEntityMetadata(serverEntity, entityType).Version;
                    if (string.IsNullOrEmpty(mergeVersion) || ++mergeAttempts > MaxMergeAttempts)
                    {
                        // No server version to condition on, or the server keeps changing: leave the operation failed.
                        break;
                    }
                }

                // The resolved entity is the winner, so we need to update the operation and re-queue it.
                if (operation.Kind == OperationKind.Add)
                {
                    // The server has an entity and the client is winning, so we need to replace the entity on the server.
                    operation.Kind = OperationKind.Replace;
                }

                operation.Item = JsonSerializer.Serialize(resolution.Entity, entityType, DatasyncSerializer.JsonSerializerOptions);
                operation.State = OperationState.Pending;
                operation.LastAttempt = DateTimeOffset.UtcNow;
                operation.HttpStatusCode = response.StatusCode;
                operation.EntityVersion = mergeVersion ?? string.Empty; // Client forces the push; Merged is conditional on the server version.
                operation.Version++;
                _ = this._context.Update(operation);
                ExecutableOperation resolvedOp = await ExecutableOperation.CreateAsync(operation, cancellationToken).ConfigureAwait(false);
                response = await resolvedOp.ExecuteAsync(options, cancellationToken).ConfigureAwait(false);
                isSuccessful = response.IsSuccessful;

                if (isMerge)
                {
                    // Another conflict means the server changed again, so resolve it again (up to MaxMergeAttempts).
                    continue;
                }
            }
            else if (resolution.Result is ConflictResolutionResult.Server)
            {
                lock (this.pushlock)
                {
                    operation.State = OperationState.Completed; // Make it successful
                    operation.LastAttempt = DateTimeOffset.UtcNow;
                    operation.HttpStatusCode = 200;
                    isSuccessful = true;
                    _ = this._context.Update(operation);
                }
            }

            break;
        }

        if (!isSuccessful)
        {
            lock (this.pushlock)
            {
                operation.LastAttempt = DateTimeOffset.UtcNow;
                operation.HttpStatusCode = response.StatusCode;
                operation.State = OperationState.Failed;
                _ = this._context.Update(operation);
            }

            return response;
        }

        // If the operation is a success, then the content may need to be updated.
        if (operation.Kind != OperationKind.Delete)
        {
            _ = response.ContentStream.Seek(0L, SeekOrigin.Begin); // Reset the memory stream to the beginning.
            object? newValue = await JsonSerializer.DeserializeAsync(
                response.ContentStream,
                entityType,
                DatasyncSerializer.JsonSerializerOptions,
                cancellationToken);

            object? oldValue = await FindOldValue(operation, entityType, cancellationToken);
            ReplaceDatabaseValue(oldValue, newValue);
        }

        lock (this.pushlock)
        {
            _ = this._context.DatasyncOperationsQueue.Remove(operation);
        }

        return null;
    }

    /// <summary>
    /// Internal helper - find the old value for a datasync operation and an entity type.
    /// </summary>
    /// <param name="operation">The datasync operation.</param>
    /// <param name="entityType">The entity type.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The object associated with the datasync operation, or <c>null</c>.</returns>
    internal async ValueTask<object?> FindOldValue(DatasyncOperation operation, Type entityType, CancellationToken cancellationToken)
    {
        this.pushlock.Enter();
        try
        {
            object? oldValue = await this._context
                .FindAsync(
                    entityType,
                    [operation.ItemId],
                    cancellationToken)
                .ConfigureAwait(false);
            return oldValue;
        }
        finally
        {
            this.pushlock.Exit();
        }
    }

    /// <summary>
    /// Internal helper - replaces an old value of an entity in the database with a new value.
    /// </summary>
    /// <param name="oldValue">The old value.</param>
    /// <param name="newValue">The new value.</param>
    [SuppressMessage("Style", "IDE0305:Simplify collection initialization", Justification = "Readability")]
    internal void ReplaceDatabaseValue(object? oldValue, object? newValue)
    {
        if (oldValue is null || newValue is null)
        {
            throw new DatasyncException("Internal Datasync Error: invalid values for replacement.");
        }

        lock (this.pushlock)
        {
            EntityEntry oldEntry = this._context.Entry(oldValue);
            EntityEntry newEntry = this._context.Entry(newValue);

            HashSet<string> ignoredProps = oldValue.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.IsDefined(typeof(JsonIgnoreAttribute), inherit: true))
                .Select(p => p.Name)
                .ToHashSet();

            foreach (IProperty property in oldEntry.Metadata.GetProperties())
            {
                if (!ignoredProps.Contains(property.Name))
                {
                    oldEntry.Property(property.Name).CurrentValue = newEntry.Property(property.Name).CurrentValue;
                }
            }
        }
    }

    /// <summary>
    /// Updates an existing operation according to a ruleset for the new operation.
    /// </summary>
    /// <param name="existingOperation">The existing operation.</param>
    /// <param name="updatedOperation">The updated operation.</param>
    internal void UpdateExistingOperation(DatasyncOperation existingOperation, DatasyncOperation updatedOperation)
    {
        // Add followed by Delete
        if (existingOperation.Kind is OperationKind.Add && updatedOperation.Kind is OperationKind.Delete)
        {
            _ = this._context.DatasyncOperationsQueue.Remove(existingOperation);
            return;
        }

        // Add followed by Replace
        if (existingOperation.Kind is OperationKind.Add && updatedOperation.Kind is OperationKind.Replace)
        {
            existingOperation.Item = updatedOperation.Item;
            UpdateOperation(existingOperation);
            return;
        }

        // Delete followed by Add
        if (existingOperation.Kind is OperationKind.Delete && updatedOperation.Kind is OperationKind.Add)
        {
            existingOperation.Kind = OperationKind.Replace;
            existingOperation.Item = updatedOperation.Item;
            UpdateOperation(existingOperation);
            return;
        }

        // Replace followed by Delete
        if (existingOperation.Kind is OperationKind.Replace && updatedOperation.Kind is OperationKind.Delete)
        {
            existingOperation.Kind = OperationKind.Delete;
            UpdateOperation(existingOperation);
            return;
        }

        // Replace followed by Replace
        if (existingOperation.Kind is OperationKind.Replace && updatedOperation.Kind is OperationKind.Replace)
        {
            existingOperation.Item = updatedOperation.Item;
            UpdateOperation(existingOperation);
            return;
        }

        throw new DatasyncQueueException(existingOperation, updatedOperation);
    }

    /// <summary>
    /// Updates the provided operation and stores in the context.
    /// </summary>
    /// <param name="operation">The operation to update.</param>
    internal void UpdateOperation(DatasyncOperation operation)
    {
        operation.State = OperationState.Pending;
        operation.Version++;
        _ = this._context.DatasyncOperationsQueue.Update(operation);
    }

    /// <summary>
    /// Iterates through each of the changes in the dataset to add each change to the operations queue.
    /// </summary>
    /// <remarks>
    /// This method calls the async version in a thread pool.  Prefer the async version to avoid deadlock issues.
    /// </remarks>
    public void UpdateOperationsQueue()
        => Task.Run(() => UpdateOperationsQueueAsync()).GetAwaiter().GetResult();

    /// <summary>
    /// Iterates through each of the changes in the dataset to add each change to the operations queue (asynchronously).
    /// </summary>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>A task that runs asynchronously.</returns>
    public async Task UpdateOperationsQueueAsync(CancellationToken cancellationToken = default)
    {
        this._context.CheckDisposed();
        using IDisposable syncLock = await LockManager.AcquireSynchronizationLockAsync(cancellationToken).ConfigureAwait(false);

        long sequenceId = await GetLastSequenceIdAsync(cancellationToken).ConfigureAwait(false);
        List<EntityEntry> entitiesInScope = GetChangedEntitiesInScope();
        foreach (EntityEntry entry in entitiesInScope)
        {
            DatasyncOperation newOperation = GetOperationForChangedEntity(entry);
            DatasyncOperation? existingOperation = await GetExistingOperationAsync(entry, cancellationToken).ConfigureAwait(false);
            if (existingOperation is null)
            {
                newOperation.Sequence = Interlocked.Increment(ref sequenceId);
                _ = await OperationsQueue.AddAsync(newOperation, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                UpdateExistingOperation(existingOperation, newOperation);
            }
        }
    }
}
