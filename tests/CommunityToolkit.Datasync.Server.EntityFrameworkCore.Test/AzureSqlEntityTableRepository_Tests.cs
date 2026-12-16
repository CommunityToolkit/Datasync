// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.TestCommon;
using CommunityToolkit.Datasync.TestCommon.Databases;
using CommunityToolkit.Datasync.TestCommon.Fixtures;
using Microsoft.EntityFrameworkCore;

#pragma warning disable CS9113 // Parameter is unread.

namespace CommunityToolkit.Datasync.Server.EntityFrameworkCore.Test;

[ExcludeFromCodeCoverage]
[Collection("LiveTestsCollection")]
public class AzureSqlEntityTableRepository_Tests(MsSqlDatabaseFixture fixture, ITestOutputHelper output) : RepositoryTests<AzureSqlEntityMovie>, IClassFixture<MsSqlDatabaseFixture>, IAsyncLifetime
{
    #region Setup
    private readonly Random random = new();
    private List<AzureSqlEntityMovie> movies = [];

    public async ValueTask InitializeAsync()
    {
        Context = await AzureSqlDbContext.CreateContextAsync(fixture.ConnectionString, output);
        this.movies = await Context.Movies.AsNoTracking().ToListAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (Context is not null)
        {
            await Context.DisposeAsync();
        }
    }

    private AzureSqlDbContext Context { get; set; }

    protected override bool CanRunLiveTests() => true;

    protected override async Task<AzureSqlEntityMovie> GetEntityAsync(string id)
        => await Context.Movies.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id);

    protected override async Task<int> GetEntityCountAsync()
        => await Context.Movies.CountAsync();

    protected override Task<IRepository<AzureSqlEntityMovie>> GetPopulatedRepositoryAsync()
        => Task.FromResult<IRepository<AzureSqlEntityMovie>>(new EntityTableRepository<AzureSqlEntityMovie>(Context));

    protected override Task<string> GetRandomEntityIdAsync(bool exists)
        => Task.FromResult(exists ? this.movies[this.random.Next(this.movies.Count)].Id : Guid.NewGuid().ToString());
    #endregion

    [Fact]
    public async Task CompatibilityLevel150_SupportsPagedQueryAndTriggerManagedUpdates()
    {
        Assert.SkipUnless(CanRunLiveTests(), "Live tests are not enabled.");

        CancellationToken token = TestContext.Current.CancellationToken;
        await using AzureSqlDbContext context = await AzureSqlDbContext.CreateContextAsync(fixture.ConnectionString, output, useCompatibilityLevel150: true);
        int level = await context.Database.SqlQuery<int>($"SELECT CAST(compatibility_level AS int) AS Value FROM sys.databases WHERE database_id = DB_ID()").SingleAsync(token);
        level.Should().Be(150);

        EntityTableRepository<AzureSqlEntityMovie> repository = new(context);
        string[] ids = await context.Movies.AsNoTracking()
            .Select(movie => movie.Id)
            .OrderBy(id => id)
            .Take(3)
            .ToArrayAsync(token);
        IQueryable<AzureSqlEntityMovie> query = await repository.AsQueryableAsync(token);
        IList<AzureSqlEntityMovie> page = await repository.ToListAsync(query.Where(movie => ids.Contains(movie.Id) && !movie.Deleted)
            .OrderBy(movie => movie.Id).Skip(1).Take(1), token);
        AzureSqlEntityMovie existing = page.Should().ContainSingle().Subject;
        existing.Id.Should().Be(ids[1]);
        existing.UpdatedAt.Should().NotBeNull();
        existing.Version.Should().NotBeNullOrEmpty();

        byte[] originalVersion = existing.Version;
        DateTimeOffset originalUpdatedAt = existing.UpdatedAt.Value;
        await Task.Delay(50, token);
        existing.Title = "Compatibility level 150";
        await repository.ReplaceAsync(existing, originalVersion, token);
        AzureSqlEntityMovie updated = await repository.ReadAsync(existing.Id, token);
        updated.Title.Should().Be(existing.Title);
        updated.UpdatedAt.Should().NotBeNull().And.BeAfter(originalUpdatedAt);
        updated.Version.Should().NotBeNullOrEmpty().And.NotEqual(originalVersion);

        Func<Task> replaceWithStaleVersion = async () => await repository.ReplaceAsync(existing, originalVersion, token);
        (await replaceWithStaleVersion.Should().ThrowAsync<HttpException>()).WithStatusCode(412).And.WithPayload(updated);

        AzureSqlEntityMovie created = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = "Created at compat 150",
            Year = 2025,
            Duration = 120,
            ReleaseDate = new DateOnly(2025, 1, 15)
        };
        await repository.CreateAsync(created, token);
        AzureSqlEntityMovie storedCreated = await repository.ReadAsync(created.Id, token);
        storedCreated.Title.Should().Be(created.Title);
        storedCreated.UpdatedAt.Should().NotBeNull();
        storedCreated.Version.Should().NotBeNullOrEmpty();

        await repository.DeleteAsync(storedCreated.Id, storedCreated.Version, token);
        Func<Task> readDeleted = async () => await repository.ReadAsync(storedCreated.Id, token);
        (await readDeleted.Should().ThrowAsync<HttpException>()).WithStatusCode(404);
    }

    [Fact]
    public void EntityTableRepository_BadDbSet_Throws()
    {
        Assert.SkipUnless(CanRunLiveTests(), "Live tests are not enabled.");
        Action act = () => _ = new EntityTableRepository<EntityTableData>(Context);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void EntityTableRepository_GoodDbSet_Works()
    {
        Assert.SkipUnless(CanRunLiveTests(), "Live tests are not enabled.");
        Action act = () => _ = new EntityTableRepository<AzureSqlEntityMovie>(Context);
        act.Should().NotThrow();
    }

    [Fact]
    public async Task WrapExceptionAsync_ThrowsConflictException_WhenDbConcurrencyUpdateExceptionThrown()
    {
        Assert.SkipUnless(CanRunLiveTests(), "Live tests are not enabled.");
        EntityTableRepository<AzureSqlEntityMovie> repository = await GetPopulatedRepositoryAsync() as EntityTableRepository<AzureSqlEntityMovie>;
        string id = await GetRandomEntityIdAsync(true);
        AzureSqlEntityMovie expectedPayload = await GetEntityAsync(id);

        static Task innerAction() => throw new DbUpdateConcurrencyException("Concurrency exception");

        Func<Task> act = async () => await repository.WrapExceptionAsync(id, innerAction);
        (await act.Should().ThrowAsync<HttpException>()).WithStatusCode(409).And.WithPayload(expectedPayload);
    }

    [Fact]
    public async Task WrapExceptionAsync_ThrowsRepositoryException_WhenDbUpdateExceptionThrown()
    {
        Assert.SkipUnless(CanRunLiveTests(), "Live tests are not enabled.");
        EntityTableRepository<AzureSqlEntityMovie> repository = await GetPopulatedRepositoryAsync() as EntityTableRepository<AzureSqlEntityMovie>;
        string id = await GetRandomEntityIdAsync(true);
        AzureSqlEntityMovie expectedPayload = await GetEntityAsync(id);

        static Task innerAction() => throw new DbUpdateException("Non-concurrency exception");

        Func<Task> act = async () => await repository.WrapExceptionAsync(id, innerAction);
        await act.Should().ThrowAsync<RepositoryException>();
    }
}