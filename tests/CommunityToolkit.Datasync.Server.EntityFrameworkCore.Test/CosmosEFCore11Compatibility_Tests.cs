// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.TestCommon;
using CommunityToolkit.Datasync.TestCommon.Databases;
using CommunityToolkit.Datasync.TestCommon.Fixtures;
using CommunityToolkit.Datasync.TestCommon.Models;
using Microsoft.Azure.Cosmos;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace CommunityToolkit.Datasync.Server.EntityFrameworkCore.Test;

[ExcludeFromCodeCoverage]
public sealed class CosmosEFCore11CompatFixture : CosmosDatabaseFixture
{
    public string DatabaseName { get; } = $"ef11compat-{Guid.NewGuid():N}";
    public CosmosClient RawClient { get; private set; }
    public Database RawDatabase { get; private set; }

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        RawClient = CreateCosmosClient();
        RawDatabase = (await RawClient.CreateDatabaseIfNotExistsAsync(DatabaseName)).Database;
        _ = await RawDatabase.CreateContainerIfNotExistsAsync(CosmosDbContext.CreateMoviesContainerProperties("Movies"));
        _ = await RawDatabase.CreateContainerIfNotExistsAsync(new ContainerProperties("SharedItems", "/TenantId"));
        _ = await RawDatabase.CreateContainerIfNotExistsAsync(new ContainerProperties("OptionalItems", "/id"));
        _ = await RawDatabase.CreateContainerIfNotExistsAsync(new ContainerProperties("SynthesizedItems", "/Category"));
    }

    public override async ValueTask DisposeAsync()
    {
        if (RawClient is not null)
        {
            try
            {
                await RawClient.GetDatabase(DatabaseName).DeleteAsync();
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                // Ignore if already deleted.
            }
            finally
            {
                RawClient.Dispose();
            }
        }

        await base.DisposeAsync();
    }
}

[ExcludeFromCodeCoverage]
[Collection("LiveTestsCollection")]
public class CosmosEFCore11Compatibility_Tests(CosmosEFCore11CompatFixture fixture, ITestOutputHelper output)
    : IClassFixture<CosmosEFCore11CompatFixture>
{
    private CosmosDbContext CreateMoviesContext()
    {
        DbContextOptionsBuilder<CosmosDbContext> optionsBuilder = new DbContextOptionsBuilder<CosmosDbContext>()
            .UseCosmos(fixture.ConnectionString, fixture.DatabaseName, fixture.ConfigureCosmosDbContextOptions)
            .EnableLogging(output);
        return new CosmosDbContext(optionsBuilder.Options);
    }

    private CosmosCompatDbContext CreateCompatContext()
    {
        DbContextOptionsBuilder<CosmosCompatDbContext> optionsBuilder = new DbContextOptionsBuilder<CosmosCompatDbContext>()
            .UseCosmos(fixture.ConnectionString, fixture.DatabaseName, fixture.ConfigureCosmosDbContextOptions)
            .EnableLogging(output);
        return new CosmosCompatDbContext(optionsBuilder.Options);
    }

    private async Task<JsonObject> CreateRawDocumentAsync(string containerName, string partitionKey, JsonObject document, CancellationToken cancellationToken)
    {
        Container container = fixture.RawDatabase.GetContainer(containerName);
        byte[] bytes = Encoding.UTF8.GetBytes(document.ToJsonString());
        using MemoryStream stream = new(bytes);
        using ResponseMessage response = await container.CreateItemStreamAsync(stream, new PartitionKey(partitionKey), cancellationToken: cancellationToken);
        response.EnsureSuccessStatusCode();
        using StreamReader reader = new(response.Content);
        return JsonNode.Parse(await reader.ReadToEndAsync(cancellationToken))!.AsObject();
    }

    private async Task<JsonObject> ReadRawDocumentAsync(string containerName, string id, string partitionKey, CancellationToken cancellationToken)
    {
        Container container = fixture.RawDatabase.GetContainer(containerName);
        using ResponseMessage response = await container.ReadItemStreamAsync(id, new PartitionKey(partitionKey), cancellationToken: cancellationToken);
        response.EnsureSuccessStatusCode();
        using StreamReader reader = new(response.Content);
        return JsonNode.Parse(await reader.ReadToEndAsync(cancellationToken))!.AsObject();
    }

    private async Task<JsonObject> ReplaceRawDocumentAsync(string containerName, string id, string partitionKey, JsonObject document, CancellationToken cancellationToken)
    {
        Container container = fixture.RawDatabase.GetContainer(containerName);
        byte[] bytes = Encoding.UTF8.GetBytes(document.ToJsonString());
        using MemoryStream stream = new(bytes);
        using ResponseMessage response = await container.ReplaceItemStreamAsync(stream, id, new PartitionKey(partitionKey), cancellationToken: cancellationToken);
        response.EnsureSuccessStatusCode();
        using StreamReader reader = new(response.Content);
        return JsonNode.Parse(await reader.ReadToEndAsync(cancellationToken))!.AsObject();
    }

    #region Async CRUD on existing documents

    [Fact]
    public async Task AsyncCrud_OnExistingSeededDocument_WorksEndToEnd()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string id = $"existing-{Guid.NewGuid():N}";
        JsonObject seeded = await CreateRawDocumentAsync("Movies", id, new JsonObject
        {
            ["id"] = id,
            ["BestPictureWinner"] = true,
            ["Deleted"] = false,
            ["Duration"] = 142,
            ["Rating"] = (int)MovieRating.R,
            ["ReleaseDate"] = "1994-10-14",
            ["Title"] = "Existing Movie",
            ["UpdatedAt"] = "2025-01-15T12:00:00+00:00",
            ["Year"] = 1994
        }, ct);
        string initialEtag = seeded["_etag"]!.GetValue<string>();

        await using CosmosDbContext readContext = CreateMoviesContext();
        EntityTableRepository<CosmosEntityMovie> readRepo = new(readContext);

        // Read existing document asynchronously
        CosmosEntityMovie loaded = await readRepo.ReadAsync(id, ct);
        loaded.Id.Should().Be(id);
        loaded.Title.Should().Be("Existing Movie");
        loaded.ReleaseDate.Should().Be(new DateOnly(1994, 10, 14));
        loaded.EntityTag.Should().Be(initialEtag);
        loaded.Version.Should().BeEquivalentTo(Encoding.UTF8.GetBytes(initialEtag));

        // Query existing document asynchronously
        IQueryable<CosmosEntityMovie> queryable = await readRepo.AsQueryableAsync(ct);
        IList<CosmosEntityMovie> queried = await readRepo.ToListAsync(queryable.Where(m => m.Id == id), ct);
        queried.Should().ContainSingle(m => m.Title == "Existing Movie");

        // Replace existing document asynchronously with matching version
        await using CosmosDbContext updateContext = CreateMoviesContext();
        EntityTableRepository<CosmosEntityMovie> updateRepo = new(updateContext);
        CosmosEntityMovie replacement = new()
        {
            Id = id,
            BestPictureWinner = true,
            Deleted = false,
            Duration = 145,
            Rating = MovieRating.R,
            ReleaseDate = new DateOnly(1994, 10, 14),
            Title = "Updated Existing Movie",
            Year = 1994
        };
        await updateRepo.ReplaceAsync(replacement, loaded.Version, ct);

        await using CosmosDbContext verifyContext = CreateMoviesContext();
        EntityTableRepository<CosmosEntityMovie> verifyRepo = new(verifyContext);
        CosmosEntityMovie afterUpdate = await verifyRepo.ReadAsync(id, ct);
        afterUpdate.Title.Should().Be("Updated Existing Movie");
        afterUpdate.Duration.Should().Be(145);
        afterUpdate.EntityTag.Should().NotBeNullOrEmpty().And.NotBe(initialEtag);
        afterUpdate.UpdatedAt.Should().BeAfter(new DateTimeOffset(2025, 1, 15, 12, 0, 0, TimeSpan.Zero));

        // Soft-delete existing document asynchronously
        await using CosmosDbContext softDeleteContext = CreateMoviesContext();
        EntityTableRepository<CosmosEntityMovie> softDeleteRepo = new(softDeleteContext);
        afterUpdate.Deleted = true;
        await softDeleteRepo.ReplaceAsync(afterUpdate, afterUpdate.Version, ct);

        await using CosmosDbContext deleteContext = CreateMoviesContext();
        EntityTableRepository<CosmosEntityMovie> deleteRepo = new(deleteContext);
        CosmosEntityMovie softDeleted = await deleteRepo.ReadAsync(id, ct);
        softDeleted.Deleted.Should().BeTrue();

        // Hard-delete existing document asynchronously
        await deleteRepo.DeleteAsync(id, softDeleted.Version, ct);
        Func<Task> readMissing = async () => _ = await deleteRepo.ReadAsync(id, ct);
        (await readMissing.Should().ThrowAsync<HttpException>()).WithStatusCode(404);
    }

    #endregion

    #region ETag conflicts

    [Fact]
    public async Task ETagConflict_OutOfBandCosmosUpdate_ThrowsDbUpdateConcurrencyException()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string id = $"etag-{Guid.NewGuid():N}";
        await CreateRawDocumentAsync("Movies", id, new JsonObject
        {
            ["id"] = id,
            ["BestPictureWinner"] = false,
            ["Deleted"] = false,
            ["Duration"] = 120,
            ["Rating"] = (int)MovieRating.PG13,
            ["ReleaseDate"] = "2020-05-01",
            ["Title"] = "Original Title",
            ["UpdatedAt"] = DateTimeOffset.UtcNow.ToString("O"),
            ["Year"] = 2020
        }, ct);

        await using CosmosDbContext contextA = CreateMoviesContext();
        CosmosEntityMovie tracked = await contextA.Movies.FindAsync([id], ct);
        tracked.Should().NotBeNull();
        string originalEtag = tracked!.EntityTag;

        // Simulate an out-of-band concurrent modification directly in Cosmos that rotates _etag
        JsonObject rawDoc = await ReadRawDocumentAsync("Movies", id, id, ct);
        rawDoc["Title"] = "Modified Out Of Band";
        JsonObject updatedRaw = await ReplaceRawDocumentAsync("Movies", id, id, rawDoc, ct);
        updatedRaw["_etag"]!.GetValue<string>().Should().NotBe(originalEtag);

        // Saving the stale tracked entity should send If-Match with the original _etag and fail with DbUpdateConcurrencyException
        tracked.Title = "Stale Context Update";
        Func<Task> act = async () => await contextA.SaveChangesAsync(ct);
        await act.Should().ThrowAsync<DbUpdateConcurrencyException>();

        // Verify WrapExceptionAsync converts the real Cosmos DbUpdateConcurrencyException into 409 Conflict with current server payload
        await using CosmosDbContext contextB = CreateMoviesContext();
        EntityTableRepository<CosmosEntityMovie> repoB = new(contextB);
        CosmosEntityMovie trackedB = await contextB.Movies.FindAsync([id], ct);

        JsonObject rawDoc2 = await ReadRawDocumentAsync("Movies", id, id, ct);
        rawDoc2["Title"] = "Modified Second Time";
        _ = await ReplaceRawDocumentAsync("Movies", id, id, rawDoc2, ct);

        trackedB!.Title = "Another Stale Update";
        Func<Task> wrappedAct = async () => await repoB.WrapExceptionAsync(id, () => contextB.SaveChangesAsync(ct), ct);
        HttpException ex = (await wrappedAct.Should().ThrowAsync<HttpException>()).Subject.First();
        ex.StatusCode.Should().Be(409);
        ex.Payload.Should().BeOfType<CosmosEntityMovie>().Which.Title.Should().Be("Modified Second Time");
    }

    [Fact]
    public async Task ETagConflict_StaleVersionInReplaceAndDelete_Returns412WithCurrentEntity()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string id = $"etag412-{Guid.NewGuid():N}";
        await using CosmosDbContext context = CreateMoviesContext();
        EntityTableRepository<CosmosEntityMovie> repo = new(context);

        CosmosEntityMovie created = new()
        {
            Id = id,
            BestPictureWinner = false,
            Deleted = false,
            Duration = 100,
            Rating = MovieRating.PG,
            ReleaseDate = new DateOnly(2022, 6, 15),
            Title = "Version One",
            Year = 2022
        };
        await repo.CreateAsync(created, ct);
        byte[] v1 = created.Version.ToArray();

        // Update to v2
        await using CosmosDbContext updateCtx = CreateMoviesContext();
        EntityTableRepository<CosmosEntityMovie> updateRepo = new(updateCtx);
        CosmosEntityMovie v2Update = new()
        {
            Id = id,
            BestPictureWinner = false,
            Deleted = false,
            Duration = 105,
            Rating = MovieRating.PG,
            ReleaseDate = new DateOnly(2022, 6, 15),
            Title = "Version Two",
            Year = 2022
        };
        await updateRepo.ReplaceAsync(v2Update, v1, ct);

        // Attempt ReplaceAsync with stale v1
        await using CosmosDbContext staleCtx = CreateMoviesContext();
        EntityTableRepository<CosmosEntityMovie> staleRepo = new(staleCtx);
        v2Update.Title = "Stale Write";
        Func<Task> staleReplace = async () => await staleRepo.ReplaceAsync(v2Update, v1, ct);
        HttpException replaceEx = (await staleReplace.Should().ThrowAsync<HttpException>()).Subject.First();
        replaceEx.StatusCode.Should().Be(412);
        replaceEx.Payload.Should().BeOfType<CosmosEntityMovie>().Which.Title.Should().Be("Version Two");

        // Attempt DeleteAsync with stale v1
        Func<Task> staleDelete = async () => await staleRepo.DeleteAsync(id, v1, ct);
        HttpException deleteEx = (await staleDelete.Should().ThrowAsync<HttpException>()).Subject.First();
        deleteEx.StatusCode.Should().Be(412);
        deleteEx.Payload.Should().BeOfType<CosmosEntityMovie>().Which.Title.Should().Be("Version Two");
    }

    #endregion

    #region Unmapped JSON handling in EF Core 11

    [Fact]
    public async Task UnmappedJson_ReadPreservesDocument_ReplaceDropsUnmappedFieldsInEFCore11()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string id = $"unmapped-{Guid.NewGuid():N}";
        await CreateRawDocumentAsync("Movies", id, new JsonObject
        {
            ["id"] = id,
            ["BestPictureWinner"] = false,
            ["Deleted"] = false,
            ["Duration"] = 110,
            ["Rating"] = (int)MovieRating.PG13,
            ["ReleaseDate"] = "2023-07-21",
            ["Title"] = "Unmapped Test",
            ["UpdatedAt"] = "2025-02-01T00:00:00+00:00",
            ["Year"] = 2023,
            ["externalTag"] = "owned-by-other-service",
            ["legacyMetadata"] = new JsonObject { ["source"] = "v10", ["priority"] = 7 }
        }, ct);

        // Reading through EF Core 11 ignores unmapped properties without throwing and does not mutate the document
        await using (CosmosDbContext readCtx = CreateMoviesContext())
        {
            EntityTableRepository<CosmosEntityMovie> readRepo = new(readCtx);
            CosmosEntityMovie readMovie = await readRepo.ReadAsync(id, ct);
            readMovie.Title.Should().Be("Unmapped Test");
        }

        JsonObject afterRead = await ReadRawDocumentAsync("Movies", id, id, ct);
        afterRead["externalTag"]?.GetValue<string>().Should().Be("owned-by-other-service");
        afterRead["legacyMetadata"]?["source"]?.GetValue<string>().Should().Be("v10");

        // Replacing through EF Core 11 (PUT update) drops unmapped JSON fields because __jObject round-tripping was removed in EF Core 11
        await using (CosmosDbContext replaceCtx = CreateMoviesContext())
        {
            EntityTableRepository<CosmosEntityMovie> replaceRepo = new(replaceCtx);
            CosmosEntityMovie current = await replaceRepo.ReadAsync(id, ct);
            current.Title = "Updated Via EF Core 11";
            await replaceRepo.ReplaceAsync(current, current.Version, ct);
        }

        JsonObject afterReplace = await ReadRawDocumentAsync("Movies", id, id, ct);
        afterReplace["Title"]?.GetValue<string>().Should().Be("Updated Via EF Core 11");
        afterReplace.ContainsKey("externalTag").Should().BeFalse("EF Core 11 no longer round-trips unmapped JSON properties");
        afterReplace.ContainsKey("legacyMetadata").Should().BeFalse("EF Core 11 no longer round-trips unmapped JSON properties");
    }

    [Fact]
    public async Task UnmappedJson_SoftDeleteViaReplace_AlsoDropsUnmappedFieldsInEFCore11()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string id = $"softdel-unmapped-{Guid.NewGuid():N}";
        await CreateRawDocumentAsync("Movies", id, new JsonObject
        {
            ["id"] = id,
            ["BestPictureWinner"] = false,
            ["Deleted"] = false,
            ["Duration"] = 95,
            ["Rating"] = (int)MovieRating.G,
            ["ReleaseDate"] = "2021-03-10",
            ["Title"] = "Soft Delete Unmapped",
            ["UpdatedAt"] = "2025-02-01T00:00:00+00:00",
            ["Year"] = 2021,
            ["auditOwner"] = "external-app"
        }, ct);

        await using (CosmosDbContext ctx = CreateMoviesContext())
        {
            EntityTableRepository<CosmosEntityMovie> repo = new(ctx);
            CosmosEntityMovie entity = await repo.ReadAsync(id, ct);
            entity.Deleted = true;
            await repo.ReplaceAsync(entity, entity.Version, ct);
        }

        JsonObject afterSoftDelete = await ReadRawDocumentAsync("Movies", id, id, ct);
        afterSoftDelete["Deleted"]?.GetValue<bool>().Should().BeTrue();
        afterSoftDelete.ContainsKey("auditOwner").Should().BeFalse("soft-delete calls ReplaceAsync -> SaveChangesAsync, which drops unmapped JSON in EF Core 11");
    }

    [Fact]
    public async Task UnmappedJson_DirectCosmosClientUpdate_PreservesUnmappedFields()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string id = $"direct-preserve-{Guid.NewGuid():N}";
        await CreateRawDocumentAsync("Movies", id, new JsonObject
        {
            ["id"] = id,
            ["BestPictureWinner"] = false,
            ["Deleted"] = false,
            ["Duration"] = 100,
            ["Rating"] = (int)MovieRating.PG,
            ["ReleaseDate"] = "2024-01-01",
            ["Title"] = "Before Direct Update",
            ["UpdatedAt"] = "2025-02-01T00:00:00+00:00",
            ["Year"] = 2024,
            ["externalTag"] = "must-survive"
        }, ct);

        // Documented mitigation: mutate raw JSON via context.Database.GetCosmosClient() when unmapped fields must survive
        await using CosmosDbContext ctx = CreateMoviesContext();
        CosmosClient client = ctx.Database.GetCosmosClient();
        Container container = client.GetContainer(fixture.DatabaseName, "Movies");

        using (ResponseMessage readResp = await container.ReadItemStreamAsync(id, new PartitionKey(id), cancellationToken: ct))
        {
            readResp.EnsureSuccessStatusCode();
            using StreamReader reader = new(readResp.Content);
            JsonObject doc = JsonNode.Parse(await reader.ReadToEndAsync(ct))!.AsObject();
            doc["Title"] = "Updated Directly";
            using MemoryStream ms = new(Encoding.UTF8.GetBytes(doc.ToJsonString()));
            using ResponseMessage replaceResp = await container.ReplaceItemStreamAsync(ms, id, new PartitionKey(id), cancellationToken: ct);
            replaceResp.EnsureSuccessStatusCode();
        }

        JsonObject afterDirect = await ReadRawDocumentAsync("Movies", id, id, ct);
        afterDirect["Title"]?.GetValue<string>().Should().Be("Updated Directly");
        afterDirect["externalTag"]?.GetValue<string>().Should().Be("must-survive");
    }

    #endregion

    #region Partition/container mappings and ID/discriminator behavior

    [Fact]
    public async Task PartitionAndContainerMappings_SingleKeyHasNoDiscriminator_WritesExpectedRawJson()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string id = $"single-key-{Guid.NewGuid():N}";
        await using CosmosDbContext ctx = CreateMoviesContext();
        EntityTableRepository<CosmosEntityMovie> repo = new(ctx);

        CosmosEntityMovie movie = new()
        {
            Id = id,
            BestPictureWinner = true,
            Duration = 130,
            Rating = MovieRating.PG13,
            ReleaseDate = new DateOnly(2024, 11, 20),
            Title = "Mapping Check",
            Year = 2024
        };
        await repo.CreateAsync(movie, ct);

        JsonObject raw = await ReadRawDocumentAsync("Movies", id, id, ct);
        raw["id"]?.GetValue<string>().Should().Be(id);
        raw.ContainsKey("$type").Should().BeFalse("HasNoDiscriminator() omits $type");
        raw.ContainsKey("Discriminator").Should().BeFalse();
        raw["_etag"]?.GetValue<string>().Should().Be(movie.EntityTag);
    }

    [Fact]
    public async Task PartitionAndContainerMappings_SharedContainerWithTenantPartitionKeyAndDiscriminator_Works()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tenantA = $"tenant-a-{Guid.NewGuid():N}";
        string tenantB = $"tenant-b-{Guid.NewGuid():N}";
        await using CosmosCompatDbContext ctx = CreateCompatContext();

        SharedTenantItem itemA = new() { Id = "item-1", TenantId = tenantA, Name = "Alpha" };
        SharedTenantItem itemB = new() { Id = "item-1", TenantId = tenantB, Name = "Beta" };

        ctx.SharedItems.AddRange(itemA, itemB);
        await ctx.SaveChangesAsync(ct);

        // Inspect raw JSON directly from Cosmos: EF Core 11 maps CosmosEntityTableData.Id directly to JSON "id",
        // writes "$type" in stored JSON (not "Discriminator"), and isolates identical IDs across partition keys.
        JsonObject rawA = await ReadRawDocumentAsync("SharedItems", "item-1", tenantA, ct);
        rawA["$type"]?.GetValue<string>().Should().Be(nameof(SharedTenantItem));
        rawA["TenantId"]?.GetValue<string>().Should().Be(tenantA);
        rawA["Name"]?.GetValue<string>().Should().Be("Alpha");
        rawA.ContainsKey("Discriminator").Should().BeFalse("stored JSON continues to use $type, not Discriminator");

        JsonObject rawB = await ReadRawDocumentAsync("SharedItems", "item-1", tenantB, ct);
        rawB["Name"]?.GetValue<string>().Should().Be("Beta");

        await using CosmosCompatDbContext readCtx = CreateCompatContext();

        // Partition-scoped query returns only tenant-a items
        List<SharedTenantItem> tenantAItems = await readCtx.SharedItems
            .WithPartitionKey(tenantA)
            .AsNoTracking()
            .ToListAsync(ct);
        tenantAItems.Should().ContainSingle(x => x.Id == "item-1" && x.Name == "Alpha");

        // EF Core 11 model discriminator property name is "Discriminator"
        List<SharedTenantItem> byDiscriminator = await readCtx.SharedItems
            .WithPartitionKey(tenantB)
            .Where(x => EF.Property<string>(x, "Discriminator") == nameof(SharedTenantItem))
            .AsNoTracking()
            .ToListAsync(ct);
        byDiscriminator.Should().ContainSingle(x => x.Name == "Beta");
    }

    [Fact]
    public async Task IdBehavior_CompositeSynthesizedId_EscapesSeparatorInEFCore11()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string category = $"books-{Guid.NewGuid():N}";
        await using CosmosCompatDbContext ctx = CreateCompatContext();

        SynthesizedIdItem item = new()
        {
            Category = category,
            Group = "sci-fi",
            Code = "a|b^c",
            Label = "Escaped Key Item"
        };
        ctx.SynthesizedItems.Add(item);
        await ctx.SaveChangesAsync(ct);

        // EF Core 11 synthesizes composite keys as "<Group>|<Code>", escaping the '|' separator as '^|'
        // (and no longer escapes '/', '\', '?', '#').
        Container container = fixture.RawDatabase.GetContainer("SynthesizedItems");
        List<JsonObject> rawDocs = [];
        QueryDefinition query = new QueryDefinition("SELECT * FROM c WHERE c.Category = @category")
            .WithParameter("@category", category);
        using (FeedIterator iterator = container.GetItemQueryStreamIterator(query, requestOptions: new QueryRequestOptions { PartitionKey = new PartitionKey(category) }))
        {
            while (iterator.HasMoreResults)
            {
                using ResponseMessage page = await iterator.ReadNextAsync(ct);
                page.EnsureSuccessStatusCode();
                using StreamReader reader = new(page.Content);
                JsonObject payload = JsonNode.Parse(await reader.ReadToEndAsync(ct))!.AsObject();
                foreach (JsonNode doc in payload["Documents"]!.AsArray())
                {
                    rawDocs.Add(doc!.AsObject());
                }
            }
        }

        JsonObject raw = rawDocs.Should().ContainSingle().Subject;
        raw["id"]?.GetValue<string>().Should().Be("sci-fi|a^|b^c");
        raw["$type"]?.GetValue<string>().Should().Be(nameof(SynthesizedIdItem));
        raw["Group"]?.GetValue<string>().Should().Be("sci-fi");
        raw["Code"]?.GetValue<string>().Should().Be("a|b^c");

        await using CosmosCompatDbContext readCtx = CreateCompatContext();
        SynthesizedIdItem roundTripped = await readCtx.SynthesizedItems
            .WithPartitionKey(category)
            .AsNoTracking()
            .SingleAsync(x => x.Group == "sci-fi" && x.Code == "a|b^c", ct);
        roundTripped.Label.Should().Be("Escaped Key Item");
    }

    #endregion

    #region Optional projections and undefined JSON properties

    [Fact]
    public async Task OptionalProjections_DocumentOmittingOptionalFields_BehavesConsistentlyInEFCore11()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string id = $"optional-{Guid.NewGuid():N}";
        // Seed an older document that omits both nullable Subtitle and non-nullable Priority
        await CreateRawDocumentAsync("OptionalItems", id, new JsonObject
        {
            ["id"] = id,
            ["Deleted"] = false,
            ["UpdatedAt"] = DateTimeOffset.UtcNow.ToString("O"),
            ["Title"] = "Legacy Document Without Optional Fields"
        }, ct);

        await using CosmosCompatDbContext ctx = CreateCompatContext();

        // Full entity load succeeds; omitted nullable property materializes as null and omitted int as default(int)
        OptionalFieldItem fullEntity = await ctx.OptionalItems.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        fullEntity.Title.Should().Be("Legacy Document Without Optional Fields");
        fullEntity.Subtitle.Should().BeNull();
        fullEntity.Priority.Should().Be(0);

        // Projecting an undefined property throws in EF Core 11 (both non-nullable and nullable scalar projections)
        Func<Task> projectUndefinedNonNullable = async () =>
            _ = await ctx.OptionalItems.Where(x => x.Id == id).Select(x => x.Priority).SingleAsync(ct);
        await projectUndefinedNonNullable.Should().ThrowAsync<InvalidOperationException>();

        Func<Task> projectUndefinedNullable = async () =>
            _ = await ctx.OptionalItems.Where(x => x.Id == id).Select(x => x.Subtitle).SingleAsync(ct);
        await projectUndefinedNullable.Should().ThrowAsync<InvalidOperationException>();

        // EF.Functions.CoalesceUndefined / EF.Functions.IsDefined safely handle undefined properties in projections
        int coalescedPriority = await ctx.OptionalItems
            .Where(x => x.Id == id)
            .Select(x => EF.Functions.CoalesceUndefined(x.Priority, -1))
            .SingleAsync(ct);
        coalescedPriority.Should().Be(-1);

        bool hasSubtitle = await ctx.OptionalItems
            .Where(x => x.Id == id)
            .Select(x => EF.Functions.IsDefined(x.Subtitle))
            .SingleAsync(ct);
        hasSubtitle.Should().BeFalse();

        string coalescedSubtitle = await ctx.OptionalItems
            .Where(x => x.Id == id)
            .Select(x => EF.Functions.CoalesceUndefined(x.Subtitle, "fallback"))
            .SingleAsync(ct);
        coalescedSubtitle.Should().Be("fallback");
    }

    #endregion
}

[ExcludeFromCodeCoverage]
public sealed class SharedTenantItem : CosmosEntityTableData
{
    public string TenantId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

[ExcludeFromCodeCoverage]
public sealed class OptionalFieldItem : CosmosEntityTableData
{
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; }
    public int Priority { get; set; }
}

[ExcludeFromCodeCoverage]
public sealed class SynthesizedIdItem
{
    public string Category { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
}

[ExcludeFromCodeCoverage]
public sealed class CosmosCompatDbContext(DbContextOptions<CosmosCompatDbContext> options) : DbContext(options)
{
    public DbSet<SharedTenantItem> SharedItems => Set<SharedTenantItem>();
    public DbSet<OptionalFieldItem> OptionalItems => Set<OptionalFieldItem>();
    public DbSet<SynthesizedIdItem> SynthesizedItems => Set<SynthesizedIdItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SharedTenantItem>(builder =>
        {
            builder.ToContainer("SharedItems");
            builder.HasKey(x => new { x.TenantId, x.Id });
            builder.HasPartitionKey(x => x.TenantId);
            builder.Property(x => x.EntityTag).IsETagConcurrency();
        });

        modelBuilder.Entity<OptionalFieldItem>(builder =>
        {
            builder.ToContainer("OptionalItems");
            builder.HasNoDiscriminator();
            builder.HasPartitionKey(x => x.Id);
            builder.Property(x => x.EntityTag).IsETagConcurrency();
        });

        modelBuilder.Entity<SynthesizedIdItem>(builder =>
        {
            builder.ToContainer("SynthesizedItems");
            builder.HasKey(x => new { x.Group, x.Code });
            builder.HasPartitionKey(x => x.Category);
        });

        base.OnModelCreating(modelBuilder);
    }
}
