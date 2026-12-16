# Cosmos (EF Core)

Support for Cosmos DB is available in two flavors:

* via Entity Framework Core (this document) - see [EF Core Azure Cosmos DB Provider](https://learn.microsoft.com/ef/core/providers/cosmos/)
* via [the Cosmos DB SDK](./cosmos-sdk.md) - see [the official documentation](https://learn.microsoft.com/azure/cosmos-db/nosql/quickstart-dotnet)

There are differences between the two providers that impact how you configure the container and the operations that are available.

Cosmos DB is configured via Entity Framework Core.  Use the [CommunityToolkit.Datasync.Server.EntityFrameworkCore](https://www.nuget.org/packages/CommunityToolkit.Datasync.Server.EntityFrameworkCore) package to add support for this repository.

Azure Cosmos DB is a fully managed NoSQL database for high-performance applications of any size or scale.  See [Azure Cosmos DB Provider](https://learn.microsoft.com/ef/core/providers/cosmos/) for information on using Azure Cosmos DB with Entity Framework Core.  When using Azure Cosmos DB with the Datasync Community Toolkit:

## Set up

1.  Set up the Cosmos Container with a composite index that specifies the `UpdatedAt` and `Id` fields.  Composite indices can be added to a container through the Azure portal, ARM, Bicep, Terraform, or within code. Here's an example [bicep](https://learn.microsoft.com/azure/azure-resource-manager/bicep/overview) resource definition:

        resource cosmosContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2023-04-15' = {
            name: 'TodoItems'
            parent: cosmosDatabase
            properties: {
                resource: {
                    id: 'TodoItems'
                    partitionKey: {
                        paths: [ '/Id' ]
                        kind: 'Hash'
                    }
                    indexingPolicy: {
                        indexingMode: 'consistent'
                        automatic: true
                        includedPaths: [ { path: '/*' } ]
                        excludedPaths: [ { path: '/"_etag"/?' } ]
                        compositeIndexes: [
                            [
                                { path: '/UpdatedAt', order: 'ascending' }
                                { path: '/Id', order: 'ascending' }
                            ]
                        ]
                    }
                }
            }
        }

    You must include a composite index for each combination of filters that you require.  A "client-side evaluation" exception will be generated (which is turned into a `400 Bad Request` by the server) if you do not have the appropriate composite indices for the request.
    
    You can also review the [bicep module](https://github.com/CommunityToolkit/Datasync/blob/main/samples/datasync-server-cosmosdb-singlecontainer/infra/resources.bicep) used by our Cosmos DB sample.

    If you pull a subset of items in the table, ensure you specify all properties involved in the query.

2.  Derive models from the `CosmosEntityTableData` class:

        public class TodoItem : CosmosEntityTableData
        {
            public string Title { get; set; }
            public bool Completed { get; set; }
        }

3. Add an `OnModelCreating(ModelBuilder)` method to the `DbContext`.  The Cosmos DB driver for Entity Framework places all entities into the same container by default.  At a minimum, you must pick a suitable partition key and ensure the `EntityTag` property is marked as the concurrency tag.  For example, the following snippet stores the `TodoItem` entities in their own container with the appropriate settings for Azure Mobile Apps:

        protected override void OnModelCreating(ModelBuilder builder)
        {
            builder.Entity<TodoItem>(builder =>
            {
                // Store this model in a specific container.
                builder.ToContainer("TodoItems");
                // Do not include a discriminator for the model in the partition key.
                builder.HasNoDiscriminator();
                // Set the partition key to the Id of the record.
                builder.HasPartitionKey(model => model.Id);
                // Set the concurrency tag to the EntityTag property.
                builder.Property(model => model.EntityTag).IsETagConcurrency();
            });
            base.OnModelCreating(builder);
        }

## Avoid Client-side evaluations

When constructing a query within a client, avoid the following:

* Math operations such as division, multiplication, floor, ceiling, and round.
* Accessing date/time components such as year, day, or month.
* The use of DateOnly and TimeOnly types.

These are not supported by the LINQ provider for Cosmos EF Core.  Using them will result in a client-side evaluation.  Client-side evaluations have the following effects:

* In v8.x and earlier, client-side evaluations read the entire dataset into memory to construct the appropriate filter.  This causes performance problems.
* In v9.x and later, client-side evaluations are not supported and will result in a `400 Bad Request` or `500 Internal Server Error`.

## .NET 11.0

!!! danger "Data loss warning: unmapped JSON fields are no longer preserved"
    Starting in EF Core 11, `Microsoft.EntityFrameworkCore.Cosmos` **no longer round-trips unmapped JSON properties**. Reading a document, modifying an entity, and calling `SaveChangesAsync()` — which Datasync's `EntityTableRepository<TEntity>.ReplaceAsync` performs on every `PUT` update and every soft-delete `DELETE` (`EnableSoftDelete = true`) — **permanently drops any JSON fields not mapped in your EF Core model**, including fields owned by another application or service. Rolling back application binaries will **not** restore lost fields.

    Before deploying writes to production:

    * **Map every property that must survive updates** in your EF Core model, or
    * **Use `CosmosClient` directly** (via `context.Database.GetCosmosClient()` or a custom repository) where raw JSON shape must be preserved.
    * **Test updates on a staging copy containing real production documents** and diff the raw JSON before and after writes.

!!! note "Live Cosmos DB tests are not run in CI"
    Datasync CI builds against `Microsoft.EntityFrameworkCore.Cosmos` `11.0.1` and runs unit tests, but live Azure Cosmos DB integration tests are skipped in CI (they require an external `COSMOS_CONNECTION_STRING`). You must verify your Cosmos models, queries, and writes against a staging Cosmos account before production cutover.

### `__jObject` removed and serialization switched to `System.Text.Json`

EF Core 11 removes the internal `__jObject` shadow property (`Newtonsoft.Json.Linq.JObject`) and uses `System.Text.Json` for Cosmos document serialization and deserialization:

* Accessing `context.Entry(entity).Property<JObject>("__jObject")` now throws `InvalidOperationException`. Use `context.Database.GetCosmosClient()` when you need direct access to raw JSON documents.
* EF Core 11 ignores `Newtonsoft.Json` attributes (`[JsonProperty]`, `[JsonConverter]`, `[JsonIgnore]` from `Newtonsoft.Json`) on Cosmos entities. (`Microsoft.EntityFrameworkCore.Cosmos` `11.0.1` still references `Newtonsoft.Json`, so the assembly remains in the dependency graph even though EF itself uses `System.Text.Json`.)
* Datasync's `EntityTableRepository<TEntity>` and `CosmosEntityTableData` do not access `__jObject` and already use `System.Text.Json.Serialization.JsonIgnoreAttribute` on `EntityTag`. Audit your own models, value converters, interceptors, and hooks for `Newtonsoft.Json` dependencies.

### EF Core Cosmos vs. Cosmos SDK repository

All changes in this section apply to the **EF Core Cosmos provider** (`CommunityToolkit.Datasync.Server.EntityFrameworkCore` + `Microsoft.EntityFrameworkCore.Cosmos`). The direct SDK-backed repository, `CommunityToolkit.Datasync.Server.CosmosDb` ([Cosmos (SDK)](./cosmos-sdk.md)), uses `Microsoft.Azure.Cosmos` directly without EF Core and is **not** affected by EF Core 11 provider breaking changes.

### Async-only database I/O

EF Core 11 fully removes synchronous I/O opt-in from the Cosmos DB provider. Calling synchronous methods (`SaveChanges()`, `ToList()`, `FirstOrDefault()`, `Count()`, `Find()`, `EnsureCreated()`) always throws.

* Datasync's `EntityTableRepository<TEntity>` already uses async EF Core APIs.
* Convert any synchronous calls in your application startup (`EnsureCreatedAsync()`), access control providers, background jobs, and tests to async equivalents.

### Projections evaluating to `undefined`

When a projection accesses a path over optional or absent JSON fields that evaluates to `undefined` in Cosmos DB, EF Core 11 now throws `InvalidOperationException` consistently for both single-property and multi-property projections (previously, single-property projections silently filtered out rows).

* Filter out documents with missing properties using `EF.Functions.IsDefined(...)`, or supply a fallback using `EF.Functions.CoalesceUndefined(...)`:

    ```csharp
    var results = await context.Entities
        .Where(x => EF.Functions.IsDefined(x.OptionalNested!.Value))
        .Select(x => new { x.Id, Value = EF.Functions.CoalesceUndefined(x.OptionalNested!.Value, string.Empty) })
        .ToListAsync();
    ```

* Test OData `$select`, `$filter`, and `$orderby` queries against older documents that omit optional properties.

### Document `id` escaping and legacy composite/discriminator IDs

In EF Core 11, illegal Cosmos resource `id` characters (`/`, `\`, `?`, `#`) are no longer escaped (`^2F`, `^5C`, `^3F`, `^23`) when constructing composite or discriminator-prefixed IDs (only the `|` separator is escaped).

* **Standard Datasync single-key setup:** If you use `HasNoDiscriminator()` and a single `string Id` key without those characters, your `id` values are unaffected.
* **Existing composite or discriminator-prefixed IDs containing `/`, `\`, `?`, or `#`:** EF Core 11 generates unescaped `id` values and will fail to find existing documents stored with the old `^xx` escape sequences. If you cannot migrate those IDs immediately, you can re-enable the legacy escaping with:

    ```csharp
    AppContext.SetSwitch("Microsoft.EntityFrameworkCore.EscapeIllegalCosmosIdCharacters", true);
    ```

  Note that opting back in retains the legacy non-injective collision bug (where literal `^2F` collides with `/`). Avoid illegal characters in new keys.

### `Discriminator` model name vs. `$type` in JSON

EF Core 11 renames the default discriminator property in the **EF model** back to `Discriminator` (for valid C# identifiers in compiled models and Native AOT), while keeping **`$type`** as the JSON property name stored in Cosmos DB documents.

* Stored Cosmos documents are **not** affected; existing data continues to work without migration.
* Keep `HasNoDiscriminator()` for single-entity containers.
* If your custom queries or metadata code reference `EF.Property<string>(e, "$type")`, update the model property name to `"Discriminator"`. To change the stored JSON property name across the model, use `modelBuilder.HasEmbeddedDiscriminatorName(...)`.

### Collections and serialization

In EF Core 11, empty owned collections materialize as an empty collection instead of `null`. Remove any code that assumes `null` signals an empty owned collection. Datasync does not transmit related or nested entities across its OData wire contract, so test any server-side primitive or owned collections carefully for `System.Text.Json` round-trip fidelity.

### Staging verification checklist

Verify all of the following against a staging Cosmos account populated with copies of real documents before production cutover:

1. **Field preservation:** Capture a raw Cosmos document before and after Datasync `PUT` updates (and soft-delete `DELETE` requests when `EnableSoftDelete = true`); confirm no unmapped fields were dropped.
2. **Keys, partition keys, and IDs:** Verify lookups, updates, and deletes for existing single-key, composite-key, or discriminator-prefixed documents.
3. **Indexing and queries:** Run representative OData `$filter`, `$orderby`, `$select`, `$skip`/`$top`, and delta-sync queries against older and newer documents; confirm composite indexes match and no `undefined`-projection or client-side evaluation errors occur.
4. **ETags and concurrency:** Verify `_etag` (`EntityTag` / `IsETagConcurrency()`) updates on write and rejects stale `If-Match` headers with `412 Precondition Failed` (or `409 Conflict`).

## Support and further information

Azure Cosmos DB is supported in the `Microsoft.AspNetCore.Datasync.EFCore` NuGet package since v5.0.11. For more information, review the following links:

* [Upgrade from Datasync 10.x to 11.0.0](../../../upgrade-11.md)
* [Cosmos (SDK) repository](./cosmos-sdk.md)
* [EF Core 11 breaking changes](https://learn.microsoft.com/ef/core/what-is-new/ef-core-11.0/breaking-changes)
* [.NET 11 compatibility changes](https://learn.microsoft.com/dotnet/core/compatibility/11)
* [EF Core Azure Cosmos DB Provider](https://learn.microsoft.com/ef/core/providers/cosmos) documentation.
* [Cosmos DB index policy](https://learn.microsoft.com/azure/cosmos-db/index-policy) documentation.
* [Test Azure Cosmos DB Context](https://github.com/CommunityToolkit/Datasync/blob/main/tests/CommunityToolkit.Datasync.TestCommon/Databases/CosmosDb/CosmosDbContext.cs)
