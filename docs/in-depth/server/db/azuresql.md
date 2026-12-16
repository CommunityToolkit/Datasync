# Azure SQL and SQL Server

Azure SQL and SQL Server are configured via Entity Framework Core.  Use the [CommunityToolkit.Datasync.Server.EntityFrameworkCore](https://www.nuget.org/packages/CommunityToolkit.Datasync.Server.EntityFrameworkCore) package to add support for this repository.

## Set up

Create a trigger for each entity that will be synchronized:

    CREATE OR ALTER TRIGGER [dbo].[TodoItems_UpdatedAt] ON [dbo].[TodoItems]
        AFTER INSERT, UPDATE
    AS
    BEGIN
        SET NOCOUNT ON;
        UPDATE 
            [dbo].[TodoItems] 
        SET 
            [UpdatedAt] = GETUTCDATE() 
        WHERE 
            [Id] IN (SELECT [Id] FROM INSERTED);
    END

You can install this trigger using either a migration or immediately after `EnsureCreated()` to create the database.  As with any Entity Framework Core based system, you must adjust your model within your `DbContext` as follows:

    protected void OnModelCreating(ModelBuilder builder)
    {
      base.OnModelCreating(builder);

      builder.Entity<TodoItem>().ToTable(t => t.HasTrigger("TodoItems_UpdatedAt"));
    }

## .NET 11.0

Datasync 11.0.0 targets `net11.0` and aligns `CommunityToolkit.Datasync.Server.EntityFrameworkCore` with EF Core 11 (`Microsoft.EntityFrameworkCore.SqlServer` `11.0.x`), which pulls `Microsoft.Data.SqlClient` `7.x` (`7.1.2` with EF Core `11.0.1`). Review the following changes before deploying to production.

### Database compatibility level (default 160 vs. 150 override)

In EF Core 11, `UseSqlServer(...)` defaults to generating T-SQL targeting compatibility level **160** (SQL Server 2022) — for example, using `LEAST`/`GREATEST` for `Math.Min`, `Math.Max`, and certain `Skip`/`Take` translations. This setting controls EF Core's SQL generation only; it does **not** alter the database's configured compatibility level.

Existing SQL Server 2019 instances, or Azure SQL databases restored from older backups, can still run at compatibility level **150** or lower. Queries that rely on level-160 syntax will fail at runtime against those databases.

1. Check the actual compatibility level of every staging and production database (including Azure SQL):

    ```sql
    SELECT name, compatibility_level
    FROM sys.databases
    WHERE name = DB_NAME();
    ```

2. If the database is at level `150` (or another supported level below `160`) and you are not raising it during this rollout, configure EF Core to match the database:

    ```csharp
    builder.Services.AddDbContext<AppDbContext>(options =>
        options.UseSqlServer(
            connectionString,
            sqlOptions => sqlOptions.UseCompatibilityLevel(150)));
    ```

3. Verify representative LINQ/OData `$filter`, `$orderby`, `$skip`/`$top`, and delta-sync (`UpdatedAt gt ...`) queries and paging in staging at the actual database level.

!!! note
    Datasync's own integration tests run against SQL Server 2025 (`mcr.microsoft.com/mssql/server:2025-CU2-ubuntu-22.04`) using SQL authentication (`sa`) and default `UseSqlServer(connectionString)` settings (compatibility level 160). Entra ID authentication (`Microsoft.Data.SqlClient.Extensions.Azure`), `UseCompatibilityLevel(150)`, existing-database migrations, and `SqlVector<T>` columns are **not** exercised in CI and must be validated in your staging environment.

### Microsoft.Data.SqlClient 7 and Entra ID authentication

`Microsoft.EntityFrameworkCore.SqlServer` `11.0.1` depends on `Microsoft.Data.SqlClient` `7.1.2`. SqlClient 7 separates Azure / Microsoft Entra ID authentication providers out of the core package:

* **Built-in Entra authentication modes require the Azure extension package:** If your app uses built-in Entra modes such as `ActiveDirectoryDefault`, `ActiveDirectoryManagedIdentity`, `ActiveDirectoryWorkloadIdentity`, `ActiveDirectoryServicePrincipal`, or `ActiveDirectoryInteractive`, add `Microsoft.Data.SqlClient.Extensions.Azure` to your server project:

    ```xml
    <PackageReference Include="Microsoft.Data.SqlClient.Extensions.Azure" Version="7.1.2" />
    ```

  No code changes are required beyond adding the package reference.
* **Obsolete password-based Entra mode:** `SqlAuthenticationMethod.ActiveDirectoryPassword` is obsolete in SqlClient 7. Migrate to `ActiveDirectoryDefault`, Managed Identity, or `ActiveDirectoryInteractive`.
* **Unaffected authentication modes:** SQL authentication (`User ID`/`Password`), Windows Integrated Security, and manual tokens passed via `SqlConnection.AccessToken` or `AccessTokenCallback` do not require `Microsoft.Data.SqlClient.Extensions.Azure`.

Because local development often uses SQL authentication or LocalDB while staging and production use Managed Identity or `ActiveDirectoryDefault`, test startup and connection opening in staging with the production authentication mode.

### Migrations, EF Core Design, and no-migrations behavior

* **Explicit `Microsoft.EntityFrameworkCore.Design`:** In EF Core 11, `Microsoft.EntityFrameworkCore.Tools` no longer brings `Microsoft.EntityFrameworkCore.Design` transitively. Add an explicit `Microsoft.EntityFrameworkCore.Design` reference (matching your EF Core `11.0.x` patch) to the project used by EF tooling and update `dotnet-ef` to `11.x`:

    ```xml
    <PackageReference Include="Microsoft.EntityFrameworkCore.Design" Version="11.0.1">
      <PrivateAssets>all</PrivateAssets>
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
    </PackageReference>
    ```

  The `CommunityToolkit.Datasync.Server.Template.CSharp::11.0.0` template already includes this reference; existing apps upgrading from 10.x must add it themselves.
* **Exception when no migrations are found:** Calling `Database.Migrate()` or `Database.MigrateAsync()` when no migrations exist in the assembly now throws by default (`RelationalEventId.MigrationsNotFound`). If you manage schemas outside EF Migrations (DACPAC, DbUp, Flyway, or `EnsureCreatedAsync()`), remove the `Migrate*` call — or explicitly configure warnings if you intentionally call it without migrations:

    ```csharp
    options.ConfigureWarnings(w => w.Ignore(RelationalEventId.MigrationsNotFound));
    ```

* **Scaffolded migration class names:** EF Core 11 includes the migration timestamp ID in generated migration class names (`_<timestamp>_<Name>`), which can trigger analyzer rule `CA1707` under warnings-as-errors; suppress `CA1707` for your `Migrations/*.cs` files in `.editorconfig` if needed.
* **Trigger management:** Keep `CREATE OR ALTER TRIGGER` statements in custom migration SQL steps (or your external schema deployment). EF Core migrations do not create Datasync `UpdatedAt` triggers automatically.

### `SqlVector<T>` materialization

In EF Core 11, `SqlVector<T>` properties are no longer included in `SELECT` statements by default when materializing entities (they return `null`, though they remain usable in `WHERE` and `ORDER BY` clauses such as `VectorDistance()` and `VectorSearch()`). If you need to read vector values back, project them explicitly or opt the property in with `Property(...).Metadata.IsAutoLoaded = true`.

Vector columns are not part of the Datasync OData wire contract or offline SQLite client schema. Keep vector embeddings out of synchronized Datasync DTOs (or in a separate table) so `PUT` updates via `EntityTableRepository<TEntity>` do not overwrite server-only mapped columns.

### Staging verification

Before deploying to production, verify against a staging copy matching production's SQL engine, compatibility level, and authentication mode:

1. **Startup and authentication:** Confirm connection opening and token acquisition with the production Entra or SQL authentication mode.
2. **Trigger-generated `UpdatedAt`:** Insert and update records through Datasync endpoints and verify `HasTrigger(...)` prevents SQL Server `OUTPUT` errors and `UpdatedAt` advances in UTC.
3. **Concurrency (`Version` / `ETag`):** Confirm `rowversion` updates on every write and stale `If-Match` headers on `PUT`/`DELETE` return `412 Precondition Failed` (or `409 Conflict` on `DbUpdateConcurrencyException`).
4. **Queries, paging, and migrations:** Exercise representative OData `$filter`, `$orderby`, `$skip`/`$top`, and delta-sync queries, and rehearse migrations on a backup copy before cutover.

## Support and further information

For more information, review:

* [Upgrade from Datasync 10.x to 11.0.0](../../../upgrade-11.md)
* [EF Core 11 breaking changes](https://learn.microsoft.com/ef/core/what-is-new/ef-core-11.0/breaking-changes)
* [.NET 11 compatibility changes](https://learn.microsoft.com/dotnet/core/compatibility/11)
* [Microsoft.Data.SqlClient 7.0 release notes](https://github.com/dotnet/SqlClient/blob/main/release-notes/7.0/7.0.0.md)
* [Connect to SQL with Microsoft Entra authentication](https://learn.microsoft.com/sql/connect/ado-net/sql/azure-active-directory-authentication)
* [EF Core SQL Server tables with triggers](https://learn.microsoft.com/ef/core/what-is-new/ef-core-7.0/breaking-changes?tabs=v7#sqlserver-tables-with-triggers)
* [Test Azure SQL Context](https://github.com/CommunityToolkit/Datasync/blob/main/tests/CommunityToolkit.Datasync.TestCommon/Databases/AzureSql/AzureSqlDbContext.cs)
