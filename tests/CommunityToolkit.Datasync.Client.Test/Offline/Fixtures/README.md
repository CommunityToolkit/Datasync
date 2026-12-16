# v10-offline.sqlite

This synthetic fixture was created from Datasync's .NET 10 baseline (`f78b8f4193bcb309fb0a18d9de5ab83bb90fd154`), using SDK 10.0.405 and EF Core 10.0.16. It contains no application or account data.

To regenerate it at that baseline, open a new file-backed SQLite database with the client test project's `TestDbContext` (pooling disabled) and call `EnsureCreatedAsync`. Mock a successful `Movies.PullAsync` response containing the test-data `BlackPanther` movie with `Id = "pulled"`, `UpdatedAt = 2025-01-15T12:00:00Z`, and `Version = "initial"`. Add another `BlackPanther` movie with `Id = "queued"`, call `SaveChangesAsync`, and dispose the context. This produces one queued add and one delta token through the v10 client APIs.

The upgrade test opens a copy without recreating the schema. Run `PRAGMA journal_mode=DELETE;` after regenerating so the fixture remains a single self-contained `.sqlite` file with no `-wal` or `-shm` sidecars.
