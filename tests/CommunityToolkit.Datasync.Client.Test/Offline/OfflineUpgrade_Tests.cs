// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.Client.Offline;
using CommunityToolkit.Datasync.Client.Test.Offline.Helpers;
using CommunityToolkit.Datasync.TestCommon.Databases;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text.Json;

namespace CommunityToolkit.Datasync.Client.Test.Offline;

[ExcludeFromCodeCoverage]
[Collection("SynchronizedOfflineTests")]
public class OfflineUpgrade_Tests
{
    [Fact]
    public async Task SqliteV10Database_ResumesQueuedPushAndIncrementalPull()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        string path = Path.Combine(directory.FullName, "offline.sqlite");
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Offline", "Fixtures", "v10-offline.sqlite"), path);
            string connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString();
            DbContextOptions<TestDbContext> options = new DbContextOptionsBuilder<TestDbContext>().UseSqlite(connectionString).Options;
            DateTimeOffset initial = new(2025, 1, 15, 12, 0, 0, TimeSpan.Zero);
            DateTimeOffset latest = initial.AddMinutes(2);
            ClientMovie pushed = new(TestCommon.TestData.Movies.BlackPanther)
            {
                Id = "queued", UpdatedAt = initial.AddMinutes(1), Version = "pushed-version"
            };
            ClientMovie pulled = new(TestCommon.TestData.Movies.BlackPanther)
            {
                Id = "pulled", UpdatedAt = latest, Version = "latest-version"
            };

            await using (TestDbContext context = new(options))
            {
                (await context.Database.EnsureCreatedAsync(token)).Should().BeFalse();
                (await context.DatasyncDeltaTokens.SingleAsync(token)).Value.Should().Be(initial.ToUnixTimeMilliseconds());
                (await context.DatasyncOperationsQueue.SingleAsync(token)).ItemId.Should().Be("queued");
                ClientMovie existing = await context.Movies.SingleAsync(x => x.Id == "pulled", token);
                existing.UpdatedAt.Should().Be(initial);
                existing.Version.Should().Be("initial");
                existing.Title.Should().Be(TestCommon.TestData.Movies.BlackPanther.Title);

                context.Handler.AddResponse(HttpStatusCode.Created, pushed);
                context.Handler.AddResponse(HttpStatusCode.OK, new Page<ClientMovie> { Items = [pulled] });

                PushResult push = await context.Movies.PushAsync(token);
                push.IsSuccessful.Should().BeTrue();
                push.CompletedOperations.Should().Be(1);
                (await context.DatasyncOperationsQueue.CountAsync(token)).Should().Be(0);
                HttpRequestMessage post = context.Handler.Requests.Should().ContainSingle().Subject;
                post.Method.Should().Be(HttpMethod.Post);
                post.RequestUri.AbsolutePath.Should().Be("/tables/movies");
                using JsonDocument payload = JsonDocument.Parse(await post.Content.ReadAsStringAsync(token));
                payload.RootElement.GetProperty("id").GetString().Should().Be("queued");
                ClientMovie pushedMovie = await context.Movies.AsNoTracking().SingleAsync(x => x.Id == "queued", token);
                pushedMovie.Version.Should().Be(pushed.Version);
                pushedMovie.UpdatedAt.Should().Be(pushed.UpdatedAt);

                PullResult pull = await context.Movies.PullAsync(token);
                pull.IsSuccessful.Should().BeTrue();
                pull.Replacements.Should().Be(1);
                context.Handler.Requests.Should().HaveCount(2);
                HttpRequestMessage get = context.Handler.Requests[1];
                get.Method.Should().Be(HttpMethod.Get);
                Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query = QueryHelpers.ParseQuery(get.RequestUri.Query);
                query["$filter"].ToString().Should().Be("(updatedAt gt cast(2025-01-15T12:00:00.000Z,Edm.DateTimeOffset))");
                query["__includedeleted"].ToString().Should().Be("true");
                (await context.DatasyncDeltaTokens.AsNoTracking().SingleAsync(token)).Value.Should().Be(latest.ToUnixTimeMilliseconds());
                (await context.Movies.AsNoTracking().SingleAsync(x => x.Id == "pulled", token)).Version.Should().Be(pulled.Version);
            }

            // Reopen the upgraded database in a fresh context to verify persisted state survives round-trip.
            await using (TestDbContext reopened = new(options))
            {
                (await reopened.DatasyncOperationsQueue.CountAsync(token)).Should().Be(0);
                (await reopened.DatasyncDeltaTokens.AsNoTracking().SingleAsync(token)).Value.Should().Be(latest.ToUnixTimeMilliseconds());
                (await reopened.Movies.AsNoTracking().SingleAsync(x => x.Id == "queued", token)).Version.Should().Be(pushed.Version);
                (await reopened.Movies.AsNoTracking().SingleAsync(x => x.Id == "pulled", token)).Version.Should().Be(pulled.Version);
            }
        }
        finally
        {
            if (directory.Exists)
            {
                directory.Delete(recursive: true);
            }
        }
    }
}
