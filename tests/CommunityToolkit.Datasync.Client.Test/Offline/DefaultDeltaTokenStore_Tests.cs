// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.Client.Offline;
using CommunityToolkit.Datasync.Client.Test.Helpers;
using CommunityToolkit.Datasync.Client.Test.Offline.Helpers;
using CommunityToolkit.Datasync.TestCommon.Databases;
using Microsoft.EntityFrameworkCore;
using TestData = CommunityToolkit.Datasync.TestCommon.TestData;

namespace CommunityToolkit.Datasync.Client.Test.Offline;

[ExcludeFromCodeCoverage]
public class DefaultDeltaTokenStore_Tests : BaseTest
{
    private readonly TestDbContext context = CreateContext();

    IDeltaTokenStore DeltaTokenStore { get => this.context.DeltaTokenStore; }

    [Fact]
    public async Task GetDeltaTokenAsync_ReturnsMinValueWhenMissing()
    {
        DateTimeOffset actual = await DeltaTokenStore.GetDeltaTokenAsync("abc", TestContext.Current.CancellationToken);
        actual.ToUnixTimeMilliseconds().Should().Be(0);
    }

    [Fact]
    public async Task GetDeltaTokenAsync_ReturnsValueWhenPresent()
    {
        DateTimeOffset expected = DateTimeOffset.UtcNow;
        this.context.DatasyncDeltaTokens.Add(new DatasyncDeltaToken() { Id = "abc", Value = expected.ToUnixTimeMilliseconds() });
        this.context.SaveChanges();
        DateTimeOffset actual = await DeltaTokenStore.GetDeltaTokenAsync("abc", TestContext.Current.CancellationToken);
        actual.ToUnixTimeMilliseconds().Should().Be(expected.ToUnixTimeMilliseconds());
    }

    [Theory]
    [MemberData(nameof(ClientTestData.InvalidIds), MemberType = typeof(ClientTestData))]
    public async Task GetDeltaTokenAsync_Throws_InvalidId(string queryId)
    {
        Func<Task> act = async () => _ = await DeltaTokenStore.GetDeltaTokenAsync(queryId);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ResetDeltaTokenAsync_Noop_WhenMissing()
    {
        Func<Task> act = async () =>
        {
            await DeltaTokenStore.ResetDeltaTokenAsync("abc");
            this.context.SaveChanges();
        };
        await act.Should().NotThrowAsync();
        this.context.DatasyncDeltaTokens.ToList().Should().BeEmpty();
    }

    [Fact]
    public async Task ResetDeltaTokenAsync_Removes_WhenPresent()
    {
        DateTimeOffset expected = DateTimeOffset.UtcNow;
        this.context.DatasyncDeltaTokens.Add(new DatasyncDeltaToken() { Id = "abc", Value = expected.ToUnixTimeMilliseconds() });
        this.context.SaveChanges();
        Func<Task> act = async () =>
        {
            await DeltaTokenStore.ResetDeltaTokenAsync("abc");
            this.context.SaveChanges();
        };
        await act.Should().NotThrowAsync();
        this.context.DatasyncDeltaTokens.ToList().Should().BeEmpty();
    }

    [Fact]
    public async Task ResetDeltaTokenAsync_PersistsImmediately_AndDetachesTrackedToken()
    {
        DateTimeOffset expected = DateTimeOffset.UtcNow;
        DatasyncDeltaToken token = new() { Id = "abc", Value = expected.ToUnixTimeMilliseconds() };
        this.context.DatasyncDeltaTokens.Add(token);
        this.context.SaveChanges();

        // Ensure the token is tracked and stage an unrelated unsaved entity change.
        (await this.context.DatasyncDeltaTokens.FindAsync(["abc"], TestContext.Current.CancellationToken)).Should().NotBeNull();
        ClientMovie unsavedMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(unsavedMovie);

        await DeltaTokenStore.ResetDeltaTokenAsync("abc", TestContext.Current.CancellationToken);

        this.context.Entry(token).State.Should().Be(EntityState.Detached);
        this.context.DatasyncDeltaTokens.Local.Should().BeEmpty();
        (await this.context.DatasyncDeltaTokens.FindAsync(["abc"], TestContext.Current.CancellationToken)).Should().BeNull();
        (await this.context.DatasyncDeltaTokens.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        this.context.Entry(unsavedMovie).State.Should().Be(EntityState.Added);
        (await this.context.Movies.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(ClientTestData.InvalidIds), MemberType = typeof(ClientTestData))]
    public async Task ResetDeltaTokenAsync_Throws_InvalidId(string queryId)
    {
        Func<Task> act = async () => await DeltaTokenStore.ResetDeltaTokenAsync(queryId);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task SetDeltaTokenAsync_Adds_WhenMissing()
    {
        DateTimeOffset value = DateTimeOffset.UtcNow;
        DatasyncDeltaToken expected = new() { Id = "abc", Value = value.ToUnixTimeMilliseconds() };
        Func<Task> act = async () =>
        {
            _ = await DeltaTokenStore.SetDeltaTokenAsync("abc", value);
            this.context.SaveChanges();
        };
        await act.Should().NotThrowAsync();
        this.context.DatasyncDeltaTokens.SingleOrDefault().Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task SetDeltaTokenAsync_Updates_WhenPresent()
    {
        this.context.DatasyncDeltaTokens.Add(new DatasyncDeltaToken() { Id = "abc", Value = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeMilliseconds() });
        this.context.SaveChanges();

        DateTimeOffset value = DateTimeOffset.UtcNow;
        DatasyncDeltaToken expected = new() { Id = "abc", Value = value.ToUnixTimeMilliseconds() };
        Func<Task> act = async () =>
        {
            _ = await DeltaTokenStore.SetDeltaTokenAsync("abc", value);
            this.context.SaveChanges();
        };

        await act.Should().NotThrowAsync();
        this.context.DatasyncDeltaTokens.SingleOrDefault().Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task SetDeltaTokenAsync_Updates_WhenUnsavedAdded()
    {
        DateTimeOffset initialValue = DateTimeOffset.UtcNow.AddMinutes(-5);
        DateTimeOffset updatedValue = initialValue.AddMinutes(5);

        _ = await DeltaTokenStore.SetDeltaTokenAsync("abc", initialValue, TestContext.Current.CancellationToken);
        DatasyncDeltaToken token = this.context.DatasyncDeltaTokens.Local.Should().ContainSingle(t => t.Id == "abc").Subject;
        token.Value.Should().Be(initialValue.ToUnixTimeMilliseconds());
        this.context.Entry(token).State.Should().Be(EntityState.Added);

        _ = await DeltaTokenStore.SetDeltaTokenAsync("abc", updatedValue, TestContext.Current.CancellationToken);
        token.Value.Should().Be(updatedValue.ToUnixTimeMilliseconds());
        this.context.Entry(token).State.Should().Be(EntityState.Added);

        Action save = () => _ = this.context.SaveChanges();
        save.Should().NotThrow();

        List<DatasyncDeltaToken> persistedTokens = await this.context.DatasyncDeltaTokens.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
        persistedTokens.Should().ContainSingle().Which.Should().BeEquivalentTo(new DatasyncDeltaToken() { Id = "abc", Value = updatedValue.ToUnixTimeMilliseconds() });
    }

    [Theory]
    [MemberData(nameof(ClientTestData.InvalidIds), MemberType = typeof(ClientTestData))]
    public async Task SetDeltaTokenAsync_Throws_InvalidId(string queryId)
    {
        Func<Task> act = async () => _ = await DeltaTokenStore.SetDeltaTokenAsync(queryId, DateTimeOffset.UtcNow);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task SetDeltaTokenAsync_Rollback_DetachesAddedToken()
    {
        DateTimeOffset value = DateTimeOffset.UtcNow;
        Action rollback = await DeltaTokenStore.SetDeltaTokenAsync("abc", value, TestContext.Current.CancellationToken);

        DatasyncDeltaToken added = this.context.DatasyncDeltaTokens.Local.Should().ContainSingle(t => t.Id == "abc").Subject;
        this.context.Entry(added).State.Should().Be(EntityState.Added);

        rollback();

        this.context.Entry(added).State.Should().Be(EntityState.Detached);
        this.context.DatasyncDeltaTokens.Local.Should().BeEmpty();
        this.context.SaveChanges();
        (await this.context.DatasyncDeltaTokens.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Fact]
    public async Task SetDeltaTokenAsync_Rollback_RestoresPersistedToken()
    {
        DateTimeOffset initial = DateTimeOffset.UtcNow.AddDays(-1);
        DateTimeOffset updated = DateTimeOffset.UtcNow;
        DatasyncDeltaToken token = new() { Id = "abc", Value = initial.ToUnixTimeMilliseconds() };
        this.context.DatasyncDeltaTokens.Add(token);
        this.context.SaveChanges();

        Action rollback = await DeltaTokenStore.SetDeltaTokenAsync("abc", updated, TestContext.Current.CancellationToken);

        token.Value.Should().Be(updated.ToUnixTimeMilliseconds());
        this.context.Entry(token).State.Should().Be(EntityState.Modified);

        rollback();

        token.Value.Should().Be(initial.ToUnixTimeMilliseconds());
        this.context.Entry(token).State.Should().Be(EntityState.Unchanged);
        this.context.SaveChanges();
        (await this.context.DatasyncDeltaTokens.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).Value.Should().Be(initial.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task SetDeltaTokenAsync_Rollback_RestoresUnsavedAddedToken()
    {
        DateTimeOffset first = DateTimeOffset.UtcNow.AddMinutes(-5);
        DateTimeOffset second = DateTimeOffset.UtcNow;

        _ = await DeltaTokenStore.SetDeltaTokenAsync("abc", first, TestContext.Current.CancellationToken);
        DatasyncDeltaToken token = this.context.DatasyncDeltaTokens.Local.Should().ContainSingle(t => t.Id == "abc").Subject;
        this.context.Entry(token).State.Should().Be(EntityState.Added);

        Action secondRollback = await DeltaTokenStore.SetDeltaTokenAsync("abc", second, TestContext.Current.CancellationToken);
        token.Value.Should().Be(second.ToUnixTimeMilliseconds());
        this.context.Entry(token).State.Should().Be(EntityState.Added);

        secondRollback();

        token.Value.Should().Be(first.ToUnixTimeMilliseconds());
        this.context.Entry(token).State.Should().Be(EntityState.Added);
        this.context.SaveChanges();
        (await this.context.DatasyncDeltaTokens.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).Value.Should().Be(first.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task SetDeltaTokenAsync_Rollback_RestoresModifiedToken()
    {
        DateTimeOffset persisted = DateTimeOffset.UtcNow.AddDays(-2);
        DateTimeOffset firstUpdate = DateTimeOffset.UtcNow.AddDays(-1);
        DateTimeOffset secondUpdate = DateTimeOffset.UtcNow;

        DatasyncDeltaToken token = new() { Id = "abc", Value = persisted.ToUnixTimeMilliseconds() };
        this.context.DatasyncDeltaTokens.Add(token);
        this.context.SaveChanges();

        _ = await DeltaTokenStore.SetDeltaTokenAsync("abc", firstUpdate, TestContext.Current.CancellationToken);
        this.context.Entry(token).State.Should().Be(EntityState.Modified);

        Action secondRollback = await DeltaTokenStore.SetDeltaTokenAsync("abc", secondUpdate, TestContext.Current.CancellationToken);
        token.Value.Should().Be(secondUpdate.ToUnixTimeMilliseconds());
        this.context.Entry(token).State.Should().Be(EntityState.Modified);

        secondRollback();

        token.Value.Should().Be(firstUpdate.ToUnixTimeMilliseconds());
        this.context.Entry(token).State.Should().Be(EntityState.Modified);
        this.context.SaveChanges();
        (await this.context.DatasyncDeltaTokens.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).Value.Should().Be(firstUpdate.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task SetDeltaTokenAsync_Rollback_NoopWhenValueUnchanged()
    {
        DateTimeOffset value = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        DateTimeOffset sameMillisecond = value.AddTicks(500);

        DatasyncDeltaToken persisted = new() { Id = "abc", Value = value.ToUnixTimeMilliseconds() };
        this.context.DatasyncDeltaTokens.Add(persisted);
        this.context.SaveChanges();

        Action persistedRollback = await DeltaTokenStore.SetDeltaTokenAsync("abc", sameMillisecond, TestContext.Current.CancellationToken);
        this.context.Entry(persisted).State.Should().Be(EntityState.Unchanged);
        persistedRollback();
        persisted.Value.Should().Be(value.ToUnixTimeMilliseconds());
        this.context.Entry(persisted).State.Should().Be(EntityState.Unchanged);

        _ = await DeltaTokenStore.SetDeltaTokenAsync("def", value, TestContext.Current.CancellationToken);
        DatasyncDeltaToken added = this.context.DatasyncDeltaTokens.Local.Single(t => t.Id == "def");
        this.context.Entry(added).State.Should().Be(EntityState.Added);

        Action addedRollback = await DeltaTokenStore.SetDeltaTokenAsync("def", sameMillisecond, TestContext.Current.CancellationToken);
        this.context.Entry(added).State.Should().Be(EntityState.Added);
        addedRollback();
        added.Value.Should().Be(value.ToUnixTimeMilliseconds());
        this.context.Entry(added).State.Should().Be(EntityState.Added);
    }
}
