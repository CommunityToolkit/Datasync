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

Datasync 11.0.0 targets `net11.0` and uses EF Core 11 (`Microsoft.EntityFrameworkCore.SqlServer` `11.0.x`), which pulls `Microsoft.Data.SqlClient` `7.x` (`7.1.2` with EF Core `11.0.1`). Review the [EF Core 11 breaking changes](https://learn.microsoft.com/ef/core/what-is-new/ef-core-11.0/breaking-changes) and [SqlClient 7.0 release notes](https://github.com/dotnet/SqlClient/blob/main/release-notes/7.0/7.0.0.md) alongside the Datasync-specific points below.

### Database compatibility level (default 160)

EF Core 11's `UseSqlServer(...)` now targets SQL Server compatibility level **160** (SQL Server 2022) by default when generating SQL — this does **not** change your database's setting. Check the actual level of each database (including Azure SQL):

```sql
SELECT name, compatibility_level FROM sys.databases WHERE name = DB_NAME();
```

If a database runs below `160` (for example, level `150` on SQL Server 2019 or an older Azure SQL database), configure EF Core to match it:

```csharp
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(connectionString, sqlOptions => sqlOptions.UseCompatibilityLevel(150)));
```

### SqlClient 7 and Entra ID authentication

`Microsoft.Data.SqlClient` 7 moves built-in Microsoft Entra ID authentication providers out of the core package:

* **Built-in Entra modes** (such as `ActiveDirectoryDefault`, Managed Identity, Workload Identity, Service Principal, or Interactive): add `Microsoft.Data.SqlClient.Extensions.Azure` (`7.x`) to your server project; no code changes are required. `SqlAuthenticationMethod.ActiveDirectoryPassword` is obsolete — migrate to a supported mode.
* **SQL authentication, Windows Integrated Security, and manual `AccessToken` / `AccessTokenCallback`:** unaffected; no additional package is required.

### Other EF Core 11 SQL Server changes

See the [EF Core 11 breaking changes](https://learn.microsoft.com/ef/core/what-is-new/ef-core-11.0/breaking-changes) for full details:

* **Explicit `Microsoft.EntityFrameworkCore.Design`:** `Microsoft.EntityFrameworkCore.Tools` no longer brings `Design` transitively. Add `Microsoft.EntityFrameworkCore.Design` (`11.0.x`, `PrivateAssets="all"`) explicitly to the project used by EF tooling (already included in the `11.0.0` server template), and keep custom `CREATE OR ALTER TRIGGER` SQL in your migrations.
* **Migrations behavior:** Calling `Migrate()`/`MigrateAsync()` with no migrations now throws by default (`RelationalEventId.MigrationsNotFound`), and newly scaffolded migration class names include the timestamp ID (`CA1707`).
* **`SqlVector<T>` columns:** Vector properties are no longer auto-loaded by default and are not part of the Datasync OData wire contract; keep embeddings out of synchronized Datasync DTOs (or in a separate table) so `PUT` updates via `EntityTableRepository<TEntity>` do not overwrite server-only mapped columns.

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
