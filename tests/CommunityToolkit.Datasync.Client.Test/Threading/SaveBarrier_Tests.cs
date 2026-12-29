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
}
