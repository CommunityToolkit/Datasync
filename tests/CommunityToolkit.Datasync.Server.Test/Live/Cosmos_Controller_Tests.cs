// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.Server.EntityFrameworkCore;
using CommunityToolkit.Datasync.Server.Test.Helpers;
using CommunityToolkit.Datasync.TestCommon;
using CommunityToolkit.Datasync.TestCommon.Databases;
using CommunityToolkit.Datasync.TestCommon.Fixtures;
using Microsoft.EntityFrameworkCore;

namespace CommunityToolkit.Datasync.Server.Test.Live;

[ExcludeFromCodeCoverage]
[Collection("LiveTestsCollection")]
public class Cosmos_Controller_Tests(CosmosDatabaseFixture cosmosFixture, DatabaseFixture fixture, ITestOutputHelper output) : LiveControllerTests<CosmosEntityMovie>(), IClassFixture<CosmosDatabaseFixture>, IAsyncLifetime
{
    #region Setup
    private readonly Random random = new();
    private List<CosmosEntityMovie> movies = [];

    public async ValueTask InitializeAsync()
    {
        // Note: we don't clear entities on every run to speed up the test runs.  This can only be done because
        // the tests are read-only (associated with the query and get capabilities).  If the test being run writes
        // to the database then change clearEntities to true.
        output.WriteLine($"CosmosIsInitialized = {fixture.CosmosIsInitialized}");
        Context = await CosmosDbContext.CreateContextAsync(cosmosFixture, output, clearEntities: !fixture.CosmosIsInitialized);
        this.movies = await Context.Movies.AsNoTracking().ToListAsync();
        fixture.CosmosIsInitialized = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (Context is not null)
        {
            await Context.DisposeAsync();
        }
    }

    private CosmosDbContext Context { get; set; }

    protected override string DriverName { get; } = "Cosmos";

    protected override bool CanRunLiveTests() => true;

    // We don't support querying date components in Cosmos because the underlying database doesn't support it.
    // See https://learn.microsoft.com/en-us/azure/cosmos-db/sql/sql-query-date-time-functions for more information.
    protected override bool CanQueryDateComponents() => false;

    // We don't support complex math (like floor() and ceiling()) in Cosmos because the underlying database doesn't support it.
    protected override bool CanDoComplexMath() => false;

    protected override async Task<CosmosEntityMovie> GetEntityAsync(string id)
        => await Context.Movies.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id);

    protected override async Task<int> GetEntityCountAsync()
        => await Context.Movies.CountAsync();

    protected override Task<IRepository<CosmosEntityMovie>> GetPopulatedRepositoryAsync()
        => Task.FromResult<IRepository<CosmosEntityMovie>>(new EntityTableRepository<CosmosEntityMovie>(Context));

    protected override Task<string> GetRandomEntityIdAsync(bool exists)
        => Task.FromResult(exists ? this.movies[this.random.Next(this.movies.Count)].Id : Guid.NewGuid().ToString());
    #endregion

    /// <summary>
    /// We test the 400 Bad Request client-side evaluation error here because Cosmos has more restrictions than most,
    /// so it's easier to test the code path. Note: EF Core 11 translates numeric division (<c>year div 1000.5</c>)
    /// to Cosmos SQL, so we use date-component extraction on <c>DateOnly</c> (<c>year(releaseDate)</c>) which
    /// remains untranslatable in EF Core Cosmos.
    /// </summary>
    [Fact]
    public async Task ClientSideEvaluation_Produces_400BadRequest()
    {
        Assert.SkipUnless(CanRunLiveTests(), "Live tests are not enabled.");

        IRepository<CosmosEntityMovie> repository = await GetPopulatedRepositoryAsync();
        TableController<CosmosEntityMovie> tableController = new(repository);
        tableController.ControllerContext.HttpContext = CreateHttpContext(HttpMethod.Get, $"{MovieEndpoint}?$filter=year(releaseDate) eq 1994");

        Func<Task> act = async () => _ = await tableController.QueryAsync();

        (await act.Should().ThrowAsync<HttpException>()).WithStatusCode(400);
    }
}
