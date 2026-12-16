# Datasync 11.0.0 release notes

Datasync 11.0.0 moves the client, server, samples and server template to .NET 11 and aligns the EF repositories with EF Core 11. Use Datasync 10.x if your applications still target .NET 10. Follow the [10.x to 11.0.0 upgrade guide](upgrade-11.md) before deploying.

## Changes to review before rollout

- **Cosmos EF Core:** [Writes (`PUT` and soft-delete `DELETE`) can remove unmapped JSON fields](in-depth/server/db/cosmos.md#net-110). Validate documents, composite indexes, authentication, and writes on a staging Azure Cosmos DB account before enabling writes in production — the local Cosmos vNext emulator does not enforce composite indexes, Direct mode, authentication, illegal `id` character restrictions, or RU throttling. The direct Cosmos SDK repository is not affected by EF serialization changes.
- **SQL Server and Azure SQL:** [EF defaults to SQL compatibility level 160 and SqlClient 7 splits out built-in Entra authentication](in-depth/server/db/azuresql.md#net-110). Check the database level, authentication and migrations separately.
- **SQLite (server):** [The EF Core 11 SQLite provider requires `SQLitePCLRaw.*` 3.0.5 or later](in-depth/server/db/sqlite.md#net-110) — remove earlier pins. SQLite remains unsuitable for production Datasync servers.
- **SQLite (offline clients):** [Check the native bundle and upgrade existing databases in place](in-depth/client/index.md#sqlite-native-bundles), preserving pending writes and delta tokens.
- **OpenAPI and OData:** The ASP.NET Core OpenAPI integration defaults to [OpenAPI 3.2](in-depth/server/openapi/net11.md). ASP.NET Core OData remains on 9.x with ODataLib and Spatial 8.4.x.
- **Samples and template:** The sample workflows build against packages from the branch. The generated template was exercised with EF tooling and disposable SQL Server. The Avalonia, MAUI and Uno iOS sample jobs verified simulator startup; other sample targets were build-validated, not certified on physical devices. See [sample prerequisites](samples/todoapp/prerequisites.md) for toolchains and platform minimums.
