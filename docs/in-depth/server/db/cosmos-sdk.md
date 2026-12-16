# Cosmos (SDK)

Support for Cosmos DB is available in two flavors:

* via [Entity Framework Core](./cosmos.md) - see [EF Core Azure Cosmos DB Provider](https://learn.microsoft.com/ef/core/providers/cosmos/)
* via the Cosmos DB SDK (this document) - see [the official documentation](https://learn.microsoft.com/azure/cosmos-db/nosql/quickstart-dotnet)

There are differences between the two providers that impact how you configure the container and the operations that are available.

Use the [CommunityToolkit.Datasync.Server.CosmosDb](https://www.nuget.org/packages/CommunityToolkit.Datasync.Server.CosmosDb) package to add support for this repository.

Azure Cosmos DB is a fully managed NoSQL database for high-performance applications of any size or scale.  See [Azure Cosmos DB for NoSQL .NET SDK](https://learn.microsoft.com/azure/cosmos-db/nosql/quickstart-dotnet) for information on using Azure Cosmos DB via the SDK.

!!! info
    The Cosmos DB library and sample has been kindly contributed to the community by @richard-einfinity.

## Set up

1.  Set up the Cosmos Container with a composite index that specifies the `UpdatedAt` and `Id` fields.  Composite indices can be added to a container through the Azure portal, ARM, Bicep, Terraform, or within code. Here's an example [bicep](https://learn.microsoft.com/azure/azure-resource-manager/bicep/overview) resource definition that would store all datasync entities in the same container:

        resource container 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2022-05-15' = {
          parent: database
          name: containerName
          properties: {
            resource: {
              id: containerName
              partitionKey: {
                paths: [ '/entity' ]
                kind: 'Hash'
              }
              indexingPolicy: {
                indexingMode: 'consistent'
                includedPaths: [ { path: '/*' } ]
                excludedPaths: [ { path: '/_etag/?' } ]
                compositeIndexes: [
                  [
                    { path: '/updatedAt', order: 'ascending' }
                    { path: '/id', order: 'ascending' }
                  ]
                ]
              }
            }
          }
        }

    You must include a composite index for each combination of filters that you require.  A "client-side evaluation" exception will be generated (which is turned into a `400 Bad Request` by the server) if you do not have the appropriate composite indices for the request.
    
    You can also review the [bicep module](https://github.com/CommunityToolkit/Datasync/blob/main/samples/datasync-server-cosmosdb-singlecontainer/infra/resources.bicep) that is used in the sample.

    If you pull a subset of items in the table, ensure you specify all properties involved in the query.

2. Create an appropriate model that inherits from `CosmosTableData<TEntity>`:

        public class TodoItem : CosmosTableData<TodoItem>
        {
            [Required, MinLength(1)]
            public string Title { get; set; } = string.Empty;

            public bool IsComplete { get; set; }
        }

3. In `Program.cs`, configure a `CosmosClient` and add this to the services collection as a singleton:

        CosmosClient cosmosClient = new CosmosClient(connectionString, new CosmosClientOptions()
            {
                UseSystemTextJsonSerializerWithOptions = new()
                {
                    Converters =
                    {
                        new JsonStringEnumConverter(),
                        new DateTimeOffsetConverter(),
                        new DateTimeConverter(),
                        new TimeOnlyConverter(),
                        new SpatialGeoJsonConverter()
                    },
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull | JsonIgnoreCondition.WhenWritingDefault,
                    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
                    ReferenceHandler = ReferenceHandler.Preserve
                }
            });

    You can obtain the connection string from the Cosmos resource page within the Azure Portal.

4. Create an `ICosmosTableOptions<TEntity>` object for each entity you wish to use for datasync purposes. The library provides two implementations:

    * `CosmosSharedTableOptions<TEntity>` stores entities in a single container using a partition key based on the entity name.
    * `CosmosSingleTableOptions<TEntity>` stores entities by compressing the ID and partition key into the ID of the entity.

    You can also specify your own implementation for custom logic in determining the partition key and ID.  Add the `ICosmosTableOptions<TEntity>` objects to the services collection in `Program.cs`:

        builder.Services.AddSingleton<ICosmosTableOptions<TodoItem>>(new CosmosSharedTableOptions<TodoItem>("TodoDb", "TodoContainer"));
        builder.Services.AddSingleton<ICosmosTableOptions<TodoList>>(new CosmosSharedTableOptions<TodoList>("TodoDb", "TodoContainer"));

5. Add the Cosmos repositories to the services collection within `Program.cs` with the following code:

        builder.Services.AddSingleton(typeof(IRepository<>), typeof(CosmosTableRepository<>));
        builder.Services.AddDatasyncServices();

6. Create a controller for each datasync entity:

        [Route("tables/[controller]")]
        public class TodoItemController : TableController<TodoItem>
        {
            public TodoItemController(IRepository<TodoItem> repository) : base(repository)
            {
            }
        }

You may add other settings to the repository to enable access control providers, logging, and other advanced features.  For more information, see the [documentation on the TableController](../index.md#table-controller-options).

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
        "ContainerName": "TodoContainer",
        "UseEmulator": true
      }
    }
    ```

3. Configure `CosmosClient` in `Program.cs` so emulator-only transport settings (`ConnectionMode.Gateway`, `LimitToEndpoint = true`, and loopback-only self-signed certificate acceptance) are applied only when `Cosmos:UseEmulator` is `true` in Development, leaving remote Azure Cosmos DB connections untouched:

    ```csharp
    using System.Collections.ObjectModel;
    using System.Net.Security;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using CommunityToolkit.Datasync.Server.Abstractions.Json;
    using CommunityToolkit.Datasync.Server.CosmosDb;
    using Microsoft.Azure.Cosmos;

    string connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");
    string databaseName = builder.Configuration["Cosmos:DatabaseName"] ?? "TodoDb";
    string containerName = builder.Configuration["Cosmos:ContainerName"] ?? "TodoContainer";
    bool useEmulator = builder.Environment.IsDevelopment()
        && builder.Configuration.GetValue<bool>("Cosmos:UseEmulator");

    CosmosClientOptions clientOptions = new()
    {
        UseSystemTextJsonSerializerWithOptions = new()
        {
            Converters =
            {
                new JsonStringEnumConverter(),
                new DateTimeOffsetConverter(),
                new DateTimeConverter(),
                new TimeOnlyConverter(),
                new SpatialGeoJsonConverter()
            },
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull | JsonIgnoreCondition.WhenWritingDefault,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            ReferenceHandler = ReferenceHandler.Preserve
        }
    };

    if (useEmulator)
    {
        clientOptions.ConnectionMode = ConnectionMode.Gateway;
        clientOptions.LimitToEndpoint = true;
        clientOptions.HttpClientFactory = () => new HttpClient(new HttpClientHandler
        {
            // Accept the emulator's self-signed certificate on loopback only.
            ServerCertificateCustomValidationCallback = (request, _, _, errors) =>
                errors == SslPolicyErrors.None || request.RequestUri?.IsLoopback == true
        });
    }

    CosmosClient cosmosClient = new(connectionString, clientOptions);
    builder.Services.AddSingleton(cosmosClient);
    builder.Services.AddSingleton<ICosmosTableOptions<TodoItem>>(new CosmosSharedTableOptions<TodoItem>(databaseName, containerName));
    builder.Services.AddSingleton<ICosmosTableOptions<TodoList>>(new CosmosSharedTableOptions<TodoList>(databaseName, containerName));
    builder.Services.AddSingleton(typeof(IRepository<>), typeof(CosmosTableRepository<>));
    ```

4. When starting against a fresh emulator container, provision the database and shared container with the `/entity` partition key and composite index before serving requests (gated on `useEmulator` so local runs against a pre-provisioned Azure account do not require metadata-write permissions):

    ```csharp
    if (useEmulator)
    {
        Database database = await cosmosClient.CreateDatabaseIfNotExistsAsync(databaseName);
        _ = await database.CreateContainerIfNotExistsAsync(new ContainerProperties(containerName, "/entity")
        {
            IndexingPolicy = new()
            {
                CompositeIndexes =
                {
                    new Collection<CompositePath>
                    {
                        new() { Path = "/updatedAt", Order = CompositePathSortOrder.Ascending },
                        new() { Path = "/id", Order = CompositePathSortOrder.Ascending }
                    }
                }
            }
        });
    }
    ```

!!! note "Emulator differences vs. Azure Cosmos DB"
    The vNext emulator runs in **Gateway mode** only, does not enforce authentication or RBAC, accepts custom composite/range/spatial indexing policies as no-ops without enforcing them at query time, does not enforce live service `id` character restrictions (`/`, `\`, `?`, `#`) or RU throttling, and supports the API for NoSQL only (not Cosmos DB for MongoDB). Always validate composite indexes, authentication, Direct mode, and writes against a staging Azure Cosmos DB account before production deployment.

## Avoid Client-side evaluations

When constructing a query within a client, avoid the following:

* Math operations such as division, multiplication, floor, ceiling, and round.
* Accessing date/time components such as year, day, or month.
* The use of DateOnly and TimeOnly types.

These are not supported by the query provider for Cosmos DB.  Using them will result in a client-side evaluation.  Client-side evaluations are not supported and will result in a `400 Bad Request` or `500 Internal Server Error`.

## .NET 11.0

`CommunityToolkit.Datasync.Server.CosmosDb` (`11.0.0`) connects directly to Azure Cosmos DB through `Microsoft.Azure.Cosmos` (`3.64.0` in this release) and does **not** use `Microsoft.EntityFrameworkCore.Cosmos`.

* **Packages and dependencies:** Retarget your server project to `net11.0` and update `CommunityToolkit.Datasync.Server` and `CommunityToolkit.Datasync.Server.CosmosDb` together to `11.0.0`. Keep ASP.NET Core OData on `9.x` and `Microsoft.OData.Core`, `Microsoft.OData.Edm`, and `Microsoft.Spatial` aligned on `8.4.x` (`8.4.4`; see [Upgrade from Datasync 10.x to 11.0.0](../../../upgrade-11.md)).
* **Document replacement:** `CosmosTableRepository<TEntity>.ReplaceAsync` calls `Container.ReplaceItemAsync` with the incoming `TEntity` payload (replacing the stored document without reading/merging unknown fields). Because typed Datasync clients do not echo server-only properties, preserving extra JSON properties owned by other applications requires merging them from the stored document (for example, in a custom repository or `PreCommitHookAsync`) or keeping them in a separate document/container.
* **Staging checks:** Datasync exercises `CommunityToolkit.Datasync.Server.CosmosDb` in CI against the Linux-based [Azure Cosmos DB vNext emulator](https://learn.microsoft.com/azure/cosmos-db/emulator-linux) in Gateway mode. Before production rollout, validate Direct mode (if used), authentication/RBAC, composite-index enforcement (`/updatedAt`, `/id`), partition-key parsing (`CosmosSharedTableOptions` / `CosmosSingleTableOptions`), `_etag` concurrency (`IfMatchEtag`), RU consumption, and representative OData queries on a staging Azure Cosmos DB container.

## Support and further information

Azure Cosmos DB is supported in the `CommunityToolkit.Datasync.Server.CosmosDb` NuGet package since v9.0.1. For more information, review the following links:

* [Upgrade from Datasync 10.x to 11.0.0](../../../upgrade-11.md)
* [Cosmos (EF Core) .NET 11.0 notes](./cosmos.md#net-110)
* [Azure Cosmos DB .NET SDK](https://learn.microsoft.com/azure/cosmos-db/nosql/quickstart-dotnet) documentation.
* [Cosmos DB index policy](https://learn.microsoft.com/azure/cosmos-db/index-policy) documentation.
* [Cosmos DB single container reference sample](https://github.com/CommunityToolkit/Datasync/tree/main/samples/datasync-server-cosmosdb-singlecontainer)
