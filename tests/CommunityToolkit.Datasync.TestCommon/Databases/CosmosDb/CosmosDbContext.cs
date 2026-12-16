// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.TestCommon.Fixtures;
using Microsoft.Azure.Cosmos;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using System.Collections.ObjectModel;
using System.Net;
using Xunit;

namespace CommunityToolkit.Datasync.TestCommon.Databases;

[ExcludeFromCodeCoverage]
public class CosmosDbContext(DbContextOptions<CosmosDbContext> options) : BaseDbContext<CosmosDbContext, CosmosEntityMovie>(options)
{
    public const string DefaultDatabaseName = "unittests";
    public const string DefaultContainerName = "Movies";

    public static async Task<CosmosDbContext> CreateContextAsync(string connectionString, ITestOutputHelper output = null, bool clearEntities = true)
        => await CreateContextAsync(connectionString, cosmosOptionsAction: null, output, clearEntities, DefaultDatabaseName);

    public static async Task<CosmosDbContext> CreateContextAsync(CosmosDatabaseFixture fixture, ITestOutputHelper output = null, bool clearEntities = true, string databaseName = DefaultDatabaseName)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        return await CreateContextAsync(fixture.ConnectionString, fixture.ConfigureCosmosDbContextOptions, output, clearEntities, databaseName);
    }

    private static async Task<CosmosDbContext> CreateContextAsync(
        string connectionString,
        Action<CosmosDbContextOptionsBuilder> cosmosOptionsAction,
        ITestOutputHelper output,
        bool clearEntities,
        string databaseName)
    {
        if (string.IsNullOrEmpty(connectionString))
        {
            throw new ArgumentNullException(nameof(connectionString));
        }

        DbContextOptionsBuilder<CosmosDbContext> optionsBuilder = new DbContextOptionsBuilder<CosmosDbContext>()
            .UseCosmos(connectionString, databaseName: databaseName, cosmosOptionsAction)
            .EnableLogging(output);
        CosmosDbContext context = new(optionsBuilder.Options);

        await context.EnsureContainerProvisionedAsync(databaseName);
        await context.InitializeDatabaseAsync(clearEntities);
        await context.PopulateDatabaseAsync();
        return context;
    }

    /// <summary>
    /// Ensures the test database and <c>Movies</c> container exist with the required partition key (<c>/id</c>)
    /// and composite indexes for Datasync/OData ordering queries. If the container already exists (for example,
    /// on a pre-provisioned live Azure Cosmos DB account with key-based metadata write access disabled), no
    /// metadata write is performed.
    /// </summary>
    internal async Task EnsureContainerProvisionedAsync(string databaseName)
    {
        CosmosClient client = Database.GetCosmosClient();
        Container container = client.GetContainer(databaseName, DefaultContainerName);

        try
        {
            _ = await container.ReadContainerAsync();
            return;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Database or container does not exist yet; provision it below.
        }

        DatabaseResponse databaseResponse = await client.CreateDatabaseIfNotExistsAsync(databaseName);
        ContainerProperties containerProperties = CreateMoviesContainerProperties(DefaultContainerName);
        _ = await databaseResponse.Database.CreateContainerIfNotExistsAsync(containerProperties);
    }

    /// <summary>
    /// Builds the <see cref="ContainerProperties"/> for the EF Core <c>Movies</c> container, including the
    /// <c>/id</c> partition key and all composite indexes required by the repository and OData controller suites.
    /// </summary>
    public static ContainerProperties CreateMoviesContainerProperties(string containerName = DefaultContainerName)
    {
        ContainerProperties properties = new(containerName, "/id")
        {
            IndexingPolicy = new IndexingPolicy
            {
                IndexingMode = IndexingMode.Consistent,
                Automatic = true
            }
        };

        properties.IndexingPolicy.IncludedPaths.Add(new IncludedPath { Path = "/*" });
        properties.IndexingPolicy.ExcludedPaths.Add(new ExcludedPath { Path = "/\"_etag\"/?" });

        string[] singleOrderFields =
        [
            "/BestPictureWinner",
            "/Duration",
            "/Rating",
            "/ReleaseDate",
            "/Title",
            "/UpdatedAt",
            "/Year"
        ];

        foreach (string field in singleOrderFields)
        {
            properties.IndexingPolicy.CompositeIndexes.Add(new Collection<CompositePath>
            {
                new() { Path = field, Order = CompositePathSortOrder.Ascending },
                new() { Path = "/id", Order = CompositePathSortOrder.Ascending }
            });
            properties.IndexingPolicy.CompositeIndexes.Add(new Collection<CompositePath>
            {
                new() { Path = field, Order = CompositePathSortOrder.Descending },
                new() { Path = "/id", Order = CompositePathSortOrder.Ascending }
            });
        }

        CompositePathSortOrder[] orders = [CompositePathSortOrder.Ascending, CompositePathSortOrder.Descending];
        foreach (CompositePathSortOrder yearOrder in orders)
        {
            foreach (CompositePathSortOrder titleOrder in orders)
            {
                properties.IndexingPolicy.CompositeIndexes.Add(new Collection<CompositePath>
                {
                    new() { Path = "/Year", Order = yearOrder },
                    new() { Path = "/Title", Order = titleOrder },
                    new() { Path = "/id", Order = CompositePathSortOrder.Ascending }
                });
            }
        }

        return properties;
    }

    internal async Task InitializeDatabaseAsync(bool clearEntities)
    {
        if (clearEntities)
        {
            List<CosmosEntityMovie> movies = await Movies.ToListAsync();
            if (movies.Count > 0)
            {
                RemoveRange(movies);
                await SaveChangesAsync();
            }
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CosmosEntityMovie>(builder =>
        {
            builder.ToContainer(DefaultContainerName);
            builder.HasNoDiscriminator();
            builder.HasPartitionKey(model => model.Id);
            builder.Property(model => model.EntityTag).IsETagConcurrency();
        });
        base.OnModelCreating(modelBuilder);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateOnly>().HaveConversion<DateOnlyConverter>();
        base.ConfigureConventions(configurationBuilder);
    }

    internal class DateOnlyConverter : ValueConverter<DateOnly, string>
    {
        private const string format = "yyyy-MM-dd";
        public DateOnlyConverter() : base(d => d.ToString(format), d => DateOnly.ParseExact(d, format))
        {
        }
    }
}
