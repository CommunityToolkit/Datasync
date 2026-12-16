// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using AwesomeAssertions;
using CommunityToolkit.Datasync.Server.Abstractions.Json;
using CommunityToolkit.Datasync.Server.CosmosDb.Test.Models;
using CommunityToolkit.Datasync.Server.CosmosDb.Test.Options;
using CommunityToolkit.Datasync.TestCommon;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using System.Collections.ObjectModel;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using TestData = CommunityToolkit.Datasync.TestCommon.TestData;

namespace CommunityToolkit.Datasync.Server.CosmosDb.Test;

[ExcludeFromCodeCoverage]
[Collection("CosmosSdkTestsCollection")]
public class PackedKeyRepository_Tests(CosmosSdkDatabaseFixture fixture) : RepositoryTests<CosmosDbMovie>, IAsyncLifetime
{
    #region Setup
    private readonly Random random = new();
    private readonly string databaseName = $"MoviesPacked-{Guid.NewGuid():N}";
    private string existingTargetId = string.Empty;

    private CosmosClient _client;
    private Container _container;
    private CosmosTableRepository<CosmosDbMovie> _repository;

    override protected bool CanRunLiveTests() => true;

    protected override async Task<CosmosDbMovie> GetEntityAsync(string id)
    {
        try
        {
            string[] parts = id.Split(':');

            if (parts.Length != 2)
            {
                throw new ArgumentException("Invalid ID format");
            }

            if (!int.TryParse(parts[1], out int year))
            {
                throw new ArgumentException("Invalid ID Part");
            }

            return await this._container.ReadItemAsync<CosmosDbMovie>(id, new PartitionKey(year));
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    protected override async Task<int> GetEntityCountAsync()
    {
        return await this._container.GetItemLinqQueryable<CosmosDbMovie>().CountAsync();
    }

    protected override Task<IRepository<CosmosDbMovie>> GetPopulatedRepositoryAsync()
    {
        return Task.FromResult<IRepository<CosmosDbMovie>>(this._repository);
    }

    protected override Task<string> GetRandomEntityIdAsync(bool exists)
    {
        // Cosmos DB partition keys are immutable; RepositoryTests mutates existing entities using
        // TestData.Movies.BlackPanther (Year = 2018), so the target existing movie must reside in partition 2018.
        return Task.FromResult(exists ? this.existingTargetId : $"{Guid.NewGuid()}:{TestData.Movies.BlackPanther.Year}");
    }

    public async ValueTask InitializeAsync()
    {
        this._client = fixture.CreateCosmosClient(options =>
        {
            options.UseSystemTextJsonSerializerWithOptions = new(JsonSerializerDefaults.Web)
            {
                AllowTrailingCommas = true,
                Converters =
                {
                    new JsonStringEnumConverter(),
                    new DateTimeOffsetConverter(),
                    new DateTimeConverter(),
                    new TimeOnlyConverter(),
                    new SpatialGeoJsonConverter()
                },
                DefaultIgnoreCondition = JsonIgnoreCondition.Never,
                DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
                IgnoreReadOnlyFields = true,
                IgnoreReadOnlyProperties = true,
                IncludeFields = true,
                NumberHandling = JsonNumberHandling.AllowReadingFromString,
                PropertyNameCaseInsensitive = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                ReadCommentHandling = JsonCommentHandling.Skip
            };
        });

        Database database = await this._client.CreateDatabaseIfNotExistsAsync(this.databaseName);

        this._container = await database.CreateContainerIfNotExistsAsync(new ContainerProperties("Movies", "/year")
        {
            IndexingPolicy = new IndexingPolicy()
            {
                CompositeIndexes =
                {
                    new Collection<CompositePath>()
                    {
                        new() { Path = "/updatedAt", Order = CompositePathSortOrder.Ascending },
                        new() { Path = "/id", Order = CompositePathSortOrder.Ascending }
                    },
                    new Collection<CompositePath>()
                    {
                        new() { Path = "/releaseDate", Order = CompositePathSortOrder.Ascending },
                        new() { Path = "/id", Order = CompositePathSortOrder.Ascending }
                    }
                }
            }
        });

        List<CosmosDbMovie> seedMovies = [.. TestData.Movies.OfType<CosmosDbMovie>()];
        int targetIndex = this.random.Next(seedMovies.Count);
        seedMovies[targetIndex].Year = TestData.Movies.BlackPanther.Year;

        for (int i = 0; i < seedMovies.Count; i++)
        {
            CosmosDbMovie movie = seedMovies[i];
            movie.Id = $"{Guid.NewGuid()}:{movie.Year}";
            movie.UpdatedAt = DateTimeOffset.UtcNow;
            movie.Version = Guid.NewGuid().ToByteArray();
            _ = await this._container.CreateItemAsync(movie, new PartitionKey(movie.Year));
            if (i == targetIndex)
            {
                this.existingTargetId = movie.Id;
            }
        }

        this._repository = new CosmosTableRepository<CosmosDbMovie>(
            this._client,
            new PackedKeyOptions(this.databaseName, "Movies")
        );
    }

    public async ValueTask DisposeAsync()
    {
        if (this._client != null)
        {
            try
            {
                await this._client.GetDatabase(this.databaseName).DeleteAsync();
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                // Ignore
            }
            finally
            {
                this._client.Dispose();
            }
        }
    }
    #endregion

    [Theory]
    [InlineData("BadId")]
    [InlineData("12345-12345")]
    public async Task ReadAsync_Throws_OnMalformedId(string id)
    {
        Assert.SkipUnless(CanRunLiveTests(), "Live tests are not enabled.");

        IRepository<CosmosDbMovie> Repository = await GetPopulatedRepositoryAsync();
        Func<Task> act = async () => _ = await Repository.ReadAsync(id);

        (await act.Should().ThrowAsync<HttpException>()).WithStatusCode(400);
    }

    [Theory]
    [InlineData("BadId")]
    [InlineData("12345-12345")]
    public async Task DeleteAsync_Throws_OnMalformedIds(string id)
    {
        Assert.SkipUnless(CanRunLiveTests(), "Live tests are not enabled.");

        IRepository<CosmosDbMovie> Repository = await GetPopulatedRepositoryAsync();
        Func<Task> act = async () => await Repository.DeleteAsync(id);

        (await act.Should().ThrowAsync<HttpException>()).WithStatusCode(400);
        (await GetEntityCountAsync()).Should().Be(TestData.Movies.Count<CosmosDbMovie>());
    }
}
