// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using AwesomeAssertions;
using CommunityToolkit.Datasync.Server.Abstractions.Json;
using CommunityToolkit.Datasync.Server.CosmosDb.Test.Models;
using CommunityToolkit.Datasync.TestCommon;
using CommunityToolkit.Datasync.TestCommon.Databases;
using CommunityToolkit.Datasync.TestCommon.Fixtures;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using System.Collections.ObjectModel;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CommunityToolkit.Datasync.Server.CosmosDb.Test;

[ExcludeFromCodeCoverage]
public sealed class CosmosSdkDatabaseFixture() : CosmosDatabaseFixture(ConnectionStrings.CosmosSdk);

[ExcludeFromCodeCoverage]
[CollectionDefinition("CosmosSdkTestsCollection")]
public sealed class CosmosSdkTestsCollection : ICollectionFixture<CosmosSdkDatabaseFixture>;

[ExcludeFromCodeCoverage]
[Collection("CosmosSdkTestsCollection")]
public class CosmosDbRepository_Tests(CosmosSdkDatabaseFixture fixture) : RepositoryTests<CosmosDbMovie>, IAsyncLifetime
{
    #region Setup
    private readonly Random random = new();
    private readonly string databaseName = $"Movies-{Guid.NewGuid():N}";
    private readonly List<CosmosDbMovie> movies = [];

    private CosmosClient _client;
    private Container _container;
    private CosmosTableRepository<CosmosDbMovie> _repository;

    override protected bool CanRunLiveTests() => true;

    protected override async Task<CosmosDbMovie> GetEntityAsync(string id)
    {
        try
        {
            return await this._container.ReadItemAsync<CosmosDbMovie>(id, new PartitionKey(id));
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
        return Task.FromResult(exists ? this.movies[this.random.Next(this.movies.Count)].Id : Guid.NewGuid().ToString());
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

        this._container = await database.CreateContainerIfNotExistsAsync(new ContainerProperties("Movies", "/id")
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

        foreach (CosmosDbMovie movie in TestCommon.TestData.Movies.OfType<CosmosDbMovie>())
        {
            movie.UpdatedAt = DateTimeOffset.UtcNow;
            movie.Version = Guid.NewGuid().ToByteArray();
            _ = await this._container.CreateItemAsync(movie, new PartitionKey(movie.Id));
            this.movies.Add(movie);
        }

        this._repository = new CosmosTableRepository<CosmosDbMovie>(
            this._client,
            new CosmosSingleTableOptions<CosmosDbMovie>(this.databaseName, "Movies")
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
    [InlineData("\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData(" ")]
    [InlineData("*")]
    public async Task DeleteAsync_Throws412_WhenETagMismatchesOrIsInvalidHeaderValue(string candidateEtag)
    {
        Assert.SkipUnless(CanRunLiveTests(), "Live tests are not enabled.");

        IRepository<CosmosDbMovie> repository = await GetPopulatedRepositoryAsync();
        string id = await GetRandomEntityIdAsync(true);
        CosmosDbMovie expected = await GetEntityAsync(id);
        byte[] staleVersion = System.Text.Encoding.UTF8.GetBytes(candidateEtag);

        Func<Task> act = async () => await repository.DeleteAsync(id, staleVersion, TestContext.Current.CancellationToken);
        (await act.Should().ThrowAsync<HttpException>()).WithStatusCode(412).And.WithPayload(expected);
    }

    [Theory]
    [InlineData("\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData(" ")]
    [InlineData("*")]
    public async Task ReplaceAsync_Throws412_WhenETagMismatchesOrIsInvalidHeaderValue(string candidateEtag)
    {
        Assert.SkipUnless(CanRunLiveTests(), "Live tests are not enabled.");

        IRepository<CosmosDbMovie> repository = await GetPopulatedRepositoryAsync();
        string id = await GetRandomEntityIdAsync(true);
        CosmosDbMovie replacement = TestCommon.TestData.Movies.OfType<CosmosDbMovie>(TestCommon.TestData.Movies.BlackPanther, id);
        CosmosDbMovie expected = await GetEntityAsync(id);
        byte[] staleVersion = System.Text.Encoding.UTF8.GetBytes(candidateEtag);

        Func<Task> act = async () => await repository.ReplaceAsync(replacement, staleVersion, TestContext.Current.CancellationToken);
        (await act.Should().ThrowAsync<HttpException>()).WithStatusCode(412).And.WithPayload(expected);
    }

    [Fact]
    public async Task DeleteAndReplaceAsync_Throw404_WhenEntityMissingAndVersionIsNonAscii()
    {
        Assert.SkipUnless(CanRunLiveTests(), "Live tests are not enabled.");

        IRepository<CosmosDbMovie> repository = await GetPopulatedRepositoryAsync();
        string missingId = await GetRandomEntityIdAsync(false);
        byte[] nonAsciiVersion = [0x80, 0xFF, 0x01, 0x02];
        CosmosDbMovie replacement = TestCommon.TestData.Movies.OfType<CosmosDbMovie>(TestCommon.TestData.Movies.BlackPanther, missingId);

        Func<Task> deleteAct = async () => await repository.DeleteAsync(missingId, nonAsciiVersion, TestContext.Current.CancellationToken);
        (await deleteAct.Should().ThrowAsync<HttpException>()).WithStatusCode(404);

        Func<Task> replaceAct = async () => await repository.ReplaceAsync(replacement, nonAsciiVersion, TestContext.Current.CancellationToken);
        (await replaceAct.Should().ThrowAsync<HttpException>()).WithStatusCode(404);
    }
}
