# MySQL

Datasync does not validate MySQL or MariaDB with EF Core 11. The toolkit stopped testing MySQL in 10.0.0. The setup below describes the legacy model configuration; it is not an 11.0.0 support claim.

If you maintain an existing deployment, check the [Pomelo compatibility matrix](https://github.com/PomeloFoundation/Pomelo.EntityFrameworkCore.MySql#compatibility) before upgrading. Do not use an older EF Core provider with EF Core 11. If your provider does not support EF Core 11, stay on a compatible stack or validate a different provider or repository independently, including migrations, SQL translation and concurrency. Datasync has not validated an alternative MySQL/MariaDB provider.

## Set up

In the `OnModelCreating()` method of your context, add the following for each entity:

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
      modelBuilder.Entity<Model>().Property(m => m.UpdatedAt)
        .ValueGeneratedOnAddOrUpdate();

      modelBuilder.Entity<Model>().Property(m => m.Version)
        .IsRowVersion();

      base.OnModelCreating(modelBuilder);
    }


## Support and further information

* [Official docs: MySql and Entity Framework Core](https://dev.mysql.com/doc/connector-net/en/connector-net-entityframework-core.html)
* [Pomelo docs: MySql](https://github.com/PomeloFoundation/Pomelo.EntityFrameworkCore.MySql)
