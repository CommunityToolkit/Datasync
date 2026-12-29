// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.Client.Threading;

namespace CommunityToolkit.Datasync.Client.Test.Threading;

[ExcludeFromCodeCoverage]
public class SaveBarrier_Tests
{
    private readonly SaveBarrier sut = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AcquireSharedAsync_WhenShared_DoesNotWait()
    {
        using IDisposable first = await this.sut.AcquireSharedAsync(Token);
        this.sut.AcquireSharedAsync(Token).IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task AcquireExclusiveAsync_WaitsForEveryHolder()
    {
        IDisposable first = await this.sut.AcquireSharedAsync(Token);
        IDisposable second = await this.sut.AcquireSharedAsync(Token);
        Task<IDisposable> exclusive = this.sut.AcquireExclusiveAsync(Token);
        Task<IDisposable> nextExclusive = this.sut.AcquireExclusiveAsync(Token);

        first.Dispose();
        first.Dispose();
        exclusive.IsCompleted.Should().BeFalse();

        second.Dispose();
        IDisposable held = await exclusive;
        nextExclusive.IsCompleted.Should().BeFalse();

        held.Dispose();
        (await nextExclusive).Dispose();
    }

    [Fact]
    public async Task AcquireSharedAsync_WhenExclusiveIsWaiting_GoesFirst()
    {
        IDisposable first = await this.sut.AcquireSharedAsync(Token);
        Task<IDisposable> exclusive = this.sut.AcquireExclusiveAsync(Token);

        Task<IDisposable> nested = this.sut.AcquireSharedAsync(Token);

        nested.IsCompletedSuccessfully.Should().BeTrue();
        exclusive.IsCompleted.Should().BeFalse();
        (await nested).Dispose();
        first.Dispose();
        (await exclusive).Dispose();
    }

    [Fact]
    public async Task AcquireSharedAsync_WhenExclusive_WaitsForRelease()
    {
        IDisposable exclusive = await this.sut.AcquireExclusiveAsync(Token);
        Task<IDisposable> first = this.sut.AcquireSharedAsync(Token);
        Task<IDisposable> second = this.sut.AcquireSharedAsync(Token);
        first.IsCompleted.Should().BeFalse();
        second.IsCompleted.Should().BeFalse();

        exclusive.Dispose();

        (await first).Dispose();
        (await second).Dispose();
    }

    [Theory, CombinatorialData]
    public async Task Acquire_WhenCancelledWhileWaiting_LeavesBarrierUsable(bool shared)
    {
        using CancellationTokenSource source = new();
        IDisposable held = await this.sut.AcquireExclusiveAsync(Token);
        Task<IDisposable> waiting = shared ? this.sut.AcquireSharedAsync(source.Token) : this.sut.AcquireExclusiveAsync(source.Token);

        await source.CancelAsync();

        Func<Task> act = () => waiting;
        await act.Should().ThrowAsync<OperationCanceledException>();
        held.Dispose();
        (await this.sut.AcquireExclusiveAsync(Token)).Dispose();
        (await this.sut.AcquireSharedAsync(Token)).Dispose();
    }

    [Fact]
    public async Task Acquire_ManyCallersWithCancellation_NeverOverlapsExclusive()
    {
        int shared = 0, exclusive = 0, overlaps = 0;
        await Task.WhenAll(Enumerable.Range(0, 16).Select(worker => Task.Run(async () =>
        {
            Random random = new(worker);
            for (int i = 0; i < 500; i++)
            {
                using CancellationTokenSource source = new();
                bool isExclusive = random.Next(4) == 0;
                Task<IDisposable> acquire = isExclusive ? this.sut.AcquireExclusiveAsync(source.Token) : this.sut.AcquireSharedAsync(source.Token);
                if (random.Next(3) == 0)
                {
                    await source.CancelAsync();
                }

                try
                {
                    using IDisposable held = await acquire;
                    int othersExclusive = isExclusive ? Interlocked.Increment(ref exclusive) - 1 : Volatile.Read(ref exclusive);
                    int othersShared = isExclusive ? Volatile.Read(ref shared) : Interlocked.Increment(ref shared) * 0;
                    if (othersExclusive + othersShared > 0)
                    {
                        _ = Interlocked.Increment(ref overlaps);
                    }

                    await Task.Yield();
                    _ = isExclusive ? Interlocked.Decrement(ref exclusive) : Interlocked.Decrement(ref shared);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }, Token)));

        overlaps.Should().Be(0);
        this.sut.AcquireExclusiveAsync(Token).IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task AcquireSharedAsync_WhenUncontended_DoesNotRegisterCancellation()
    {
        TrackingSaveBarrier barrier = new();
        using CancellationTokenSource source = new();

        Task<IDisposable> firstTask = barrier.AcquireSharedAsync(source.Token);
        firstTask.IsCompletedSuccessfully.Should().BeTrue();
        barrier.RegistrationCount.Should().Be(0);
        using IDisposable first = await firstTask;

        // A second shared caller is also uncontended even with an exclusive waiter queued.
        Task<IDisposable> waitingExclusive = barrier.AcquireExclusiveAsync(Token);
        waitingExclusive.IsCompleted.Should().BeFalse();
        barrier.RegistrationCount.Should().Be(1);

        Task<IDisposable> secondTask = barrier.AcquireSharedAsync(source.Token);
        secondTask.IsCompletedSuccessfully.Should().BeTrue();
        barrier.RegistrationCount.Should().Be(1);

        (await secondTask).Dispose();
        first.Dispose();
        (await waitingExclusive).Dispose();
    }

    [Fact]
    public async Task AcquireExclusiveAsync_WhenUncontended_DoesNotRegisterCancellation()
    {
        TrackingSaveBarrier barrier = new();
        using CancellationTokenSource source = new();

        Task<IDisposable> acquireTask = barrier.AcquireExclusiveAsync(source.Token);
        acquireTask.IsCompletedSuccessfully.Should().BeTrue();
        barrier.RegistrationCount.Should().Be(0);

        (await acquireTask).Dispose();
    }

    [Theory, CombinatorialData]
    public async Task Acquire_WhenTokenAlreadyCancelled_ThrowsWithoutRegisteringOrAcquiring(bool shared)
    {
        TrackingSaveBarrier barrier = new();
        using CancellationTokenSource source = new();
        await source.CancelAsync();

        Func<Task> act = () => shared ? barrier.AcquireSharedAsync(source.Token) : barrier.AcquireExclusiveAsync(source.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();

        barrier.RegistrationCount.Should().Be(0);
        Task<IDisposable> exclusive = barrier.AcquireExclusiveAsync(Token);
        exclusive.IsCompletedSuccessfully.Should().BeTrue();
        (await exclusive).Dispose();
    }

    [Theory, CombinatorialData]
    public async Task Acquire_WhenContended_RegistersCancellation(bool shared)
    {
        TrackingSaveBarrier barrier = new();
        using CancellationTokenSource source = new();
        IDisposable held = await barrier.AcquireExclusiveAsync(Token);
        barrier.RegistrationCount.Should().Be(0);

        Task<IDisposable> waiting = shared ? barrier.AcquireSharedAsync(source.Token) : barrier.AcquireExclusiveAsync(source.Token);
        waiting.IsCompleted.Should().BeFalse();
        barrier.RegistrationCount.Should().Be(1);

        held.Dispose();
        (await waiting).Dispose();
    }

    [Theory, CombinatorialData]
    public async Task Acquire_WhenGrantedBeforeCancellationCallbackRuns_SucceedsAndReleasesCleanly(bool shared)
    {
        using CancellationTokenSource source = new();
        TrackingSaveBarrier barrier = new();
        IDisposable held = await barrier.AcquireExclusiveAsync(Token);

        // Simulate the race where the holder releases (granting the waiter) and the token cancels
        // just as the waiter registers its cancellation callback.
        barrier.BeforeRegister = () =>
        {
            held.Dispose();
            source.Cancel();
        };

        Task<IDisposable> acquireTask = shared ? barrier.AcquireSharedAsync(source.Token) : barrier.AcquireExclusiveAsync(source.Token);
        IDisposable acquired = await acquireTask;

        barrier.RegistrationCount.Should().Be(1);
        acquired.Dispose();

        // Barrier must be fully released and immediately acquirable exclusively.
        barrier.BeforeRegister = null;
        Task<IDisposable> followUp = barrier.AcquireExclusiveAsync(Token);
        followUp.IsCompletedSuccessfully.Should().BeTrue();
        (await followUp).Dispose();
    }

    private sealed class TrackingSaveBarrier : SaveBarrier
    {
        public int RegistrationCount { get; private set; }

        public Action BeforeRegister { get; set; }

        internal override CancellationTokenRegistration RegisterCancellation(CancellationToken cancellationToken, Action callback)
        {
            RegistrationCount++;
            BeforeRegister?.Invoke();
            return base.RegisterCancellation(cancellationToken, callback);
        }
    }
}
