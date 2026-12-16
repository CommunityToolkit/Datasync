// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Xunit;

namespace CommunityToolkit.Datasync.TestCommon.Databases;

[ExcludeFromCodeCoverage]
public class AzureSqlDbContext(DbContextOptions<AzureSqlDbContext> options) : BaseDbContext<AzureSqlDbContext, AzureSqlEntityMovie>(options)
{
    public static async Task<AzureSqlDbContext> CreateContextAsync(
        string connectionString, ITestOutputHelper output = null, bool clearEntities = true, bool useCompatibilityLevel150 = false)
    {
        if (string.IsNullOrEmpty(connectionString))
        {
            throw new ArgumentNullException(nameof(connectionString));
        }

        if (useCompatibilityLevel150)
        {
            // The container normally connects to master. Only lower compatibility on a test database.
            connectionString = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "DatasyncCompat150" }.ConnectionString;
        }

        DbContextOptionsBuilder<AzureSqlDbContext> optionsBuilder = new DbContextOptionsBuilder<AzureSqlDbContext>()
            .UseSqlServer(connectionString, sqlOptions =>
            {
                if (useCompatibilityLevel150)
                {
                    sqlOptions.UseCompatibilityLevel(150);
                }
            })
            .EnableLogging(output);
        AzureSqlDbContext context = new(optionsBuilder.Options);

        await context.InitializeDatabaseAsync(clearEntities, useCompatibilityLevel150);
        await context.PopulateDatabaseAsync();
        return context;
    }

    private async Task InitializeDatabaseAsync(bool clearEntities, bool useCompatibilityLevel150)
    {
        const string datasyncTrigger = @"
            CREATE OR ALTER TRIGGER [dbo].[{0}_datasync] ON [dbo].[{0}] AFTER INSERT, UPDATE AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE
                    [dbo].[{0}]
                SET
                    [UpdatedAt] = SYSUTCDATETIME()
                WHERE
                    [Id] IN (SELECT [Id] FROM INSERTED);
            END
        ";

        await Database.EnsureCreatedAsync();
        if (useCompatibilityLevel150)
        {
            await Database.ExecuteSqlRawAsync("ALTER DATABASE [DatasyncCompat150] SET COMPATIBILITY_LEVEL = 150;");
        }

        await ExecuteRawSqlOnEachEntityAsync(datasyncTrigger);

        if (clearEntities)
        {
            await ExecuteRawSqlOnEachEntityAsync("DELETE FROM [dbo].[{0}]");
        }
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateOnly>().HaveConversion<DateOnlyConverter>().HaveColumnType("date");
        base.ConfigureConventions(configurationBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AzureSqlEntityMovie>().ToTable(tb => tb.HasTrigger("datasync_trigger"));
        base.OnModelCreating(modelBuilder);
    }

    internal class DateOnlyConverter : ValueConverter<DateOnly, DateTime>
    {
        public DateOnlyConverter() : base(d => d.ToDateTime(TimeOnly.MinValue), d => DateOnly.FromDateTime(d))
        {
        }
    }
}
