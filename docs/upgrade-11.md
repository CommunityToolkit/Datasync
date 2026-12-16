# Upgrade from Datasync 10.x to 11.0.0

Datasync 11.0.0 targets `net11.0`. Move the applications that reference its server or client packages to .NET 11 and use the corresponding EF Core 11 providers and tools. Applications that cannot move to .NET 11 should stay on Datasync 10.x with their existing .NET 10 and EF Core 10 dependencies. Upgrade each application separately and test the old and new clients against your staging server if they will coexist during rollout.

## What to change in your application

- Install a stable .NET 11 SDK on developer machines and build agents, and the .NET 11 runtime (ASP.NET Core runtime for servers) where you deploy framework-dependent apps. Update `global.json`, target frameworks, workload installations, deployment runtime and container base images as applicable. See [.NET 11 compatibility changes](https://learn.microsoft.com/dotnet/core/compatibility/11) and the [sample prerequisites](samples/todoapp/prerequisites.md).
- Update Datasync references together to `11.0.0`. Align direct EF Core, provider and tooling references on major version 11. Use the same EF patch across your `Microsoft.EntityFrameworkCore.*` packages where possible. Add `Microsoft.EntityFrameworkCore.Design` explicitly to the project used by EF tooling; install or update `dotnet-ef` if you use the CLI. Regenerate compiled models and review [MAUI CoreCLR / Native AOT guidance](in-depth/client/advanced/maui-aot.md) (removing obsolete `EFOptimizeContext` and Mono-only properties). See [EF Core 11 breaking changes](https://learn.microsoft.com/ef/core/what-is-new/ef-core-11.0/breaking-changes).
- For new servers, install `CommunityToolkit.Datasync.Server.Template.CSharp::11.0.0` with `dotnet new install`. Do not regenerate an existing server over your source: upgrade references and configuration in place. The new template already references EF Design explicitly; existing applications must add it themselves where needed.
- Datasync's ASP.NET Core OpenAPI and Swashbuckle integrations use Microsoft.OpenApi 3.x. The built-in ASP.NET Core integration (`CommunityToolkit.Datasync.Server.OpenApi`) emits **OpenAPI 3.2** by default. Explicitly choose 3.1 if consumers need it (covered by the Datasync integration test), or evaluate 3.0 against your toolchain. See [.NET 11 OpenAPI](in-depth/server/openapi/net11.md). `CommunityToolkit.Datasync.Server.NSwag` and `CommunityToolkit.Datasync.Server.Swashbuckle` are **deprecated** in 11.0.0 (emitting non-error `CS0618` warnings); both remain supported throughout 11.x and will be removed in **12.0.0**. Plan your migration to built-in ASP.NET Core OpenAPI using the [NSwag](in-depth/server/openapi/nswag.md#migrating-to-aspnet-core-openapi) or [Swashbuckle](in-depth/server/openapi/swashbuckle.md#migrating-to-aspnet-core-openapi) migration steps. Check generated clients and custom transformers or filters before deploying.
- Datasync intentionally remains on ASP.NET Core OData **9.x** with ODataLib (Core/Edm) and Spatial **8.4.x** ([#594](https://github.com/CommunityToolkit/Datasync/issues/594)). Datasync already aligns those dependencies; keep any application overrides on the compatible line. Do not upgrade those packages independently just to match the .NET major version.

## Check your database provider

| If you use | Before deploying |
| --- | --- |
| [SQL Server or Azure SQL](in-depth/server/db/azuresql.md#net-110) | Check the actual database compatibility level and align EF's SQL generation setting. Add the SqlClient Azure extension if you use a built-in Entra authentication mode. |
| [Azure Cosmos DB through EF Core](in-depth/server/db/cosmos.md#net-110) | **Do not deploy writes until you verify field preservation.** Updating existing documents can remove unmapped JSON fields. Check IDs, partition keys, ETags and query behavior. The [SDK-backed repository](in-depth/server/db/cosmos-sdk.md) does not use the EF provider. |
| [SQLite (server)](in-depth/server/db/sqlite.md#net-110) | Use `SQLitePCLRaw.*` 3.0.5 or later and remove earlier pins. SQLite is for testing only on the server. |
| [SQLite (offline client)](in-depth/client/index.md#sqlite-native-bundles) | Check the native bundle, then [upgrade the existing database in place](in-depth/client/index.md#upgrade-an-existing-offline-database-to-net-11): back up, preserve pending writes and delta tokens, and test native loading on every shipped architecture. |
| [PostgreSQL](in-depth/server/db/pgsql.md) | Use the matching Npgsql EF Core 11 provider. Datasync exercises PostgreSQL with Npgsql in its integration tests. |
| [MySQL or MariaDB](in-depth/server/db/mysql.md) | Not validated for this release. Do not assume an older Pomelo release works with EF Core 11 or that a different provider is a tested replacement. |

## Release checklist

1. Back up production data and offline databases. For Cosmos, use copies of representative existing documents, including fields written by other applications. Check that your restore procedure works.
2. Restore the actual package graph in staging; check provider and native library versions. Run migrations on a copy, regenerate compiled models, and rehearse rollout in the same order you will use in production.
3. Test startup and authentication, representative OData queries and pagination, inserts and updates, concurrency, and push/pull with pending offline writes. Check OpenAPI consumers against the emitted specification. A sample compiling on a platform does not establish runtime compatibility for all deployment targets.
4. Plan rollback before allowing writes. Rolling back binaries does not undo a database migration or restore lost document fields. Keep recoverable backups and account for writes accepted after rollout; do not delete local offline data as a rollback shortcut.

See the [11.0.0 release notes](release-notes-11.md) for the release summary.
