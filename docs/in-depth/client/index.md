# Creating offline clients

Datasync 11.0.0 targets .NET 11 (`net11.0`). Use Datasync 10.x if your client still targets .NET 10.

!!! note "Blazor WebAssembly"
    Use [online operations](online.md) in the browser. [Offline SQLite is not supported on Blazor WASM](advanced/blazor-wasm.md).

This guide primary deals with offline operations.  For online operations, see the [Online operations guide](./online.md).  If you are building a non-.NET client (such as Flutter/Dart, Swift, Kotlin, or TypeScript), see the [Client-server wire protocol guide](../protocol/index.md).

## Creating an offline-capable DbContext

Use the `OfflineDbContext` as the base for your offline storage:

    public class AppDbContext(DbContextOptions<AppDbContext> options) : OfflineDbContext(options)
    {
        public DbSet<TodoItem> TodoItems => Set<TodoItem>();

        protected override void OnDatasyncInitialization(DatasyncOfflineOptionsBuilder optionsBuilder)
        {
          HttpClientOptions clientOptions = new()
          {
              Endpoint = new Uri("https://YOURSITEHERE.azurewebsites.net/"),
              HttpPipeline = [new LoggingHandler()]
          };
          _ = optionsBuilder.UseHttpClientOptions(clientOptions);
        }
    }

!!! warning
    Sqlite stores DateTimeOffset using a second accuracy by default. We strongly recommend using [a ValueConverter](https://learn.microsoft.com/ef/core/modeling/value-conversions?tabs=data-annotations) to store date/time values.

    The Datasync Community Toolkit does not rely on the storage of the `UpdatedAt` field in your model for synchronization.  

Each synchronizable entity in an offline context **MUST** have the following properties:

* `Id` - string, primary key - the globally unique ID for the entity.
* `UpdatedAt` - `DateTimeOffset?` - the date/time that the entity was last updated on the service.
* `Version` - `string?` or `byte[]?` - the opaque version for the entity on the service - changes on each write.
* `Deleted` - boolean (optional) - only needed if using soft-delete on the service; marks the entity as deleted.

!!! warning "Do not use the same entity type for both service and client"
    You may be tempted to use the same entity type for both service and client.  This is a mistake:

    * The service side entity types have automatic updates configured on UpdatedAt and Version which are not appropriate for the client.
    * There are normally properties on the type (such as authorization information) that should not be transmitted to the client.

    If you decide to use the same entity type for both service and client, ensure you use repository updating of the metadata properties. Do **NOT** allow the database to do automatic updates of the entity properties on the client side.

The `OnDatasyncInitialization()` method is used to set options for data synchronization.  These include setting up the HTTP client and setting up information about each entity.

### Configuring the HttpClient

There are four ways to configure a HttpClient for communication with the datasync service:

1. Use an Endpoint:

        protected override void OnDatasyncInitialization(DatasyncOfflineOptionsBuilder optionsBuilder)
        {
          optionsBuilder.UseEndpoint(new Uri("https://YOURSITEHERE.azurewebsites.net/"));
        }

2. Use a pre-configured HttpClient:

        protected override void OnDatasyncInitialization(DatasyncOfflineOptionsBuilder optionsBuilder)
        {
          optionsBuilder.UseHttpClient(Services.GetHttpClient());
        }

3. Use a pre-configured `IHttpClientFactory` - you can use the same one as for online access:

        protected override void OnDatasyncInitialization(DatasyncOfflineOptionsBuilder optionsBuilder)
        {
          optionsBuilder.UseHttpClientFactory(Services.GetHttpClientFactory());
        }

4. Use a set of `HttpClientOptions` - the same options that are used in the online access:

        protected override void OnDatasyncInitialization(DatasyncOfflineOptionsBuilder optionsBuilder)
        {
            HttpClientOptions clientOptions = new()
            {
              Endpoint = new Uri("https://MYENDPOINT.azurewebsites.net"),
              HttpPipeline = [
                new AuthenticatationDelegatingHandler(),
                new LoggingHandler(),
                new ApiKeyRequestHandler("X-API-Key", "my-api-key"),
                new CustomHttpClientHandler()
              ],
              Timeout = TimeSpan.FromSeconds(120)
            };
            optionsBuilder.UseHttpClientOptions(clientOptions);
        }

!!! tip
    You can easily set up basic and bearer authentication when using `HttpClientOptions` using the `GenericAuthenticationProvider`.  See the [authentication guide](./auth.md) for more details.

You must configure one of these options so that the data synchronization services know which datasync service to communicate with.

### Configuring entities to synchronize

In addition to configuring the HTTP communication, you can configure each entity to be synchronized:

    protected override void OnDatasyncInitialization(DatasyncOfflineOptionsBuilder optionsBuilder)
    {
        optionsBuilder.UseEndpoint(new Uri("https://MYENDPOINT.azurewebsites.net"));

        optionsBuilder.Entity<Movie>(cfg => {
            cfg.ClientName = "movies";
            cfg.Endpoint = new Uri("/api/movies", UriKind.Relative),
            cfg.Query.Where(x => x.Rating != MovieRating.R)
        });
    }

This example shows all of the options that can be configured for an entity:

* The `ClientName` is used if you specified an `IHttpClientFactory` and is used when getting a client to use for communication.
* The `Endpoint` can be relative or absolute.  If relative, it is relative to the `BaseAddress` of the `HttpClient` that is used.
* The `Query` limits which entities are requested from the remote service.

### Configuring automatic conflict resolution

By default, the library does not do conflict resolution automatically.  You can set an automated conflict resolver by writing an `IConflictResolver` or `IConflictResolver<T>` implementation.  The library provides two by default:

* `ClientWinsConflictResolver` will force-write the client version to the server.
* `ServerWinsConflictResolver` will replace the client version with the server version.

You can set the conflict resolver in two ways - per-entity or as a fallback default:

```csharp
protected override void OnDatasyncInitialization(DatasyncOfflineOptionsBuilder builder)
{
  // A fallback default for cases when you did not set one per entity
  builder.UseDefaultConflictResolver(new ClientWinsConflictResolver());

  // Set a specific conflict resolver for an entity.
  builder.Entity<Movie>(cfg => {
    cfg.ConflictResolver = new ServerWinsConflictResolver();
    // Along with any other settings you want to use
  })
}
```

## Local only entities

You can specify that a dataset is not to be synchronized by using the `[DoNotSynchronize]` attribute:

    public class AppDbContext(DbContextOptions<AppDbContext> options) : OfflineDbContext(options)
    {
        public DbSet<TodoItem> TodoItems => Set<TodoItem>();

        [DoNotSynchronize]
        public DbSet<LocalData> LocalDataset => Set<LocalData>();

        protected override void OnDatasyncInitialization(DatasyncOfflineOptionsBuilder optionsBuilder)
        {
          optionsBuilder.UseEndpoint(new Uri("https://YOURSITEHERE.azurewebsites.net/"));
        }
    }

You cannot (currently) configure an entity such that a property is not synchronized.  Marking the property as `[JsonIgnore]` will prevent the property from being sent to the server, but the property will be overwritten when the entity is pulled from the server.

## Pushing data to the remote service

As each entity in the offline store is saved to the database, the changes are added to an operations queue.

!!! tip
    You can inspect what is in the operations queue by reading the `DatasyncOperationsQueue` dataset on your context.  Treat this dataset as read-only — to remove queued operations without sending them, use `DiscardOperationsAsync()` instead of modifying `DatasyncOperationsQueue` directly.

You can push entities to the remote service using the `.PushAsync()` method:

    // Push pending operations for all synchronizable entities
    PushResult pushResult = await context.PushAsync();

    // Push pending operations for a subset of synchronizable entities
    PushResult pushResult = await context.PushAsync([ typeof(Entity1), typeof(Entity2) ]);

    // Push pending operations for a single synchronizable entity.
    PushResult pushResult = await context.Movies.PushAsync();

In addition, you can specify a `PushOptions` value, with the following properties:

* `ParallelOperations` - (range: 1-8, default: 1) the number of concurrent HTTP requests to use when pushing entities.

!!! warning
    If more than one parallel operation is used, the operations MAY be executed on the remote service out of order.

When the push result is complete, the `PushResult` is returned.  This has the following properties:

* `CompletedOperations` - the number of operations that were completed successfully.
* `IsSuccessful` - a boolean to indicate that the push was completed with no errors.
* `FailedRequests` - a `Dictionary<string, ServiceResponse>` that indicates which requests failed.

In addition, the operations queue is updated.  Completed operations are removed and failed operations are marked as failed.  You can use the `FailedRequests` property to see the exact error that was returned by the service.

!!! note "Timeouts and network failures"
    `FailedRequests` only records responses that were received from the service.  If a request cannot complete (for example, the `HttpClient.Timeout` elapses or the connection is refused), `PushAsync()` throws instead of returning a result: a `TimeoutException` for a timeout, or an `HttpRequestException` for other network failures.  Operations that completed before the failure are removed from the queue, and the operation that failed remains queued so it can be retried.  If you cancel the push yourself through the `CancellationToken`, an `OperationCanceledException` is thrown.

### Conflict resolution

When a conflict resolver is configured, that will be used before a queued change is marked as failed.  In the case of a failed request, you can process the failed requests as follows:

```csharp
foreach (var failedRequest in result.FailedRequests)
{
  var operationId = failedRequest.Key;
  var serviceResponse = failedRequest.Value;

  DatasyncOperation operation = context.DatasyncOperationsQueue.Single(x => x.Id == operationId);
  // operation.EntityType is the type of entity being transferred
  // operation.Item is the JSON-serialized client-side entity
  // operation.EntityVersion is the version of the entity that should be overwritten
  // serviceResponse.ContentStream is the JSON-serialized server-side entity
}
```

Handling conflicts is complex and involves modifying the queue entity and/or client-side entity to match requirements.   Use conflict resolvers in preference of these manual techniques.  A conflict resolver is an implementation of `IConflictResolver` or `IConflictResolver<T>` that is attached to the push operation.  The main method is `ResolveConflictAsync()`.  For example, let's look at the "client-wins" conflict resolver:

```csharp
public class ClientWinsConflictResolver : IConflictResolver
{
    /// <inheritdoc />
    public async Task<ConflictResolution> ResolveConflictAsync(object? clientObject, object? serverObject, CancellationToken cancellationToken = default)
    {
        return new ConflictResolution { Result = ConflictResolutionResult.Client, Entity = clientObject };
    }
}
```

The `IConflictResolver<T>` is the same as `IConflictResolver` with the notable exception that the `clientObject` and `serverObject` are typed instead of objects.  The `ConflictResolution` result model consists of two parts:

* `Result` is one of the following:
    * `ConflictResolutionResult.Client` indicates that the client wins and the server entity should be overwritten.  The entity is sent to the server as a "force" write with no `If-Match` header.
    * `ConflictResolutionResult.Server` indicates that the server wins and the client entity should be overwritten.
    * `ConflictResolutionResult.Merged` indicates that `Entity` was computed from the server entity (a merge).  The entity is sent to the server with an `If-Match` header set to the version of the server entity that the resolver received.
    * `ConflictResolutionResult.Default` leaves the operation in the queue marked as failed.
* `Entity` is the entity that should be written.

!!! warning "A `Client` result is an unconditional overwrite"
    When a resolver returns `ConflictResolutionResult.Client`, the entity is written without an `If-Match` header.  If another client updates the entity after the conflict was detected but before the forced write arrives, that update is silently lost.  This is fine for a plain "client wins" policy, but it is not safe when the entity is a merge of client and server values.  Return `ConflictResolutionResult.Merged` for merges instead.  If the server entity changes again before the merged write arrives, the service responds with another conflict and the resolver is called again with the newer server entity.  After 5 attempts, the operation is left in the queue marked as failed.  A `Merged` result requires the server entity to have a version; if it does not, the operation is marked as failed.

To provide another example, let's say you want to allow updates from the client for all columns except for a `Title` column.  You can do this as follows:

```csharp
public class CustomConflictResolver : IConflictResolver<Movie>
{
  public async Task<ConflictResolution> ResolverConflictAsync(Movie? clientObject, Movie? serverObject, CancellationToken cancellationToken = default)
  {
    clientObject.Movie = serverObject.Movie;
    return new ConflictResolution { Result = ConflictResolutionResult.Merged, Entity = clientObject };
  }
}
```

Here, we copy the server value of the movie title to the client before returning so that the title is preserved.  Because the result is a merge of the client and server entities, we return `ConflictResolutionResult.Merged` so that the write is conditional on the server version we merged against.

### Discarding queued operations

Conflict resolvers only run for `409 Conflict` and `412 Precondition Failed` responses.  If the service rejects an operation with another `4xx` status code (for example, `400 Bad Request` or `403 Forbidden`), or if local changes should no longer be sent (for example, when a user loses access to a shared workspace), the operation remains in the queue and blocks subsequent `PullAsync()` calls for that table.

Use `DiscardOperationsAsync()` to remove matching operations from the queue without sending them to the remote service:

```csharp
// After deciding these failures should not be retried:
string[] idsToDiscard = pushResult.FailedRequests
  .Where(request => request.Value.StatusCode is 400 or 403)
  .Select(request => request.Key)
  .ToArray();
int discarded = await context.DiscardOperationsAsync(op => idsToDiscard.Contains(op.Id));
```

`DiscardOperationsAsync()` acquires the same synchronization lock as `PushAsync()` and `PullAsync()`, returns the number of removed operations, and leaves local entities and unrelated unsaved changes untouched.  It does not cancel an in-flight push, and your application remains responsible for deciding whether to keep, revert, or delete the corresponding local entity.

## Pulling data from the service

As with push operations, there are many ways of pulling data from the service. For most situations, you can specify a single filter when configuring the datasync service in `OnDatasyncInitialization` and then use one of the following methods:

    // Pull changes for all synchronizable entities
    PullResult pullResult = await context.PullAsync();

    // Pull changes for a subset of synchronizable entities
    PullResult pullResult = await context.PullAsync([ typeof(Entity1), typeof(Entity2) ]);

    // Pull changes for a single synchronizable entity.
    PullResult pullResult = await context.Movies.PullAsync();

As with the push operations, you can optionally specify a `PullOptions` object for configuring the transfer:

* `ParallelOperations` specifies how many entity types are pulled in parallel.
* `SaveAfterEveryServiceRequest` ensures `SaveChanges()` is called after every service request (default); otherwise it is only called at the end of the pull operation.
* `AllowSavesDuringPull` (preview) lets other contexts save changes while the pull is waiting for the service.  See [Saving changes during a pull](#saving-changes-during-a-pull-preview).

!!! warning
    The context is not thread-safe.  For that reason, service requests are done in parallel, but database updates are done sequentially.  This is normally not a problem because the service requests take much longer than the local database updates.

Service requests are paged and each page contains a link to the next page of results. This means that consecutive service requests for a single entity are serialized, but service requests for different entities can be parallelized.  After each service request, the delta-token for the request is updated.  The delta-token is stored in the `DatasyncDeltaTokens` DbSet on the database context.  For normal requests, the Id is the full name of the entity type.  If a query ID is used (see below), then the Id is `q-<entityType>-<queryId>`.  The `Value` property of the delta-token is the maximum value of the `UpdatedAt` property for the entity data set, expressed as the number of milliseconds since the UNIX epoch.

Soft-deleted entities are only requested from the service (using `__includedeleted=true`) when they could result in a local deletion: that is, when a delta-token exists for the request, or when the local table already contains entities.  On an initial pull into an empty table, soft-deleted entities are not requested, which reduces the amount of data transferred when the service holds a large number of soft-deleted entities.  This also means the total count reported in synchronization events for an initial pull only includes entities that are not deleted.

If you need to pull data from the same entity using different searches, you need to use a pull configurator.

    PullResult result = await context.PullAsync(cfg => {
      cfg.SetParallelOperations(2);

      cfg.AddPullRequest<Movie>(); // Use default options

      cfg.AddPullRequest<Movie>(options => {
        options.Endpoint = new Uri("/tables/movies", UriKind.Relative),
        options.HttpClient = myHttpClient,
        options.Query.Where(x => x.Rating == MovieRating.R),
        options.QueryId = "r-rated-movies"
      });
    });

The first example uses the default options as established in the `OnDatasyncInitialization()` method.  The second example shows all the values you can specify:

* The `Endpoint` can be a relative (to the `HttpClient.BaseAddress`) or absolute URI.
* The `HttpClient` can be customized.
* The `Query` can be specified. By default, all entities in the table are pulled.
* The `QueryId` is used to store the delta-token used in incremental sync.  It is generated if not provided.

### Saving changes during a pull (preview)

By default, saving a synchronizable entity waits until a running pull is complete, including all of its service requests.  On a slow or lost connection, that can take a long time.  Set `AllowSavesDuringPull` to let saves on other contexts go ahead while the pull is waiting for the service:

```csharp
#pragma warning disable DATASYNC0001
PullResult pullResult = await context.PullAsync(new PullOptions { AllowSavesDuringPull = true });
#pragma warning restore DATASYNC0001
```

!!! warning "Preview"
    This setting is new and has had limited use in real applications.  Test it in your own application before you rely on it.  Its behavior may change based on feedback.

`AllowSavesDuringPull` (both `PullOptions.AllowSavesDuringPull` and `PullRequestBuilder.AllowSavesDuringPull(bool)`) is marked with `[Experimental("DATASYNC0001")]`, so you must suppress [`DATASYNC0001`](../../diagnostics.md#datasync0001) to opt in.  Suppress it at each call site with `#pragma warning disable DATASYNC0001` / `#pragma warning restore DATASYNC0001` as shown above, or project-wide in your `.csproj` file:

```xml
<PropertyGroup>
  <NoWarn>$(NoWarn);DATASYNC0001</NoWarn>
</PropertyGroup>
```

If you save an entity of a type that is still being pulled, the pull stops for that entity type before it stores any remaining page with items.  This applies even if you saved a different entity of the same type.  Your change is kept, and `PullResult.LocalExceptions` contains a `DatasyncException` saying that there are pending operations.  Push the change and then pull again to continue from the last stored page.  If no more items remain to be stored (for example, an empty final page), the pull completes cleanly and keeps your local change in the queue.  Other entity types are not affected.

There are some limits:

* `SaveAfterEveryServiceRequest` must be `true`.  Otherwise, an `ArgumentValidationException` is thrown.
* Saves still wait while `PushAsync()` is running.
* Code that runs as part of a save (such as a `SavingChanges` or `SavedChanges` handler, or an `ISaveChangesInterceptor`) must not wait for a push, pull, discard, or delta-token reset.  The pull may be waiting for that save to finish.  Saving on another context is allowed.
* Code that runs when the pull itself saves a page must not wait for a save on another context.
* If you save within your own transaction, the pull can't see the change until you commit the transaction.

### Resetting delta-tokens

To reset the incremental sync checkpoint for a table or named pull query (or clean up a delta-token for a named query that your application no longer uses), call `ResetDeltaTokenAsync()`:

```csharp
// Reset the default pull query delta-token for Movie
await context.ResetDeltaTokenAsync<Movie>();

// Reset the delta-token for a named pull query on Movie
await context.ResetDeltaTokenAsync<Movie>("r-rated-movies");

// Reset a delta-token by its exact stored ID in DatasyncDeltaTokens
await context.ResetDeltaTokenAsync(storedTokenId);
```

`ResetDeltaTokenAsync()` acquires the synchronization lock, leaves local entities and unrelated unsaved changes untouched, and is a no-op if no matching token exists. The next pull for that query will run without its previous incremental checkpoint. Both reset and discard require a provider that supports EF Core bulk deletes, such as SQLite.

## Re-synchronizing all data

To re-synchronize all the data in a table, you must:

* Discard all pending operations from the operations queue.
* Reset the delta-token(s) for the table (and any named queries you use for that table).
* Pull the new data from the remote service.

The following code can be used as an example for this:

```csharp
public async Task ResynchronizeAsync<TEntity>(AppDbContext context) where TEntity : class
{
  string entityTypeName = typeof(TEntity).FullName!;
  _ = await context.DiscardOperationsAsync(x => x.EntityType == entityTypeName);
  await context.ResetDeltaTokenAsync<TEntity>();

  PullResult pullResult = await context.PullAsync([ typeof(TEntity) ]);
  if (!pullResult.IsSuccessful)
  {
    // Deal with any errors
  }
}
```

If you also use named filtered queries, reset their tokens with `ResetDeltaTokenAsync<TEntity>(queryId)`. For ad hoc queries with automatically generated IDs, pass the exact stored key to `ResetDeltaTokenAsync(string)`. An unfiltered pull uses the entity type's full name as its key, even if a query ID was specified.

Pulling again does not remove records that were never uploaded or that no longer match your query. If you need to rebuild the local table, clear its entities before pulling and save those local deletions with `addToQueue: false` so they are not sent to the server. Pause background synchronization while running these steps as one workflow.

## SQLite native bundles

`OfflineDbContext` stores its data through `Microsoft.EntityFrameworkCore.Sqlite`, so the SQLite native library your app loads is determined by the `SQLitePCLRaw` bundle in your package graph.

* **Required version:** The EF Core 11 SQLite provider requires `SQLitePCLRaw.*` **3.0.5 or later**. It resolves `SQLitePCLRaw.bundle_e_sqlite3` `3.0.5` (with `SQLitePCLRaw.core` `3.0.5` and native `SQLite` `3.53.4`) by default.
* **Remove older pins:** On Datasync 10.x, apps commonly pinned `SQLitePCLRaw.bundle_e_sqlite3` to a `3.x` version to work around the `NU1903` audit warning ([GHSA-2m69-gcr7-jv3q](https://github.com/advisories/GHSA-2m69-gcr7-jv3q), [issue #492](https://github.com/CommunityToolkit/Datasync/issues/492)). On Datasync 11.0.0 that pin is no longer needed — remove `2.x` and older `3.x` pins from your project files and `Directory.Packages.props`, where they can cause `NU1605` downgrade errors. Keep the pin only while the project stays on 10.x.
* **Custom bundles:** `CommunityToolkit.Datasync.Client` always references `Microsoft.EntityFrameworkCore.Sqlite`, which brings `bundle_e_sqlite3`. If you use `Microsoft.EntityFrameworkCore.Sqlite.Core` with system SQLite, SQLCipher, or another native build, note that the `SQLitePCLRaw` 2.x bundles `bundle_sqlite3`, `bundle_winsqlite3`, `bundle_e_sqlcipher`, `bundle_green`, and `bundle_e_sqlite3mc` were discontinued in 3.0. Use a 3.x provider such as `SQLitePCLRaw.provider.sqlite3` or `SQLite3MC.PCLRaw.bundle` with explicit `SQLitePCL.raw.SetProvider(...)` initialization, and confirm the intended provider wins over the bundled `e_sqlite3`. See the [SQLitePCLRaw 3.0 release notes](https://github.com/ericsink/SQLitePCL.raw/blob/main/v3.md), [SQLitePCLRaw encryption options](https://github.com/ericsink/SQLitePCL.raw/wiki/SQLite-encryption-options-for-use-with-SQLitePCLRaw), and [Custom SQLite versions](https://learn.microsoft.com/dotnet/standard/data/sqlite/custom-versions).
* **Legacy platforms:** `Microsoft.Data.Sqlite` 11.0 dropped `.NET Framework`, and `SQLitePCLRaw` 3.x dropped UWP and classic Xamarin native binaries. This only affects solutions that share SQLite helper libraries with older, non-Datasync projects.

Verify the packages that actually resolve for every target framework and RID you ship (`dotnet list package --include-transitive` or `obj/project.assets.json`), and test native SQLite loading on each architecture. Compiling for a platform does not prove the native library loads on the device.

## Upgrade an existing offline database to .NET 11

Upgrade a representative copy of an existing database in place before shipping:

1. Stop writes and take a consistent SQLite backup (for example, use SQLite's backup API or close all connections before copying). Verify you can restore the backup. A copy of the main file alone can omit committed data still in the WAL.
2. Preserve local data, pending writes (`DatasyncOperationsQueue`), and incremental pull checkpoints (`DatasyncDeltaTokens`). If practical, push pending operations before upgrading; do not discard queues or delete the database as a generic migration or rollback step.
3. Apply your app's migrations to the copy and regenerate compiled models if you use them. `EnsureCreatedAsync()` is for initial creation, not upgrading an existing schema. Keep timestamp precision and converter formats compatible, or migrate stored values explicitly.
4. Verify pending inserts, edits and deletes still push, incremental pulls resume, and conflicts are handled. Check the resolved [SQLite native bundle](#sqlite-native-bundles) and native loading on each shipped RID. Local library tests do not validate your schema, custom bundle, or devices.
