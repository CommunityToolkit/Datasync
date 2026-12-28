// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

namespace CommunityToolkit.Datasync.Client.Threading;

/// <summary>
/// A manager for disposable locks that are used throughout the offline
/// synchronization process to ensure two threads don't work on the same
/// data at the same time.
/// </summary>
/// <summary>
/// A class for handling a dictionary of locks.
/// </summary>
internal static class LockManager
{
    /// <summary>
    /// The name of the shared synchronization lock.
    /// </summary>
    internal const string synchronizationLockName = "synclock";

    /// <summary>
    /// The name of the shared lock that stops two sync operations (push, pull, reset, discard) from overlapping.
    /// </summary>
    /// <remarks>
    /// When both locks are needed, always acquire this one before the synchronization lock.
    /// </remarks>
    internal const string operationLockName = "oplock";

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
    /// Acquire a disposable lock that is held for the whole of a sync operation, including its service requests.
    /// Saving changes does not need this lock, so a save is not blocked by it.
    /// </summary>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>An <see cref="IDisposable"/> that can be used to release the lock.</returns>
    internal static Task<IDisposable> AcquireOperationLockAsync(CancellationToken cancellationToken = default)
        => AcquireLockAsync(operationLockName, cancellationToken);
}