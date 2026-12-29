// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

namespace CommunityToolkit.Datasync.Client.Threading;

/// <summary>
/// An asynchronous shared/exclusive lock.  Saves hold it as shared, so any number can run together.  A pull that
/// allows saves holds it exclusively, but only while it stores a page.
/// </summary>
/// <remarks>
/// Shared requests are only blocked by an exclusive holder, never by an exclusive request that is still waiting.
/// This is required for correctness: a <c>SavedChanges</c> handler can wait for a save on another context, and that
/// save must get in even when a pull is waiting for the first save to finish.
/// </remarks>
internal class SaveBarrier
{
    /// <summary>
    /// Guards all the other fields.  This is never held across an await.
    /// </summary>
    private readonly Lock gate = new();
    private readonly LinkedList<TaskCompletionSource> sharedWaiters = [];
    private readonly LinkedList<TaskCompletionSource> exclusiveWaiters = [];
    private int sharedHolders;
    private bool isExclusive;

    /// <summary>
    /// Acquires the barrier together with any other shared holders.
    /// </summary>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>An <see cref="IDisposable"/> that releases the barrier.</returns>
    /// <exception cref="OperationCanceledException">Thrown if the token is cancelled before the barrier is acquired.</exception>
    public async Task<IDisposable> AcquireSharedAsync(CancellationToken cancellationToken = default)
    {
        await WaitAsync(this.sharedWaiters, cancellationToken).ConfigureAwait(false);
        return new DisposeAction(() => Release(() => this.sharedHolders--));
    }

    /// <summary>
    /// Acquires the barrier alone, once there are no other holders.
    /// </summary>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>An <see cref="IDisposable"/> that releases the barrier.</returns>
    /// <exception cref="OperationCanceledException">Thrown if the token is cancelled before the barrier is acquired.</exception>
    public async Task<IDisposable> AcquireExclusiveAsync(CancellationToken cancellationToken = default)
    {
        await WaitAsync(this.exclusiveWaiters, cancellationToken).ConfigureAwait(false);
        return new DisposeAction(() => Release(() => this.isExclusive = false));
    }

    /// <summary>
    /// Joins the list of waiters, and waits until the barrier is granted.
    /// </summary>
    private async Task WaitAsync(LinkedList<TaskCompletionSource> waiters, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TaskCompletionSource waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (this.gate)
        {
            _ = waiters.AddLast(waiter);
            GrantWaiters();
        }

        if (waiter.Task.IsCompleted)
        {
            return;
        }

        using CancellationTokenRegistration registration = RegisterCancellation(cancellationToken, () =>
        {
            lock (this.gate)
            {
                // If the waiter is no longer in the list, then the barrier was granted first and the caller must release it.
                if (waiters.Remove(waiter))
                {
                    _ = waiter.TrySetCanceled(cancellationToken);
                }
            }
        });
        await waiter.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Registers a cancellation callback on <paramref name="cancellationToken"/>.
    /// </summary>
    internal virtual CancellationTokenRegistration RegisterCancellation(CancellationToken cancellationToken, Action callback)
        => cancellationToken.Register(callback);

    /// <summary>
    /// Gives up the barrier, and passes it to the next waiters.
    /// </summary>
    private void Release(Action release)
    {
        lock (this.gate)
        {
            release();
            GrantWaiters();
        }
    }

    /// <summary>
    /// Grants the barrier to every waiter that can have it now, shared waiters first.  The gate must be held.
    /// </summary>
    private void GrantWaiters()
    {
        if (this.isExclusive)
        {
            return;
        }

        while (this.sharedWaiters.First is { } shared)
        {
            this.sharedWaiters.RemoveFirst();
            this.sharedHolders++;
            shared.Value.SetResult();
        }

        if (this.sharedHolders == 0 && this.exclusiveWaiters.First is { } exclusive)
        {
            this.exclusiveWaiters.RemoveFirst();
            this.isExclusive = true;
            exclusive.Value.SetResult();
        }
    }
}
