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
            await using TestDbContext context = new(options);

            DateTimeOffset initial = new(2025, 1, 15, 12, 0, 0, TimeSpan.Zero);
            DateTimeOffset latest = initial.AddMinutes(2);
            (await context.DatasyncDeltaTokens.SingleAsync(token)).Value.Should().Be(initial.ToUnixTimeMilliseconds());
            (await context.DatasyncOperationsQueue.SingleAsync(token)).ItemId.Should().Be("queued");
            (await context.Movies.SingleAsync(x => x.Id == "pulled", token)).UpdatedAt.Should().Be(initial);

            ClientMovie pushed = new(TestCommon.TestData.Movies.BlackPanther)
            {
                Id = "queued", UpdatedAt = initial.AddMinutes(1), Version = "pushed-version"
            };
            ClientMovie pulled = new(TestCommon.TestData.Movies.BlackPanther)
            {
                Id = "pulled", UpdatedAt = latest, Version = "latest-version"
            };
            context.Handler.AddResponse(HttpStatusCode.Created, pushed);
            context.Handler.AddResponse(HttpStatusCode.OK, new Page<ClientMovie> { Items = [pulled] });

            PushResult push = await context.Movies.PushAsync(token);
            push.IsSuccessful.Should().BeTrue();
            push.CompletedOperations.Should().Be(1);
            (await context.DatasyncOperationsQueue.CountAsync(token)).Should().Be(0);
            using HttpRequestMessage post = context.Handler.Requests.Single();
            post.Method.Should().Be(HttpMethod.Post);
            post.RequestUri.AbsolutePath.Should().Be("/tables/movies");
            using JsonDocument payload = JsonDocument.Parse(await post.Content.ReadAsStringAsync(token));
            payload.RootElement.GetProperty("id").GetString().Should().Be("queued");
            (await context.Movies.AsNoTracking().SingleAsync(x => x.Id == "queued", token)).Version.Should().Be(pushed.Version);

            PullResult pull = await context.Movies.PullAsync(token);
            pull.IsSuccessful.Should().BeTrue();
            pull.Replacements.Should().Be(1);
            using HttpRequestMessage get = context.Handler.Requests[1];
            get.Method.Should().Be(HttpMethod.Get);
            Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query = QueryHelpers.ParseQuery(get.RequestUri.Query);
            query["$filter"].ToString().Should().Be("(updatedAt gt cast(2025-01-15T12:00:00.000Z,Edm.DateTimeOffset))");
            query["__includedeleted"].ToString().Should().Be("true");
            (await context.DatasyncDeltaTokens.AsNoTracking().SingleAsync(token)).Value.Should().Be(latest.ToUnixTimeMilliseconds());
            (await context.Movies.AsNoTracking().SingleAsync(x => x.Id == "pulled", token)).Version.Should().Be(pulled.Version);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
