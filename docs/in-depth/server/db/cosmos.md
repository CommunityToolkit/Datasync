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
                        paths: [ '/id' ]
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
                                { path: '/id', order: 'ascending' }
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

## Using the Cosmos Emulator

For local development and integration testing without an Azure subscription, use the Linux-based [Azure Cosmos DB vNext emulator](https://learn.microsoft.com/azure/cosmos-db/emulator-linux). Unlike the legacy Linux emulator (which is `x64`-only), the vNext emulator runs natively in Docker on Linux, macOS, and Windows across both `x64` and `ARM64` architectures.

1. Start the vNext emulator bound to loopback (`127.0.0.1`) with HTTPS enabled (required by the .NET Cosmos SDK for standard local connections):

    ```bash
    docker run --rm --detach --name cosmos-emulator \
      -p 127.0.0.1:8081:8081 \
      -p 127.0.0.1:8080:8080 \
      -p 127.0.0.1:1234:1234 \
      mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-latest \
      --protocol https
    ```

    Wait until the readiness probe at `http://127.0.0.1:8080/ready` succeeds before starting your server. Data Explorer is available at `https://localhost:1234`. For CI pipelines, pin a specific GA release tag (for example, `vnext-EN20261123`) rather than the floating `vnext-latest` tag.

2. Configure the emulator connection string and an explicit `Cosmos:UseEmulator` flag in `appsettings.Development.json` (or `dotnet user-secrets`). Do not rely on `ASPNETCORE_ENVIRONMENT=Development` alone so you can still point local runs at a remote Azure Cosmos DB account with standard TLS validation and Direct mode:

    ```json
    {
      "ConnectionStrings": {
        "DefaultConnection": "AccountEndpoint=https://localhost:8081/;AccountKey=C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw=="
      },
      "Cosmos": {
        "DatabaseName": "TodoDb",
        "UseEmulator": true
      }
    }
    ```

3. Configure `DbContext` in `Program.cs` so emulator-only transport settings (`ConnectionMode.Gateway`, `LimitToEndpoint(true)`, and loopback-only self-signed certificate acceptance) are applied only when `Cosmos:UseEmulator` is `true` in Development, leaving remote Azure Cosmos DB connections untouched:

    ```csharp
    using System.Net.Security;
    using Microsoft.Azure.Cosmos;
    using Microsoft.EntityFrameworkCore;

    string connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");
    string databaseName = builder.Configuration["Cosmos:DatabaseName"] ?? "TodoDb";
    bool useEmulator = builder.Environment.IsDevelopment()
        && builder.Configuration.GetValue<bool>("Cosmos:UseEmulator");

    builder.Services.AddDbContext<AppDbContext>(options =>
    {
        options.UseCosmos(connectionString, databaseName, cosmos =>
        {
            if (useEmulator)
            {
                cosmos.ConnectionMode(ConnectionMode.Gateway);
                cosmos.LimitToEndpoint(true);
                cosmos.HttpClientFactory(() => new HttpClient(new HttpClientHandler
                {
                    // Accept the emulator's self-signed certificate on loopback only.
                    ServerCertificateCustomValidationCallback = (request, _, _, errors) =>
                        errors == SslPolicyErrors.None || request.RequestUri?.IsLoopback == true
                }));
            }
        });
    });
    ```

4. When starting against a fresh emulator container, provision the database and container with the required `/id` partition key and composite index before serving requests (for example, gated on `useEmulator` during startup):

    ```csharp
    if (useEmulator)
    {
        using IServiceScope scope = app.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        CosmosClient cosmosClient = db.Database.GetCosmosClient();
        Database database = await cosmosClient.CreateDatabaseIfNotExistsAsync(databaseName);
        ContainerProperties properties = new("TodoItems", "/id");
        properties.IndexingPolicy.CompositeIndexes.Add(
        [
            new CompositePath { Path = "/UpdatedAt", Order = CompositePathSortOrder.Ascending },
            new CompositePath { Path = "/id", Order = CompositePathSortOrder.Ascending }
        ]);
        _ = await database.CreateContainerIfNotExistsAsync(properties);
    }
    ```

!!! note "Emulator differences vs. Azure Cosmos DB"
    The vNext emulator runs in **Gateway mode** only, does not enforce authentication or RBAC, accepts custom composite/range/spatial indexing policies as no-ops without enforcing them at query time, does not enforce live service `id` character restrictions (`/`, `\`, `?`, `#`) or RU throttling, and supports the API for NoSQL only (not Cosmos DB for MongoDB). Always validate composite indexes, authentication, Direct mode, and writes against a staging Azure Cosmos DB account before production deployment.

## Avoid Client-side evaluations

When constructing a query within a client, avoid the following:

* Math operations such as division, multiplication, floor, ceiling, and round.
* Accessing date/time components such as year, day, or month.
* The use of DateOnly and TimeOnly types.

These are not supported by the LINQ provider for Cosmos EF Core.  Using them results in a client-side evaluation, which is not supported and returns a `400 Bad Request` or `500 Internal Server Error`.

## .NET 11.0

!!! danger "Data loss warning: unmapped JSON fields are no longer preserved"
    In EF Core 11, `Microsoft.EntityFrameworkCore.Cosmos` no longer round-trips unmapped JSON properties. Because Datasync's `EntityTableRepository<TEntity>.ReplaceAsync` loads an entity, applies changes, and calls `SaveChangesAsync()` on every `PUT` update and soft-delete `DELETE` (`EnableSoftDelete = true`), **any JSON fields not mapped in your EF Core model are permanently dropped** — including fields written by other applications. Rolling back application binaries does not restore dropped fields.

    Before enabling writes in production, map every property that must survive updates in your EF model (or use `CosmosClient` directly via `context.Database.GetCosmosClient()` where raw JSON shape must be preserved), and diff raw documents before and after writes on a staging copy.

### Other EF Core 11 Cosmos changes

Review the [EF Core 11 breaking changes](https://learn.microsoft.com/ef/core/what-is-new/ef-core-11.0/breaking-changes) for full details and mitigations. Key items to check in your application:

* **`__jObject` removed and `System.Text.Json` serialization:** `EntityTableRepository<TEntity>` and `CosmosEntityTableData` do not use `__jObject` and already use `System.Text.Json` attributes, but custom code reading `__jObject` or relying on `Newtonsoft.Json` attributes must be updated.
* **Async-only I/O:** `EntityTableRepository<TEntity>` already uses async EF APIs; convert any synchronous calls in your startup code, hooks, or tests to `*Async`.
* **Projections evaluating to `undefined`:** EF Core 11 throws consistently on undefined projections; use `EF.Functions.IsDefined(...)` or `EF.Functions.CoalesceUndefined(...)` and test OData queries against older documents that omit optional properties.
* **Illegal `id` character escaping (`/`, `\`, `?`, `#`):** Standard Datasync single-key models using `HasNoDiscriminator()` without those characters are unaffected. If you have legacy composite or discriminator-prefixed IDs containing them, see EF Core's `Microsoft.EntityFrameworkCore.EscapeIllegalCosmosIdCharacters` compatibility switch (note that it retains the legacy collision bug).
* **`Discriminator` model name vs. `$type` JSON property & empty owned collections:** Stored documents continue to use `$type` unchanged; update any custom `EF.Property<string>(e, "$type")` lookups to `"Discriminator"`, and note that empty owned collections now materialize as empty rather than `null`.

### What the emulator tests showed

EF Core 11 read existing documents without modifying their raw JSON. Replacing a document, including the replacement used for a soft delete, removed fields outside the EF model. Updating the raw document with `CosmosClient` while retaining those fields preserved them. The tests also exercised stale ETags, partition-scoped reads, ordinary and synthesized IDs, and projections over missing properties. Loading the full entity succeeded when an optional field was absent, but directly projecting the missing field failed; `IsDefined` and `CoalesceUndefined` provided explicit handling.

### Staging verification checklist

Datasync runs its EF Core 11 Cosmos DB NoSQL repository, controller, and compatibility suites in CI against the Linux-based [Azure Cosmos DB vNext emulator](https://learn.microsoft.com/azure/cosmos-db/emulator-linux) via Testcontainers (Gateway mode). The vNext emulator does **not** enforce Direct-mode connectivity, authentication/RBAC, composite/range/spatial indexes (custom index policies are accepted as no-ops), live service `id` character restrictions (`/`, `\`, `?`, `#`), or RU throttling, and does not cover Cosmos DB for MongoDB.

Verify the following against a staging Azure Cosmos DB account populated with copies of real documents before production cutover:

1. **Field preservation:** Diff raw Cosmos documents before and after Datasync `PUT` updates (and soft-delete `DELETE` when `EnableSoftDelete = true`) to confirm no unmapped fields were dropped.
2. **Keys, partition keys, and IDs:** Verify lookups, updates, and deletes for existing single-key, composite-key, or discriminator-prefixed documents — especially any keys containing `/`, `\`, `?`, or `#` (which the vNext emulator may accept even though live Azure Cosmos DB rejects them).
3. **Indexing and queries:** Run representative OData `$filter`, `$orderby`, `$select`, `$skip`/`$top`, and delta-sync queries against older and newer documents; confirm composite indexes are actually enforced by Azure Cosmos DB and no `undefined`-projection or client-side evaluation errors occur.
4. **ETags and concurrency:** Verify `_etag` (`EntityTag` / `IsETagConcurrency()`) updates on write and rejects stale `If-Match` headers with `412 Precondition Failed` (or `409 Conflict`).
5. **Transport and auth:** Verify Direct mode (if used), Entra ID / RBAC or key authentication, and RU consumption under realistic load.

## Support and further information

Azure Cosmos DB is supported in the `Microsoft.AspNetCore.Datasync.EFCore` NuGet package since v5.0.11. For more information, review the following links:

* [Upgrade from Datasync 10.x to 11.0.0](../../../upgrade-11.md)
* [Cosmos (SDK) repository](./cosmos-sdk.md)
* [EF Core 11 breaking changes](https://learn.microsoft.com/ef/core/what-is-new/ef-core-11.0/breaking-changes)
* [.NET 11 compatibility changes](https://learn.microsoft.com/dotnet/core/compatibility/11)
* [EF Core Azure Cosmos DB Provider](https://learn.microsoft.com/ef/core/providers/cosmos) documentation.
* [Cosmos DB index policy](https://learn.microsoft.com/azure/cosmos-db/index-policy) documentation.
* [Test Azure Cosmos DB Context](https://github.com/CommunityToolkit/Datasync/blob/main/tests/CommunityToolkit.Datasync.TestCommon/Databases/CosmosDb/CosmosDbContext.cs)
