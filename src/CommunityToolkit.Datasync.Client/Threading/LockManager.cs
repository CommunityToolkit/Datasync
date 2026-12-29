// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

namespace CommunityToolkit.Datasync.Client.Threading;

/// <summary>
/// A manager for disposable locks that are used throughout the offline
/// synchronization process to ensure two threads don't work on the same
/// data at the same time.
/// </summary>
/// <remarks>
/// <para>There are three locks.  Always acquire them in this order, and skip the ones that are not needed:</para>
/// <list type="number">
/// <item>The operation lock, so that push, pull, discard and reset never overlap.  A save never takes it.</item>
/// <item>The save barrier, which a save shares until its changes are in the database.  A pull with
/// <see cref="Offline.PullOptions.AllowSavesDuringPull"/> set holds it exclusively while it stores a page.</item>
/// <item>The synchronization lock, which a save holds while it builds the operations queue.  Every sync operation
/// except a pull that allows saves holds it throughout, which makes saves wait.</item>
/// </list>
/// </remarks>
internal static class LockManager
{
    /// <summary>
    /// The name of the shared synchronization lock.
    /// </summary>
    internal const string synchronizationLockName = "synclock";

    /// <summary>
    /// The name of the shared operation lock.
    /// </summary>
    internal const string operationLockName = "oplock";

    /// <summary>
    /// The barrier between saves and a pull that allows saves.
    /// </summary>
    internal static SaveBarrier SaveBarrier { get; } = new();

    /// <summary>
    /// The underlying async lock dictionary to use.
    /// </summary>
    internal static Lazy<AsyncLockDictionary> lockDictionary = new(() => new AsyncLockDictionary());

    /// <summary>
    /// Acquire a disposable lock from the dictionary of locks.
    /// </summary>
    /// <param name="key">The key to the lock.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>An <see cref="IDisposable"/> that can be used to release the lock.</returns>
    internal static Task<IDisposable> AcquireLockAsync(string key, CancellationToken cancellationToken)
        => lockDictionary.Value.AcquireLockAsync(key, cancellationToken);

    /// <summary>
    /// Acquire a disposable lock for synchronization events.
    /// </summary>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>An <see cref="IDisposable"/> that can be used to release the lock.</returns>
    internal static Task<IDisposable> AcquireSynchronizationLockAsync(CancellationToken cancellationToken = default)
        => AcquireLockAsync(synchronizationLockName, cancellationToken);

    /// <summary>
    /// Acquire a disposable lock that stops other sync operations from running.
    /// </summary>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>An <see cref="IDisposable"/> that can be used to release the lock.</returns>
    internal static Task<IDisposable> AcquireOperationLockAsync(CancellationToken cancellationToken = default)
        => AcquireLockAsync(operationLockName, cancellationToken);
}