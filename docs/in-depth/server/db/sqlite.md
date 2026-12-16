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

The EF Core 11 SQLite provider requires version **3.0.5 or later** of the bundled `SQLitePCLRaw.*` packages. Remove any pins to earlier versions from your project files and `Directory.Packages.props` so NuGet can resolve the provider's dependencies.

### Server-side timestamp accuracy warning

SQLite still lacks native millisecond-accuracy `DateTimeOffset` storage and server-generated `rowversion` concurrency tokens, so it remains unsuitable for production Datasync servers. Keep existing value-converter formats unchanged unless you migrate stored rows on disk.

## Support and further information

* [Upgrade from Datasync 10.x to 11.0.0](../../../upgrade-11.md)
* [EF Core 11 breaking changes](https://learn.microsoft.com/ef/core/what-is-new/ef-core-11.0/breaking-changes)
* [EF Core SQLite Provider](https://learn.microsoft.com/ef/core/providers/sqlite/)
* [Custom SQLite versions with Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/custom-versions)
* [SQLitePCLRaw repository and bundle guide](https://github.com/ericsink/SQLitePCL.raw)
* [Test SQLite Context](https://github.com/CommunityToolkit/Datasync/blob/main/tests/CommunityToolkit.Datasync.TestCommon/Databases/Sqlite/SqliteDbContext.cs)
