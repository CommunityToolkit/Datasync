# SqLite

!!! warning
    Do not use SqLite for production services.  SqLite is only suitable for client-side usage in production.

## Set up

SqLite doesn't have a date/time field that supports millisecond accuracy.  As such, it isn't suitable for anything except for testing.  If you wish to use SqLite, ensure you implement a value converter and value comparer on each model for date/time properties.  The easiest method to implement value converters and comparers is in the `OnModelCreating(ModelBuilder)` method of your `DbContext`:

    protected override void OnModelCreating(ModelBuilder builder)
    {
        var timestampProps = builder.Model.GetEntityTypes().SelectMany(t => t.GetProperties())
            .Where(p => p.ClrType == typeof(byte[]) && p.ValueGenerated == ValueGenerated.OnAddOrUpdate);
        var converter = new ValueConverter<byte[], string>(
            v => Encoding.UTF8.GetString(v),
            v => Encoding.UTF8.GetBytes(v)
        );
        foreach (var property in timestampProps)
        {
            property.SetValueConverter(converter);
            property.SetDefaultValueSql("STRFTIME('%Y-%m-%d %H:%M:%f', 'NOW')");
        }
        base.OnModelCreating(builder);
    }

Install an update trigger when you initialize the database:

    internal static void InstallUpdateTriggers(DbContext context)
    {
        foreach (var table in context.Model.GetEntityTypes())
        {
            var props = table.GetProperties().Where(prop => prop.ClrType == typeof(byte[]) && prop.ValueGenerated == ValueGenerated.OnAddOrUpdate);
            foreach (var property in props)
            {
                var sql = $@"
                    CREATE TRIGGER s_{table.GetTableName()}_{prop.Name}_UPDATE AFTER UPDATE ON {table.GetTableName()}
                    BEGIN
                        UPDATE {table.GetTableName()}
                        SET {prop.Name} = STRFTIME('%Y-%m-%d %H:%M:%f', 'NOW')
                        WHERE rowid = NEW.rowid;
                    END
                ";
                context.Database.ExecuteSqlRaw(sql);
            }
        }
    }

Ensure that the `InstallUpdateTriggers` method is only called once during database initialization:

    public void InitializeDatabase(DbContext context)
    {
        bool created = context.Database.EnsureCreated();
        if (created && context.Database.IsSqlite())
        {
            InstallUpdateTriggers(context);
        }
        context.Database.SaveChanges();
    }

## .NET 11.0

Datasync 11.0.0 targets `net11.0` and aligns with EF Core 11 (`Microsoft.EntityFrameworkCore.Sqlite` `11.0.1` in this release), which `CommunityToolkit.Datasync.Client` depends on directly for `OfflineDbContext`. Review the resolved SQLite native bundle, any package pins, and your in-place database upgrade plan before shipping.

### EF provider alignment and SQLitePCLRaw 3.x bundle

`Microsoft.EntityFrameworkCore.Sqlite` `11.0.1` resolves the **`SQLitePCLRaw` 3.x** stack by default:

* `Microsoft.EntityFrameworkCore.Sqlite.Core` `11.0.1` and `Microsoft.Data.Sqlite.Core` `11.0.1`
* `SQLitePCLRaw.bundle_e_sqlite3` `3.0.5` (which pulls `SQLitePCLRaw.config.e_sqlite3` `3.0.5`, `SQLitePCLRaw.provider.e_sqlite3` `3.0.5`, `SQLitePCLRaw.core` `3.0.5`, and native `SQLite` `3.53.4`)

Verify the actual packages resolved for every TFM and RID you ship (`dotnet list package --include-transitive` or `obj/project.assets.json`), and test native SQLite loading at runtime on every shipped architecture. For legacy-platform impact, `Microsoft.Data.Sqlite` 11.0 dropped `.NET Framework` (targeting `net10.0+`), while `SQLitePCLRaw.bundle_e_sqlite3` 3.x / native `SQLite` 3.53+ dropped UWP and classic Xamarin native binaries; Datasync 10.x already required .NET 10, so this only affects solutions sharing SQLite helpers with older non-Datasync projects.

### Standard bundle vs. custom bundles (system SQLite, SQLCipher, etc.)

* **Standard bundle users (`e_sqlite3`):** `Microsoft.EntityFrameworkCore.Sqlite` `11.0.1` brings `SQLitePCLRaw.bundle_e_sqlite3` `3.0.5` and initializes it automatically.
* **Custom bundle users (`Microsoft.EntityFrameworkCore.Sqlite.Core` + custom native SQLite):** Several legacy 2.x bundles — including `SQLitePCLRaw.bundle_sqlite3`, `SQLitePCLRaw.bundle_winsqlite3`, `SQLitePCLRaw.bundle_e_sqlcipher`, `SQLitePCLRaw.bundle_green`, and `SQLitePCLRaw.bundle_e_sqlite3mc` — were **discontinued in `SQLitePCLRaw` 3.0** and have no 3.x releases (see the [SQLitePCLRaw 3.0 release notes](https://github.com/ericsink/SQLitePCL.raw/blob/main/v3.md)). Do not mix 2.x bundles with `SQLitePCLRaw.core` 3.x:
  * **System SQLite:** Replace `SQLitePCLRaw.bundle_sqlite3` / `SQLitePCLRaw.bundle_winsqlite3` with `SQLitePCLRaw.provider.sqlite3` or `SQLitePCLRaw.provider.winsqlite3` (`3.x`) and call `SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3())` (or `SQLite3Provider_winsqlite3`) explicitly instead of `Batteries_V2.Init()`.
  * **Encrypted SQLite (SQLCipher / Multiple Ciphers / SEE):** Migrate to `SQLite3MC.PCLRaw.bundle`, SQLite Encryption Extension (SEE), or a 3.x-compatible SQLCipher build; see [SQLitePCLRaw encryption options](https://github.com/ericsink/SQLitePCL.raw/wiki/SQLite-encryption-options-for-use-with-SQLitePCLRaw) and [Custom SQLite versions](https://learn.microsoft.com/dotnet/standard/data/sqlite/custom-versions).
  * **Datasync client dependency note:** `CommunityToolkit.Datasync.Client` depends unconditionally on `Microsoft.EntityFrameworkCore.Sqlite` (which brings `SQLitePCLRaw.bundle_e_sqlite3`). Custom SQLite providers and encrypted bundles are **not** validated in Datasync CI — verify provider initialization order and native library loading on every shipped architecture.

### When application pins can be removed

On Datasync 10.x (EF Core 10), apps frequently added an explicit `SQLitePCLRaw.bundle_e_sqlite3` `3.x` pin to override the older `2.x` bundle flagged by `NU1903` ([issue #492](https://github.com/CommunityToolkit/Datasync/issues/492)).

* **On Datasync 11.0.0 / EF Core 11:** `Microsoft.EntityFrameworkCore.Sqlite` `11.0.1` already resolves `SQLitePCLRaw.bundle_e_sqlite3` `3.0.5`. Remove stale `2.x` or older `3.x` pins (including in `Directory.Packages.props` with Central Package Management), which can trigger `NU1605` downgrade errors or hold back fixes. Only keep an explicit `3.x` pin if you intentionally need a newer patch than the one pulled by EF Core 11.
* **On Datasync 10.x:** Keep the `SQLitePCLRaw.bundle_e_sqlite3` `3.x` workaround while your project remains on EF Core 10 if its default bundle is still on `2.x`.

### Safe in-place upgrade checklist

Although SQLite is not supported for production servers, it is the production local store for `OfflineDbContext` clients. **Do not delete an existing offline database as a generic upgrade or rollback step** — doing so permanently discards pending edits in `DatasyncOperationsQueue` and resets `DatasyncDeltaTokens`.

1. **Back up the database:** Close connections or checkpoint WAL journals (or back up the database together with `-wal` and `-shm` files) and verify restore works.
2. **Preserve pending offline writes and delta tokens:** Copy a real 10.x offline database containing synced rows, queued mutations (`DatasyncOperationsQueue`), and checkpoints (`DatasyncDeltaTokens`).
3. **Test migrations on the copy:** Apply your EF Core 11 migrations against the copy and confirm no unexpected schema rebuilds or data loss occur.
4. **Verify timestamp precision, converters, sync, and native loading:** Confirm existing `DateTimeOffset` / `Version` value converters read existing rows consistently, verify `PushAsync()` / `PullAsync()` and conflict resolution, and test native SQLite loading on every shipped RID/architecture.

See [Creating offline clients](../../client/index.md#upgrade-an-existing-offline-database-to-net-11) for client-specific steps. For Blazor WebAssembly, keep the [online-only Blazor WASM guidance](../../client/advanced/blazor-wasm.md) — offline SQLite in the browser is not validated for 11.0.0.

### Server-side timestamp accuracy warning

The server-side limitation is unchanged in .NET 11: SQLite still lacks native millisecond-accuracy `DateTimeOffset` storage and native server-generated `rowversion` concurrency tokens, so it remains unsuitable for production Datasync servers. Keep existing value-converter formats unchanged unless you migrate stored rows on disk.

## Support and further information

* [Upgrade from Datasync 10.x to 11.0.0](../../../upgrade-11.md)
* [Creating offline clients](../../client/index.md#upgrade-an-existing-offline-database-to-net-11)
* [Blazor WASM support](../../client/advanced/blazor-wasm.md)
* [EF Core 11 breaking changes](https://learn.microsoft.com/ef/core/what-is-new/ef-core-11.0/breaking-changes)
* [EF Core SQLite Provider](https://learn.microsoft.com/ef/core/providers/sqlite/)
* [Custom SQLite versions with Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/custom-versions)
* [SQLitePCLRaw repository and bundle guide](https://github.com/ericsink/SQLitePCL.raw)
* [Test SQLite Context](https://github.com/CommunityToolkit/Datasync/blob/main/tests/CommunityToolkit.Datasync.TestCommon/Databases/Sqlite/SqliteDbContext.cs)
