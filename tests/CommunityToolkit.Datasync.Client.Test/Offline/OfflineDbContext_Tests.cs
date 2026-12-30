// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma warning disable IDE0305 // Simplify collection initialization

using CommunityToolkit.Datasync.Client.Offline;
using CommunityToolkit.Datasync.Client.Offline.Models;
using CommunityToolkit.Datasync.Client.Serialization;
using CommunityToolkit.Datasync.Client.Test.Helpers;
using CommunityToolkit.Datasync.Client.Test.Offline.Helpers;
using CommunityToolkit.Datasync.Client.Threading;
using CommunityToolkit.Datasync.TestCommon;
using CommunityToolkit.Datasync.TestCommon.Databases;
using CommunityToolkit.Datasync.TestCommon.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Reflection;

using TestData = CommunityToolkit.Datasync.TestCommon.TestData;

namespace CommunityToolkit.Datasync.Client.Test.Offline;

[ExcludeFromCodeCoverage]
[Collection("SynchronizedOfflineTests")]
public class OfflineDbContext_Tests : BaseTest
{
    private readonly TestDbContext context = CreateContext();

    #region Ctor
    [Fact]
    public void Default_Ctor_CreatesInternalApi()
    {
        this.context.QueueManager.Should().NotBeNull();
        this.context.DeltaTokenStore.Should().NotBeNull();
    }

    [Fact]
    public void Base_Ctor_CreatesInternalApi()
    {
        TestDbContext context = new();
        context.QueueManager.Should().NotBeNull();
        context.DeltaTokenStore.Should().NotBeNull();
    }
    #endregion

    #region BuildDatasyncOfflineOptions
    [Fact]
    public void BuildDatasyncOfflineOptions_ReturnsSameInstance()
    {
        int configured = 0;
        this.context.Configurator = _ => configured++;

        OfflineOptions first = this.context.BuildDatasyncOfflineOptions();
        OfflineOptions second = this.context.BuildDatasyncOfflineOptions();

        second.Should().BeSameAs(first);
        configured.Should().Be(1);
    }

    [Fact]
    public async Task BuildDatasyncOfflineOptions_ConcurrentCalls_BuildOnce()
    {
        int configured = 0;
        this.context.Configurator = _ => Interlocked.Increment(ref configured);

        OfflineOptions[] results = await Task.WhenAll(
            Enumerable.Range(0, 16).Select(_ => Task.Run(() => this.context.BuildDatasyncOfflineOptions())));

        results.Should().OnlyContain(o => ReferenceEquals(o, results[0]));
        configured.Should().Be(1);
    }
    #endregion

    #region PullAsync
    [Fact]
    public async Task PullAsync_List_Works_InitialSync()
    {
        Page<ClientMovie> page1 = CreatePage(5, 20, "$skip=5");
        Page<ClientMovie> page2 = CreatePage(5, 20, "$skip=10");
        Page<ClientMovie> page3 = CreatePage(5, 20, "$skip=15");
        Page<ClientMovie> page4 = CreatePage(5, 20);

        this.context.Handler.AddResponse(HttpStatusCode.OK, page1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page3);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page4);

        PullResult pullResult = await this.context.PullAsync([typeof(ClientMovie)], new PullOptions(), TestContext.Current.CancellationToken);

        pullResult.IsSuccessful.Should().BeTrue();
        pullResult.Additions.Should().Be(20);
        pullResult.Deletions.Should().Be(0);
        pullResult.Replacements.Should().Be(0);

        List<ClientMovie> expected = page1.Items.Concat(page2.Items).Concat(page3.Items).Concat(page4.Items).ToList();
        List<ClientMovie> actual = await this.context.Movies.ToListAsync(TestContext.Current.CancellationToken);

        actual.Should().BeEquivalentTo(expected);

        this.context.Handler.Requests.Should().HaveCount(4);
        this.context.Handler.Requests[0].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$orderby=updatedAt&$count=true");
        this.context.Handler.Requests[1].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=5");
        this.context.Handler.Requests[2].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=10");
        this.context.Handler.Requests[3].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=15");

        DatasyncDeltaToken token = this.context.DatasyncDeltaTokens.Find(["CommunityToolkit.Datasync.TestCommon.Databases.ClientMovie"]);
        token.Should().NotBeNull();
        token.Value.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task PullAsync_DbSet_Works_InitialSync()
    {
        Page<ClientMovie> page1 = CreatePage(5, 20, "$skip=5");
        Page<ClientMovie> page2 = CreatePage(5, 20, "$skip=10");
        Page<ClientMovie> page3 = CreatePage(5, 20, "$skip=15");
        Page<ClientMovie> page4 = CreatePage(5, 20);

        this.context.Handler.AddResponse(HttpStatusCode.OK, page1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page3);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page4);

        PullResult pullResult = await this.context.Movies.PullAsync(TestContext.Current.CancellationToken);

        pullResult.IsSuccessful.Should().BeTrue();
        pullResult.Additions.Should().Be(20);
        pullResult.Deletions.Should().Be(0);
        pullResult.Replacements.Should().Be(0);

        List<ClientMovie> expected = page1.Items.Concat(page2.Items).Concat(page3.Items).Concat(page4.Items).ToList();
        List<ClientMovie> actual = await this.context.Movies.ToListAsync(TestContext.Current.CancellationToken);

        actual.Should().BeEquivalentTo(expected);

        this.context.Handler.Requests.Should().HaveCount(4);
        this.context.Handler.Requests[0].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$orderby=updatedAt&$count=true");
        this.context.Handler.Requests[1].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=5");
        this.context.Handler.Requests[2].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=10");
        this.context.Handler.Requests[3].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=15");

        DatasyncDeltaToken token = this.context.DatasyncDeltaTokens.Find(["CommunityToolkit.Datasync.TestCommon.Databases.ClientMovie"]);
        token.Should().NotBeNull();
        token.Value.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task PullAsync_Configurator_Works_InitialSync_Ver1()
    {
        Page<ClientMovie> page1 = CreatePage(5, 20, "$skip=5");
        Page<ClientMovie> page2 = CreatePage(5, 20, "$skip=10");
        Page<ClientMovie> page3 = CreatePage(5, 20, "$skip=15");
        Page<ClientMovie> page4 = CreatePage(5, 20);

        this.context.Handler.AddResponse(HttpStatusCode.OK, page1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page3);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page4);

        PullResult pullResult = await this.context.PullAsync(cfg =>
        {
            cfg.SetParallelOperations(1);
            cfg.AddPullRequest<ClientMovie>(options =>
            {
                options.QueryId = "abc";
                options.Query.Where(x => x.Title.StartsWith("abc"));
            });
        }, TestContext.Current.CancellationToken);

        pullResult.IsSuccessful.Should().BeTrue();
        pullResult.Additions.Should().Be(20);
        pullResult.Deletions.Should().Be(0);
        pullResult.Replacements.Should().Be(0);

        List<ClientMovie> expected = page1.Items.Concat(page2.Items).Concat(page3.Items).Concat(page4.Items).ToList();
        List<ClientMovie> actual = await this.context.Movies.ToListAsync(TestContext.Current.CancellationToken);

        actual.Should().BeEquivalentTo(expected);

        this.context.Handler.Requests.Should().HaveCount(4);
        this.context.Handler.Requests[0].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$filter=startswith%28title%2C%27abc%27%29&$orderby=updatedAt&$count=true");
        this.context.Handler.Requests[1].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=5");
        this.context.Handler.Requests[2].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=10");
        this.context.Handler.Requests[3].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=15");

        DatasyncDeltaToken token = this.context.DatasyncDeltaTokens.Find(["q-CommunityToolkit.Datasync.TestCommon.Databases.ClientMovie-abc"]);
        token.Should().NotBeNull();
        token.Value.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task PullAsync_Configurator_Works_InitialSync_Ver2()
    {
        Page<ClientMovie> page1 = CreatePage(5, 20, "$skip=5");
        Page<ClientMovie> page2 = CreatePage(5, 20, "$skip=10");
        Page<ClientMovie> page3 = CreatePage(5, 20, "$skip=15");
        Page<ClientMovie> page4 = CreatePage(5, 20);

        this.context.Handler.AddResponse(HttpStatusCode.OK, page1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page3);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page4);

        PullResult pullResult = await this.context.PullAsync(cfg =>
        {
            cfg.SetParallelOperations(1);
            cfg.AddPullRequest<ClientMovie>(options =>
            {
                options.QueryId = string.Empty;
                options.Query.Where(x => x.Title.StartsWith("abc"));
            });
        }, TestContext.Current.CancellationToken);

        pullResult.IsSuccessful.Should().BeTrue();
        pullResult.Additions.Should().Be(20);
        pullResult.Deletions.Should().Be(0);
        pullResult.Replacements.Should().Be(0);

        List<ClientMovie> expected = page1.Items.Concat(page2.Items).Concat(page3.Items).Concat(page4.Items).ToList();
        List<ClientMovie> actual = await this.context.Movies.ToListAsync(TestContext.Current.CancellationToken);

        actual.Should().BeEquivalentTo(expected);

        this.context.Handler.Requests.Should().HaveCount(4);
        this.context.Handler.Requests[0].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$filter=startswith%28title%2C%27abc%27%29&$orderby=updatedAt&$count=true");
        this.context.Handler.Requests[1].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=5");
        this.context.Handler.Requests[2].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=10");
        this.context.Handler.Requests[3].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=15");

        DatasyncDeltaToken token = this.context.DatasyncDeltaTokens.Find(["q-CommunityToolkit.Datasync.TestCommon.Databases.ClientMovie-a87ec01f71a5577199797b433e3bcc6b"]);
        token.Should().NotBeNull();
        token.Value.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task PullAsync_Configurator_Works_InitialSync_Ver3()
    {
        Page<ClientMovie> page1 = CreatePage(5, 20, "$skip=5");
        Page<ClientMovie> page2 = CreatePage(5, 20, "$skip=10");
        Page<ClientMovie> page3 = CreatePage(5, 20, "$skip=15");
        Page<ClientMovie> page4 = CreatePage(5, 20);

        // Adjust the page 4 items to include a null updatedAt and an updatedAt in the past
        List<ClientMovie> page4Items = page4.Items.ToList();
        page4Items[0].UpdatedAt = null;
        page4Items[1].UpdatedAt = DateTimeOffset.Parse("1975-01-01T12:34:56.789Z");
        page4.Items = page4Items;

        this.context.Handler.AddResponse(HttpStatusCode.OK, page1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page3);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page4);

        PullResult pullResult = await this.context.PullAsync(cfg =>
        {
            cfg.SetParallelOperations(1);
            cfg.SaveAfterEveryServiceRequest(false);
            cfg.AddPullRequest<ClientMovie>(options =>
            {
                options.QueryId = string.Empty;
                options.Query.Where(x => x.Title.StartsWith("abc"));
            });
        }, TestContext.Current.CancellationToken);

        pullResult.IsSuccessful.Should().BeTrue();
        pullResult.Additions.Should().Be(20);
        pullResult.Deletions.Should().Be(0);
        pullResult.Replacements.Should().Be(0);

        List<ClientMovie> expected = page1.Items.Concat(page2.Items).Concat(page3.Items).Concat(page4.Items).ToList();
        List<ClientMovie> actual = await this.context.Movies.ToListAsync(TestContext.Current.CancellationToken);

        actual.Should().BeEquivalentTo(expected);

        this.context.Handler.Requests.Should().HaveCount(4);
        this.context.Handler.Requests[0].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$filter=startswith%28title%2C%27abc%27%29&$orderby=updatedAt&$count=true");
        this.context.Handler.Requests[1].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=5");
        this.context.Handler.Requests[2].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=10");
        this.context.Handler.Requests[3].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=15");

        DatasyncDeltaToken token = this.context.DatasyncDeltaTokens.Find(["q-CommunityToolkit.Datasync.TestCommon.Databases.ClientMovie-a87ec01f71a5577199797b433e3bcc6b"]);
        token.Should().NotBeNull();
        token.Value.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task PullAsync_Configurator_Works_InitialSync_Ver4()
    {
        Page<ClientMovie> page1 = CreatePage(5, 20, "$skip=5");
        Page<ClientMovie> page2 = CreatePage(5, 20, "$skip=10");
        Page<ClientMovie> page3 = CreatePage(5, 20, "$skip=15");
        Page<ClientMovie> page4 = CreatePage(5, 20);

        this.context.Handler.AddResponse(HttpStatusCode.OK, page1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page3);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page4);

        PullResult pullResult = await this.context.PullAsync(cfg =>
        {
            cfg.AddPullRequest<ClientMovie>();
        }, TestContext.Current.CancellationToken);

        pullResult.IsSuccessful.Should().BeTrue();
        pullResult.Additions.Should().Be(20);
        pullResult.Deletions.Should().Be(0);
        pullResult.Replacements.Should().Be(0);

        List<ClientMovie> expected = page1.Items.Concat(page2.Items).Concat(page3.Items).Concat(page4.Items).ToList();
        List<ClientMovie> actual = await this.context.Movies.ToListAsync(TestContext.Current.CancellationToken);

        actual.Should().BeEquivalentTo(expected);

        this.context.Handler.Requests.Should().HaveCount(4);
        this.context.Handler.Requests[0].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$orderby=updatedAt&$count=true");
        this.context.Handler.Requests[1].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=5");
        this.context.Handler.Requests[2].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=10");
        this.context.Handler.Requests[3].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=15");

        DatasyncDeltaToken token = this.context.DatasyncDeltaTokens.Find(["CommunityToolkit.Datasync.TestCommon.Databases.ClientMovie"]);
        token.Should().NotBeNull();
        token.Value.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task PullAsync_List_Works_FollowonSync()
    {
        Page<ClientMovie> page1 = CreatePage(5, 20, "$skip=5");
        Page<ClientMovie> page2 = CreatePage(5, 20, "$skip=10");
        Page<ClientMovie> page3 = CreatePage(5, 20, "$skip=15");
        Page<ClientMovie> page4 = CreatePage(5, 20);

        this.context.Handler.AddResponse(HttpStatusCode.OK, page1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page3);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page4);

        DatasyncDeltaToken token = new() { Id = typeof(ClientMovie).FullName!, Value = 1724444574291L };
        this.context.DatasyncDeltaTokens.Add(token);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        PullResult pullResult = await this.context.PullAsync([typeof(ClientMovie)], new PullOptions(), TestContext.Current.CancellationToken);

        pullResult.IsSuccessful.Should().BeTrue();
        pullResult.Additions.Should().Be(20);
        pullResult.Deletions.Should().Be(0);
        pullResult.Replacements.Should().Be(0);

        List<ClientMovie> expected = page1.Items.Concat(page2.Items).Concat(page3.Items).Concat(page4.Items).ToList();
        List<ClientMovie> actual = await this.context.Movies.ToListAsync(TestContext.Current.CancellationToken);

        actual.Should().BeEquivalentTo(expected);

        this.context.Handler.Requests.Should().HaveCount(4);
        this.context.Handler.Requests[0].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$filter=%28updatedAt gt cast%282024-08-23T20%3A22%3A54.291Z%2CEdm.DateTimeOffset%29%29&$orderby=updatedAt&$count=true&__includedeleted=true");
        this.context.Handler.Requests[1].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=5");
        this.context.Handler.Requests[2].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=10");
        this.context.Handler.Requests[3].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=15");
    }

    [Fact]
    public async Task PullAsync_List_Works_DoesntAddDeletions()
    {
        Page<ClientMovie> page1 = CreatePage(5, 20, "$skip=5");
        Page<ClientMovie> page2 = CreatePage(5, 20, "$skip=10");
        Page<ClientMovie> page3 = CreatePage(5, 20, "$skip=15");
        Page<ClientMovie> page4 = CreatePage(5, 20);

        // Modify the third element of page1 so it's deleted.
        List<ClientMovie> page1Items = page1.Items.ToList();
        page1Items[2].Deleted = true;
        page1.Items = page1Items;

        this.context.Handler.AddResponse(HttpStatusCode.OK, page1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page3);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page4);

        DatasyncDeltaToken token = new() { Id = typeof(ClientMovie).FullName!, Value = 1724444574291L };
        this.context.DatasyncDeltaTokens.Add(token);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        PullResult pullResult = await this.context.PullAsync([typeof(ClientMovie)], new PullOptions(), TestContext.Current.CancellationToken);

        pullResult.IsSuccessful.Should().BeTrue();
        pullResult.Additions.Should().Be(19);
        pullResult.Deletions.Should().Be(0);
        pullResult.Replacements.Should().Be(0);

        List<ClientMovie> expected = page1.Items.Concat(page2.Items).Concat(page3.Items).Concat(page4.Items).Where(x => !x.Deleted).ToList();
        List<ClientMovie> actual = await this.context.Movies.ToListAsync(TestContext.Current.CancellationToken);

        actual.Should().BeEquivalentTo(expected);

        this.context.Handler.Requests.Should().HaveCount(4);
        this.context.Handler.Requests[0].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$filter=%28updatedAt gt cast%282024-08-23T20%3A22%3A54.291Z%2CEdm.DateTimeOffset%29%29&$orderby=updatedAt&$count=true&__includedeleted=true");
        this.context.Handler.Requests[1].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=5");
        this.context.Handler.Requests[2].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=10");
        this.context.Handler.Requests[3].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=15");
    }

    [Fact]
    public async Task PullAsync_List_Works_DeletionsAndReplacements()
    {
        Page<ClientMovie> page1 = CreatePage(5, 20, "$skip=5");
        Page<ClientMovie> page2 = CreatePage(5, 20, "$skip=10");
        Page<ClientMovie> page3 = CreatePage(5, 20, "$skip=15");
        Page<ClientMovie> page4 = CreatePage(5, 20);

        List<ClientMovie> page1Items = page1.Items.ToList();

        // Add the third element of page1 to the database
        ClientMovie movie1 = page1Items[2].Clone();
        this.context.Movies.Add(movie1);

        // Add another element so it is replaced
        ClientMovie movie2 = page1Items[4].Clone();
        movie2.Title = "Foo";
        this.context.Movies.Add(movie2);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        // Modify the third element of page1 so it's deleted.
        page1Items[2].Deleted = true;
        page1.Items = page1Items;

        this.context.Handler.AddResponse(HttpStatusCode.OK, page1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page3);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page4);

        PullResult pullResult = await this.context.PullAsync([typeof(ClientMovie)], new PullOptions(), TestContext.Current.CancellationToken);

        pullResult.IsSuccessful.Should().BeTrue();
        pullResult.Additions.Should().Be(18);
        pullResult.Deletions.Should().Be(1);
        pullResult.Replacements.Should().Be(1);

        List<ClientMovie> expected = page1.Items.Concat(page2.Items).Concat(page3.Items).Concat(page4.Items).Where(x => !x.Deleted).ToList();
        List<ClientMovie> actual = await this.context.Movies.ToListAsync(TestContext.Current.CancellationToken);

        actual.Should().BeEquivalentTo(expected);

        this.context.Handler.Requests.Should().HaveCount(4);
        this.context.Handler.Requests[0].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$orderby=updatedAt&$count=true&__includedeleted=true");
        this.context.Handler.Requests[1].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=5");
        this.context.Handler.Requests[2].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=10");
        this.context.Handler.Requests[3].RequestUri.ToString().Should().Be("https://test.zumo.net/tables/movies?$skip=15");
    }

    [Fact]
    public async Task PullAsync_List_FailedRequest()
    {
        this.context.Handler.AddResponse(HttpStatusCode.BadRequest);

        PullResult pullResult = await this.context.PullAsync([typeof(ClientMovie)], new PullOptions(), TestContext.Current.CancellationToken);

        pullResult.IsSuccessful.Should().BeFalse();
        pullResult.FailedRequests.Should().HaveCount(1);
        KeyValuePair<Uri, ServiceResponse> kv = pullResult.FailedRequests.Single();
        kv.Key.Should().Be("https://test.zumo.net/tables/movies?$orderby=updatedAt&$count=true");
    }

    [Fact]
    public async Task PullAsync_List_NoRequests()
    {
        PullResult pullResult = await this.context.PullAsync((IEnumerable<Type>)[], new PullOptions(), TestContext.Current.CancellationToken);

        pullResult.IsSuccessful!.Should().BeTrue();
        pullResult.OperationCount.Should().Be(0);
    }

    [Fact]
    public async Task PullAsync_List_PendingRequests()
    {
        Page<ClientMovie> page1 = CreatePage(5, 20, "$skip=5");
        List<ClientMovie> page1Items = page1.Items.ToList();

        // Add the third element of page1 to the database
        ClientMovie movie1 = page1Items[2].Clone();
        this.context.Movies.Add(movie1);

        // Add another element so it is replaced
        ClientMovie movie2 = page1Items[4].Clone();
        movie2.Title = "Foo";
        this.context.Movies.Add(movie2);
        this.context.SaveChanges(); // This adds to the queue, so will generate the exception.

        Func<Task> act = async () => _  = await this.context.PullAsync([typeof(ClientMovie)], new PullOptions());
        await act.Should().ThrowAsync<DatasyncException>();
    }

    [Fact]
    public async Task PullAsync_Configurator_InvalidType_Ver1()
    {
        Func<Task> act = async () => _ = await this.context.PullAsync(cfg => cfg.AddPullRequest<Entity2>());
        await act.Should().ThrowAsync<DatasyncException>();
    }

    [Fact]
    public async Task PullAsync_Configurator_InvalidType_Ver2()
    {
        Func<Task> act = async () => _ = await this.context.PullAsync(cfg => cfg.AddPullRequest<Entity2>(opt => opt.QueryId = "x"));
        await act.Should().ThrowAsync<DatasyncException>();
    }
    #endregion

    #region PushAsync
    [Fact]
    public async Task PushAsync_BadPushOptions()
    {
        PushOptions options = new() { ParallelOperations = 0 };
        Type[] entityTypes = [typeof(ClientMovie)];

        Func<Task> act = async () => _ = await this.context.PushAsync(entityTypes, options);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task PushAsync_NoSynchronizableEntities(int nItems)
    {
        PushOptions options = new();
        List<Type> allowedTypes = [typeof(Entity1), typeof(Entity2), typeof(Entity4)];
        Type[] entityTypes = allowedTypes.Take(nItems).ToArray();

        PushResult result = await this.context.PushAsync(entityTypes, options, TestContext.Current.CancellationToken);
        result.CompletedOperations.Should().Be(0);
        result.FailedRequests.Count.Should().Be(0);
    }

    [Fact]
    public async Task PushAsync_NoOperations()
    {
        PushOptions options = new();
        Type[] entityTypes = [typeof(ClientMovie)];

        PushResult result = await this.context.PushAsync(entityTypes, options, TestContext.Current.CancellationToken);
        result.CompletedOperations.Should().Be(0);
        result.FailedRequests.Count.Should().Be(0);
    }

    [Fact]
    public async Task DbSet_PushAsync_NoOperations()
    {
        PushOptions options = new();

        PushResult result = await this.context.Movies.PushAsync(options, TestContext.Current.CancellationToken);
        result.CompletedOperations.Should().Be(0);
        result.FailedRequests.Count.Should().Be(0);
    }

    [Fact]
    public async Task PushAsync_Addition_Works()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string clientMovieJson = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges();

        ClientMovie responseMovie = new(TestData.Movies.BlackPanther) { Id = clientMovie.Id, UpdatedAt = DateTimeOffset.UtcNow, Version = Guid.NewGuid().ToString() };
        string expectedJson = DatasyncSerializer.Serialize(responseMovie);
        this.context.Handler.AddResponseContent(expectedJson, HttpStatusCode.Created);

        PushResult results = await this.context.PushAsync([typeof(ClientMovie)], new PushOptions(), TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeTrue();
        results.CompletedOperations.Should().Be(1);
        results.FailedRequests.Should().BeEmpty();

        this.context.DatasyncOperationsQueue.Should().BeEmpty();

        ClientMovie actualMovie = this.context.Movies.SingleOrDefault(x => x.Id == clientMovie.Id);
        actualMovie.UpdatedAt!.Should().BeCloseTo((DateTimeOffset)responseMovie.UpdatedAt, TimeSpan.FromMicroseconds(1000));
        actualMovie.Version.Should().Be(responseMovie.Version);
    }

    [Fact]
    public async Task DbSet_PushAsync_Addition_Works()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string clientMovieJson = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges();

        ClientMovie responseMovie = new(TestData.Movies.BlackPanther) { Id = clientMovie.Id, UpdatedAt = DateTimeOffset.UtcNow, Version = Guid.NewGuid().ToString() };
        string expectedJson = DatasyncSerializer.Serialize(responseMovie);
        this.context.Handler.AddResponseContent(expectedJson, HttpStatusCode.Created);

        PushResult results = await this.context.Movies.PushAsync(TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeTrue();
        results.CompletedOperations.Should().Be(1);
        results.FailedRequests.Should().BeEmpty();

        this.context.DatasyncOperationsQueue.Should().BeEmpty();

        ClientMovie actualMovie = this.context.Movies.SingleOrDefault(x => x.Id == clientMovie.Id);
        actualMovie.UpdatedAt!.Should().BeCloseTo((DateTimeOffset)responseMovie.UpdatedAt, TimeSpan.FromMicroseconds(1000));
        actualMovie.Version.Should().Be(responseMovie.Version);
    }

    [Fact]
    public async Task PushAsync_Addition_HttpError()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges();

        this.context.Handler.AddResponse(HttpStatusCode.InternalServerError);

        PushResult results = await this.context.PushAsync([typeof(ClientMovie)], new PushOptions(), TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeFalse();
        results.CompletedOperations.Should().Be(0);
        results.FailedRequests.Should().HaveCount(1);
        ServiceResponse result = results.FailedRequests.First().Value;
        result.StatusCode.Should().Be(500);
        result.HasContent.Should().BeFalse();

        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation op = this.context.DatasyncOperationsQueue.Single();
        op.HttpStatusCode.Should().Be(500);
        op.LastAttempt.Should().NotBeNull().And.BeOnOrAfter(StartTime);
    }

    [Fact]
    public async Task PushAsync_Addition_Conflict()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges();

        ClientMovie responseMovie = new(TestData.Movies.BlackPanther) { Id = clientMovie.Id, UpdatedAt = DateTimeOffset.UtcNow, Version = Guid.NewGuid().ToString() };
        string expectedJson = DatasyncSerializer.Serialize(responseMovie);
        this.context.Handler.AddResponseContent(expectedJson, HttpStatusCode.Conflict);

        PushResult results = await this.context.PushAsync([typeof(ClientMovie)], new PushOptions(), TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeFalse();
        results.CompletedOperations.Should().Be(0);
        results.FailedRequests.Should().HaveCount(1);
        ServiceResponse result = results.FailedRequests.First().Value;
        result.StatusCode.Should().Be(409);
        result.HasContent.Should().BeTrue();
        string content = new StreamReader(result.ContentStream).ReadToEnd();
        content.Should().Be(expectedJson);

        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation op = this.context.DatasyncOperationsQueue.Single();
        op.HttpStatusCode.Should().Be(409);
        op.LastAttempt.Should().NotBeNull().And.BeOnOrAfter(StartTime);
    }

    [Fact]
    public async Task PushAsync_Removal_Works()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        this.context.Movies.Remove(clientMovie);
        this.context.SaveChanges();
        this.context.Handler.AddResponse(HttpStatusCode.NoContent);

        PushResult results = await this.context.PushAsync([typeof(ClientMovie)], new PushOptions(), TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeTrue();
        results.CompletedOperations.Should().Be(1);
        results.FailedRequests.Should().BeEmpty();

        this.context.DatasyncOperationsQueue.Should().BeEmpty();
        this.context.Movies.Find(clientMovie.Id).Should().BeNull();
    }

    [Fact]
    public async Task DbSet_PushAsync_Removal_Works()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        this.context.Movies.Remove(clientMovie);
        this.context.SaveChanges();
        this.context.Handler.AddResponse(HttpStatusCode.NoContent);

        PushResult results = await this.context.Movies.PushAsync(TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeTrue();
        results.CompletedOperations.Should().Be(1);
        results.FailedRequests.Should().BeEmpty();

        this.context.DatasyncOperationsQueue.Should().BeEmpty();
        this.context.Movies.Find(clientMovie.Id).Should().BeNull();
    }

    [Fact]
    public async Task PushAsync_Removal_HttpError()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        this.context.Movies.Remove(clientMovie);
        this.context.SaveChanges();
        this.context.Handler.AddResponse(HttpStatusCode.InternalServerError);

        PushResult results = await this.context.PushAsync([typeof(ClientMovie)], new PushOptions(), TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeFalse();
        results.CompletedOperations.Should().Be(0);
        results.FailedRequests.Should().HaveCount(1);
        ServiceResponse result = results.FailedRequests.First().Value;
        result.StatusCode.Should().Be(500);
        result.HasContent.Should().BeFalse();

        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation op = this.context.DatasyncOperationsQueue.Single();
        op.HttpStatusCode.Should().Be(500);
        op.LastAttempt.Should().NotBeNull().And.BeOnOrAfter(StartTime);
    }

    [Fact]
    public async Task PushAsync_Removal_Conflict()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        this.context.Movies.Remove(clientMovie);
        this.context.SaveChanges();

        ClientMovie responseMovie = new(TestData.Movies.BlackPanther) { Id = clientMovie.Id, UpdatedAt = DateTimeOffset.UtcNow, Version = Guid.NewGuid().ToString() };
        string expectedJson = DatasyncSerializer.Serialize(responseMovie);
        this.context.Handler.AddResponseContent(expectedJson, HttpStatusCode.Conflict);

        PushResult results = await this.context.PushAsync([typeof(ClientMovie)], new PushOptions(), TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeFalse();
        results.CompletedOperations.Should().Be(0);
        results.FailedRequests.Should().HaveCount(1);
        ServiceResponse result = results.FailedRequests.First().Value;
        result.StatusCode.Should().Be(409);
        result.HasContent.Should().BeTrue();
        string content = new StreamReader(result.ContentStream).ReadToEnd();
        content.Should().Be(expectedJson);

        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation op = this.context.DatasyncOperationsQueue.Single();
        op.HttpStatusCode.Should().Be(409);
        op.LastAttempt.Should().NotBeNull().And.BeOnOrAfter(StartTime);
    }

    [Fact]
    public async Task PushAsync_Replacement_Works()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        clientMovie.Title = "Foo";
        this.context.Update(clientMovie);
        this.context.SaveChanges();

        ClientMovie responseMovie = new(TestData.Movies.BlackPanther) { Id = clientMovie.Id, UpdatedAt = DateTimeOffset.UtcNow, Version = Guid.NewGuid().ToString() };
        string expectedJson = DatasyncSerializer.Serialize(responseMovie);
        this.context.Handler.AddResponseContent(expectedJson, HttpStatusCode.OK);

        PushResult results = await this.context.PushAsync([typeof(ClientMovie)], new PushOptions(), TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeTrue();
        results.CompletedOperations.Should().Be(1);
        results.FailedRequests.Should().BeEmpty();

        this.context.DatasyncOperationsQueue.Should().BeEmpty();
    }

    [Fact]
    public async Task DbSet_PushAsync_Replacement_Works()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        clientMovie.Title = "Foo";
        this.context.Update(clientMovie);
        this.context.SaveChanges();

        ClientMovie responseMovie = new(TestData.Movies.BlackPanther) { Id = clientMovie.Id, UpdatedAt = DateTimeOffset.UtcNow, Version = Guid.NewGuid().ToString() };
        string expectedJson = DatasyncSerializer.Serialize(responseMovie);
        this.context.Handler.AddResponseContent(expectedJson, HttpStatusCode.OK);

        PushResult results = await this.context.Movies.PushAsync(TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeTrue();
        results.CompletedOperations.Should().Be(1);
        results.FailedRequests.Should().BeEmpty();

        this.context.DatasyncOperationsQueue.Should().BeEmpty();
    }

    [Fact]
    public async Task PushAsync_Replacement_HttpError()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        clientMovie.Title = "Foo";
        this.context.Update(clientMovie);
        this.context.SaveChanges();
        this.context.Handler.AddResponse(HttpStatusCode.InternalServerError);

        PushResult results = await this.context.PushAsync([typeof(ClientMovie)], new PushOptions(), TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeFalse();
        results.CompletedOperations.Should().Be(0);
        results.FailedRequests.Should().HaveCount(1);
        ServiceResponse result = results.FailedRequests.First().Value;
        result.StatusCode.Should().Be(500);
        result.HasContent.Should().BeFalse();

        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation op = this.context.DatasyncOperationsQueue.Single();
        op.HttpStatusCode.Should().Be(500);
        op.LastAttempt.Should().NotBeNull().And.BeOnOrAfter(StartTime);
    }

    [Fact]
    public async Task PushAsync_Replacement_Conflict()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        clientMovie.Title = "Foo";
        this.context.Update(clientMovie);
        this.context.SaveChanges();

        ClientMovie responseMovie = new(TestData.Movies.BlackPanther) { Id = clientMovie.Id, UpdatedAt = DateTimeOffset.UtcNow, Version = Guid.NewGuid().ToString() };
        string expectedJson = DatasyncSerializer.Serialize(responseMovie);
        this.context.Handler.AddResponseContent(expectedJson, HttpStatusCode.Conflict);

        PushResult results = await this.context.PushAsync([typeof(ClientMovie)], new PushOptions(), TestContext.Current.CancellationToken);
        results.IsSuccessful.Should().BeFalse();
        results.CompletedOperations.Should().Be(0);
        results.FailedRequests.Should().HaveCount(1);
        ServiceResponse result = results.FailedRequests.First().Value;
        result.StatusCode.Should().Be(409);
        result.HasContent.Should().BeTrue();
        string content = new StreamReader(result.ContentStream).ReadToEnd();
        content.Should().Be(expectedJson);

        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation op = this.context.DatasyncOperationsQueue.Single();
        op.HttpStatusCode.Should().Be(409);
        op.LastAttempt.Should().NotBeNull().And.BeOnOrAfter(StartTime);
    }
    #endregion

    #region SaveChanges
    [Fact]
    public void SaveChanges_Addition_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);

        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges();

        this.context.Movies.Should().HaveCount(1);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);

        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Add);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(0);
    }

    [Fact]
    public void SaveChanges_TwoAdds_AddsToQueue()
    {
        ClientMovie firstMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string firstMovieJson = DatasyncSerializer.Serialize(firstMovie);

        ClientMovie secondMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string secondMovieJson = DatasyncSerializer.Serialize(secondMovie);

        this.context.Movies.Add(firstMovie);
        this.context.Movies.Add(secondMovie);
        this.context.SaveChanges();

        this.context.Movies.Should().HaveCount(2);
        this.context.DatasyncOperationsQueue.Should().HaveCount(2);
        List<DatasyncOperation> operations = this.context.DatasyncOperationsQueue.ToList();

        DatasyncOperation operation1 = operations.Single(x => x.ItemId == firstMovie.Id);
        operation1.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation1.Id.Should().NotBeNullOrEmpty();
        operation1.Item.Should().Be(firstMovieJson);
        operation1.ItemId.Should().Be(firstMovie.Id);
        operation1.Kind.Should().Be(OperationKind.Add);
        operation1.State.Should().Be(OperationState.Pending);
        operation1.Sequence.Should().Be(1);
        operation1.Version.Should().Be(0);

        DatasyncOperation operation2 = operations.Single(x => x.ItemId == secondMovie.Id);
        operation2.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation2.Id.Should().NotBeNullOrEmpty();
        operation2.Item.Should().Be(secondMovieJson);
        operation2.ItemId.Should().Be(secondMovie.Id);
        operation2.Kind.Should().Be(OperationKind.Add);
        operation2.State.Should().Be(OperationState.Pending);
        operation2.Sequence.Should().Be(2);
        operation2.Version.Should().Be(0);
    }

    [Fact]
    public void SaveChanges_InvalidId_Throws()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = "###" };

        Action act = () =>
        {
            this.context.Movies.Add(clientMovie);
            this.context.SaveChanges();
        };

        act.Should().Throw<DatasyncException>();
    }

    [Fact]
    public void SaveChanges_AddThenDelete_NoQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges();

        this.context.Movies.Remove(clientMovie);
        this.context.SaveChanges();

        this.context.Movies.Should().HaveCount(0);
        this.context.DatasyncOperationsQueue.Should().HaveCount(0);
    }

    [Fact]
    public void SaveChanges_AddThenReplace_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges();

        clientMovie.Title = "Foo";
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Update(clientMovie);
        this.context.SaveChanges();

        this.context.Movies.Should().HaveCount(1);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);

        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Add);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(1);
    }

    [Fact]
    public void SaveChanges_Deletion_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        this.context.Movies.Remove(clientMovie);
        this.context.SaveChanges();

        this.context.Movies.Should().HaveCount(0);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);

        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Delete);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(0);
    }

    [Fact]
    public void SaveChanges_DeleteThenAdd_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        this.context.Movies.Remove(clientMovie);
        this.context.SaveChanges();

        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges();

        this.context.Movies.Should().HaveCount(1);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Replace);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(1);
    }

    [Fact]
    public void SaveChanges_DeleteThenDelete_Throws()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Add(clientMovie);

        DatasyncOperation badOperation = new()
        {
            EntityType = typeof(ClientMovie).FullName,
            Id = Guid.NewGuid().ToString("N"),
            Item = serializedEntity,
            ItemId = clientMovie.Id,
            EntityVersion = string.Empty,
            Kind = OperationKind.Delete,
            State = OperationState.Pending,
            Sequence = 1,
            Version = 0
        };
        this.context.DatasyncOperationsQueue.Add(badOperation);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        Action act = () =>
        {
            this.context.Movies.Remove(clientMovie);
            this.context.SaveChanges();
        };

        DatasyncQueueException ex = act.Should().Throw<DatasyncQueueException>().Subject.Single();
        ex.OriginalOperation?.Id.Should().Be(badOperation.Id);
        ex.UpdatedOperation.Should().NotBe(badOperation).And.NotBeNull();
    }

    [Fact]
    public void SaveChanges_Replacement_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        clientMovie.Title = "Replaced Title";
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Update(clientMovie);
        this.context.SaveChanges();

        this.context.Movies.Should().HaveCount(1);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Replace);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(0);
    }

    [Fact]
    public void SaveChanges_ReplaceThenDelete_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        clientMovie.Title = "Replaced Title";
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Update(clientMovie);
        this.context.SaveChanges();

        this.context.Movies.Remove(clientMovie);
        this.context.SaveChanges();

        this.context.Movies.Should().HaveCount(0);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Delete);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(1);
    }

    [Fact]
    public void SaveChanges_ReplaceThenReplace_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        this.context.SaveChanges(acceptAllChangesOnSuccess: true, addToQueue: false);

        clientMovie.Title = "Replaced Title";
        this.context.Movies.Update(clientMovie);
        this.context.SaveChanges();

        clientMovie.Title = "Foo";
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Update(clientMovie);
        this.context.SaveChanges();

        this.context.Movies.Should().HaveCount(1);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Replace);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(1);
    }
    #endregion

    #region SaveChangesAsync
    [Fact]
    public async Task SaveChangesAsync_Addition_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);

        this.context.Movies.Add(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Should().HaveCount(1);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Add);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(0);
    }

    [Fact]
    public async Task SaveChangesAsync_TwoAdds_AddsToQueue()
    {
        ClientMovie firstMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string firstMovieJson = DatasyncSerializer.Serialize(firstMovie);

        ClientMovie secondMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string secondMovieJson = DatasyncSerializer.Serialize(secondMovie);

        this.context.Movies.Add(firstMovie);
        this.context.Movies.Add(secondMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Should().HaveCount(2);
        this.context.DatasyncOperationsQueue.Should().HaveCount(2);
        List<DatasyncOperation> operations = this.context.DatasyncOperationsQueue.ToList();

        DatasyncOperation operation1 = operations.Single(x => x.ItemId == firstMovie.Id);
        operation1.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation1.Id.Should().NotBeNullOrEmpty();
        operation1.Item.Should().Be(firstMovieJson);
        operation1.ItemId.Should().Be(firstMovie.Id);
        operation1.Kind.Should().Be(OperationKind.Add);
        operation1.State.Should().Be(OperationState.Pending);
        operation1.Sequence.Should().Be(1);
        operation1.Version.Should().Be(0);

        DatasyncOperation operation2 = operations.Single(x => x.ItemId == secondMovie.Id);
        operation2.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation2.Id.Should().NotBeNullOrEmpty();
        operation2.Item.Should().Be(secondMovieJson);
        operation2.ItemId.Should().Be(secondMovie.Id);
        operation2.Kind.Should().Be(OperationKind.Add);
        operation2.State.Should().Be(OperationState.Pending);
        operation2.Sequence.Should().Be(2);
        operation2.Version.Should().Be(0);
    }

    [Fact]
    public async Task SaveChangesAsync_InvalidId_Throws()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = "###" };

        Func<Task> act = async () =>
        {
            this.context.Movies.Add(clientMovie);
            await this.context.SaveChangesAsync();
        };

        await act.Should().ThrowAsync<DatasyncException>();
    }

    [Fact]
    public async Task SaveChangesAsync_AddThenDelete_NoQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Remove(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Should().HaveCount(0);
        this.context.DatasyncOperationsQueue.Should().HaveCount(0);
    }

    [Fact]
    public async Task SaveChangesAsync_AddThenReplace_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        clientMovie.Title = "Foo";
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Update(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Should().HaveCount(1);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Add);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(1);
    }

    [Fact]
    public async Task SaveChangesAsync_Deletion_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Add(clientMovie);
        await this.context.SaveChangesAsync(acceptAllChangesOnSuccess: true, addToQueue: false, TestContext.Current.CancellationToken);

        this.context.Movies.Remove(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Should().HaveCount(0);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Delete);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(0);
    }

    [Fact]
    public async Task SaveChangesAsync_DeleteThenAdd_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Add(clientMovie);
        await this.context.SaveChangesAsync(acceptAllChangesOnSuccess: true, addToQueue: false, TestContext.Current.CancellationToken);

        this.context.Movies.Remove(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Add(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Should().HaveCount(1);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Replace);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(1);
    }

    [Fact]
    public async Task SaveChangesAsync_DeleteThenDelete_Throws()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Add(clientMovie);

        DatasyncOperation badOperation = new()
        {
            EntityType = typeof(ClientMovie).FullName,
            Id = Guid.NewGuid().ToString("N"),
            Item = serializedEntity,
            ItemId = clientMovie.Id,
            EntityVersion = string.Empty,
            Kind = OperationKind.Delete,
            State = OperationState.Pending,
            Sequence = 1,
            Version = 0
        };

        this.context.DatasyncOperationsQueue.Add(badOperation);
        await this.context.SaveChangesAsync(acceptAllChangesOnSuccess: true, addToQueue: false, TestContext.Current.CancellationToken);

        Func<Task> act = async () =>
        {
            this.context.Movies.Remove(clientMovie);
            await this.context.SaveChangesAsync();
        };

        DatasyncQueueException ex = (await act.Should().ThrowAsync<DatasyncQueueException>()).Subject.Single();
        ex.OriginalOperation?.Id.Should().Be(badOperation.Id);
        ex.UpdatedOperation.Should().NotBe(badOperation).And.NotBeNull();
    }

    [Fact]
    public async Task SaveChangesAsync_Replacement_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        await this.context.SaveChangesAsync(acceptAllChangesOnSuccess: true, addToQueue: false, TestContext.Current.CancellationToken);

        clientMovie.Title = "Replaced Title";
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Update(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Should().HaveCount(1);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Replace);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(0);
    }

    [Fact]
    public async Task SaveChangesAsync_ReplaceThenDelete_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        await this.context.SaveChangesAsync(acceptAllChangesOnSuccess: true, addToQueue: false, TestContext.Current.CancellationToken);

        clientMovie.Title = "Replaced Title";
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Update(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Remove(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Should().HaveCount(0);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Delete);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(1);
    }

    [Fact]
    public async Task SaveChangesAsync_ReplaceThenReplace_AddsToQueue()
    {
        ClientMovie clientMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(clientMovie);
        await this.context.SaveChangesAsync(acceptAllChangesOnSuccess: true, addToQueue: false, TestContext.Current.CancellationToken);

        clientMovie.Title = "Replaced Title";
        this.context.Movies.Update(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        clientMovie.Title = "Foo";
        string serializedEntity = DatasyncSerializer.Serialize(clientMovie);
        this.context.Movies.Update(clientMovie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Movies.Should().HaveCount(1);
        this.context.DatasyncOperationsQueue.Should().HaveCount(1);
        DatasyncOperation operation = this.context.DatasyncOperationsQueue.SingleOrDefault();
        operation.EntityType.Should().Be(typeof(ClientMovie).FullName);
        operation.Id.Should().NotBeNullOrEmpty();
        operation.Item.Should().Be(serializedEntity);
        operation.ItemId.Should().Be(clientMovie.Id);
        operation.Kind.Should().Be(OperationKind.Replace);
        operation.State.Should().Be(OperationState.Pending);
        operation.Sequence.Should().Be(1);
        operation.Version.Should().Be(1);
    }
    #endregion

    #region IDisposable
    [Fact]
    public void Dispose_Works()
    {
        this.context.Dispose();
        this.context.Dispose();
        this.context._disposedValue.Should().BeTrue();

        Action act = () => this.context.CheckDisposed();
        act.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void Dispose_bool_Works()
    {
        this.context.TestDispose(false); // Doesn't dispose the underlying thing
        this.context._disposedValue.Should().BeTrue();

        Action act = () => this.context.CheckDisposed();
        act.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void CheckDisposed_Works()
    {
        Action act = () => this.context.CheckDisposed();
        act.Should().NotThrow();
    }
    #endregion

    #region DbSet<T>.PullAsync
    [Fact]
    public async Task DbSet_PullAsync_Throws_OnNonOfflineDbContext()
    {
        NotOfflineDbContext context = NotOfflineDbContext.CreateContext();
        Func<Task> act = async () => await context.Movies.PullAsync();
        await act.Should().ThrowAsync<DatasyncException>();
    }
    #endregion

    #region DbSet<T>.PushAsync
    [Fact]
    public async Task DbSet_PushAsync_Throws_OnNonOfflineDbContext()
    {
        NotOfflineDbContext context = NotOfflineDbContext.CreateContext();
        Func<Task> act = async () => await context.Movies.PushAsync();
        await act.Should().ThrowAsync<DatasyncException>();
    }
    #endregion

    #region SynchronizationProgress
    [Fact]
    public async Task SynchronizationProgress_Event_Works()
    {
        Page<ClientMovie> page1 = CreatePage(5, 20, "$skip=5");
        Page<ClientMovie> page2 = CreatePage(5, 20, "$skip=10");
        Page<ClientMovie> page3 = CreatePage(5, 20, "$skip=15");
        Page<ClientMovie> page4 = CreatePage(5, 20);

        this.context.Handler.AddResponse(HttpStatusCode.OK, page1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page3);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page4);

        bool eventFiredForFetch = false;
        bool eventFiredForCommit = false;
        bool eventFiredForStart = false;
        bool eventFiredForEnd = false;
        long currentItemsFetched = 0;
        long currentItemsCommited = 0;

        this.context.SynchronizationProgress += (sender, args) =>
        {
            sender.Should().Be(this.context);
            args.EntityType.Should().Be<ClientMovie>();
            args.QueryId.Should().Be("CommunityToolkit.Datasync.TestCommon.Databases.ClientMovie");
            args.Exception.Should().BeNull();   // We don't test exceptions here, so should always be null.
            args.ServiceResponse.Should().BeNull();
            switch (args.EventType)
            {
                case SynchronizationEventType.ItemsFetched:
                    currentItemsFetched += 5;
                    args.ItemsProcessed.Should().Be(currentItemsFetched);
                    args.ItemsTotal.Should().Be(20);
                    eventFiredForFetch = true;
                    break;
                case SynchronizationEventType.ItemsCommitted:
                    currentItemsCommited += 5;
                    args.ItemsProcessed.Should().Be(currentItemsCommited);
                    args.ItemsTotal.Should().Be(20);
                    eventFiredForCommit = true;
                    break;
                case SynchronizationEventType.PullStarted:
                    eventFiredForStart.Should().BeFalse("PullStarted event should only fire once");
                    eventFiredForStart = true;
                    break;
                case SynchronizationEventType.PullEnded:
                    eventFiredForEnd.Should().BeFalse("PullEnded event should only fire once");
                    eventFiredForEnd = true;
                    args.ItemsProcessed.Should().Be(20);
                    args.ItemsTotal.Should().Be(20);
                    break;
                default:
                    Assert.Fail($"Invalid event type: {args.EventType}");
                    break;
            }
        };

        await this.context.Movies.PullAsync(TestContext.Current.CancellationToken);

        eventFiredForStart.Should().BeTrue();
        eventFiredForFetch.Should().BeTrue();
        eventFiredForCommit.Should().BeTrue();
        eventFiredForEnd.Should().BeTrue();
        currentItemsFetched.Should().Be(20);
        currentItemsCommited.Should().Be(20);
    }

    [Fact]
    public async Task PullAsync_List_FailedRequest_SynchronizationEventWorks()
    {
        this.context.Handler.AddResponse(HttpStatusCode.BadRequest);

        bool eventFiredForStart = false;
        bool eventFiredForEnd = false;

        this.context.SynchronizationProgress += (sender, args) =>
        {
            sender.Should().Be(this.context);
            args.EntityType.Should().Be<ClientMovie>();
            args.QueryId.Should().Be("CommunityToolkit.Datasync.TestCommon.Databases.ClientMovie");
            switch (args.EventType)
            {
                case SynchronizationEventType.PullStarted:
                    eventFiredForStart.Should().BeFalse("PullStarted event should only fire once");
                    eventFiredForStart = true;
                    args.Exception.Should().BeNull();
                    args.ServiceResponse.Should().BeNull();
                    break;
                case SynchronizationEventType.PullEnded:
                    eventFiredForEnd.Should().BeFalse("PullEnded event should only fire once");
                    eventFiredForEnd = true;
                    args.Exception.Should().NotBeNull();
                    args.Exception.Should().BeOfType<Client.Exceptions.DatasyncPullException>();
                    args.ServiceResponse.Should().NotBeNull();
                    args.ServiceResponse.StatusCode.Should().Be(400);
                    break;
                default:
                    Assert.Fail($"Unexpected event type: {args.EventType}");
                    break;
            }
        };

        PullResult pullResult = await this.context.PullAsync([typeof(ClientMovie)], new PullOptions(), TestContext.Current.CancellationToken);

        eventFiredForStart.Should().BeTrue();
        eventFiredForEnd.Should().BeTrue();
    }

    [Fact]
    public async Task SynchronizationProgress_Event_Works_For_Push()
    {
        // Add movies for testing
        (MovieBase movie, string id)[] newMovies =
            [
                (TestData.Movies.BlackPanther,Guid.NewGuid().ToString("N")),
                (TestData.Movies.Dune,Guid.NewGuid().ToString("N")),
                (TestData.Movies.DrNo ,Guid.NewGuid().ToString("N")),
            ];

        foreach ((MovieBase movie, string id) in newMovies)
        {
            this.context.Movies.Add(new(movie) { Id = id });
            ClientMovie responseMovie = new(movie) { Id = id, UpdatedAt = DateTimeOffset.UtcNow, Version = Guid.NewGuid().ToString() };
            this.context.Handler.AddResponseContent(DatasyncSerializer.Serialize(responseMovie), HttpStatusCode.Created);
            this.context.SaveChanges();
        }

        bool eventFiredForItem = false;
        bool eventFiredForStart = false;
        bool eventFiredForEnd = false;
        int[] itemsProcessedReported = new int[newMovies.Length];    // Due to multithreading, we can't guarantee the order of items processed. So register arrival of each separately.

        this.context.SynchronizationProgress += (sender, args) =>
        {
            sender.Should().Be(this.context);
            args.Exception.Should().BeNull();
            args.ServiceResponse.Should().BeNull();
            args.ItemsTotal.Should().Be(newMovies.Length);
            switch (args.EventType)
            {
                case SynchronizationEventType.PushItem:
                    args.ItemsTotal.Should().Be(newMovies.Length);
                    args.ItemsProcessed.Should().BeInRange(1,newMovies.Length);
                    int prevProcessed = Interlocked.Exchange(ref itemsProcessedReported[args.ItemsProcessed-1], 1);
                    prevProcessed.Should().Be(0, "Each item should only be reported once");
                    args.PushOperation.Should().NotBeNull();
                    args.PushOperation.ItemId.Should().Be(newMovies[args.ItemsProcessed - 1].id);
                    eventFiredForItem = true;
                    break;
                case SynchronizationEventType.PushStarted:
                    eventFiredForStart.Should().BeFalse("PushStarted event should only fire once");
                    eventFiredForStart = true;
                    break;
                case SynchronizationEventType.PushEnded:
                    eventFiredForEnd.Should().BeFalse("PushEnded event should only fire once");
                    eventFiredForEnd = true;
                    args.ItemsProcessed.Should().Be(newMovies.Length);
                    itemsProcessedReported.Should().OnlyContain(x => x == 1, "All items should be reported as processed");
                    args.PushOperation.Should().BeNull();
                    break;
                default:
                    Assert.Fail($"Invalid event type: {args.EventType}");
                    break;
            }
        };

        PushResult results = await this.context.Movies.PushAsync(TestContext.Current.CancellationToken);

        eventFiredForStart.Should().BeTrue();
        eventFiredForItem.Should().BeTrue();
        eventFiredForEnd.Should().BeTrue();
    }

    #endregion

    #region DiscardOperationsAsync
    [Fact]
    public async Task DiscardOperationsAsync_NullPredicate_Throws()
    {
        Func<Task> act = async () => _ = await this.context.DiscardOperationsAsync(null!, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task DiscardOperationsAsync_DisposedContext_Throws()
    {
        this.context.Dispose();
        Func<Task> act = async () => _ = await this.context.DiscardOperationsAsync(o => true, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task DiscardOperationsAsync_ById_RemovesOnlyMatching_LeavesLocalEntity()
    {
        ClientMovie movie1 = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        ClientMovie movie2 = new(TestData.Movies.Dune) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.AddRange(movie1, movie2);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        DatasyncOperation targetOp = await this.context.DatasyncOperationsQueue.SingleAsync(o => o.ItemId == movie1.Id, TestContext.Current.CancellationToken);

        int removed = await this.context.DiscardOperationsAsync(o => o.Id == targetOp.Id, TestContext.Current.CancellationToken);

        removed.Should().Be(1);
        this.context.DatasyncOperationsQueue.AsNoTracking().Should().ContainSingle(o => o.ItemId == movie2.Id);
        (await this.context.Movies.AsNoTracking().SingleOrDefaultAsync(m => m.Id == movie1.Id, TestContext.Current.CancellationToken)).Should().NotBeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task DiscardOperationsAsync_AfterRejectedPush_UnblocksPull(HttpStatusCode statusCode)
    {
        ClientMovie movie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(movie);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        this.context.Handler.AddResponse(statusCode);
        PushResult pushResult = await this.context.Movies.PushAsync(TestContext.Current.CancellationToken);
        pushResult.IsSuccessful.Should().BeFalse();
        pushResult.FailedRequests.Should().ContainSingle();
        string failedOperationId = pushResult.FailedRequests.Keys.Single();

        // While the failed operation remains queued, PullAsync refuses to run.
        Func<Task> blockedPull = async () => _ = await this.context.Movies.PullAsync(TestContext.Current.CancellationToken);
        await blockedPull.Should().ThrowAsync<DatasyncException>();

        int discarded = await this.context.DiscardOperationsAsync(o => o.Id == failedOperationId, TestContext.Current.CancellationToken);
        discarded.Should().Be(1);
        this.context.DatasyncOperationsQueue.AsNoTracking().Should().BeEmpty();
        (await this.context.Movies.AsNoTracking().SingleOrDefaultAsync(m => m.Id == movie.Id, TestContext.Current.CancellationToken)).Should().NotBeNull();

        // Now PullAsync succeeds.
        Page<ClientMovie> page = CreatePage(2, 2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page);
        PullResult pullResult = await this.context.Movies.PullAsync(TestContext.Current.CancellationToken);
        pullResult.IsSuccessful.Should().BeTrue();
        pullResult.Additions.Should().Be(2);
    }

    [Fact]
    public async Task DiscardOperationsAsync_SerializesWithInFlightPush()
    {
        await using SqliteConnection connection = CreateAndOpenConnection();
        TaskCompletionSource requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource allowResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);

        ClientMovie movie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        ClientMovie responseMovie = new(TestData.Movies.BlackPanther) { Id = movie.Id, UpdatedAt = DateTimeOffset.UtcNow, Version = Guid.NewGuid().ToString() };

        await using TestDbContext pushContext = CreateContext(connection);
        pushContext.Configurator = optionsBuilder =>
        {
            GatedHandler gatedHandler = new(requestStarted, allowResponse, () => GetResponse(DatasyncSerializer.Serialize(responseMovie), HttpStatusCode.Created));
            HttpClient httpClient = new(gatedHandler) { BaseAddress = new Uri("https://test.zumo.net") };
            optionsBuilder.UseHttpClient(httpClient);
        };

        pushContext.Movies.Add(movie);
        await pushContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        Task<PushResult> pushTask = pushContext.Movies.PushAsync(TestContext.Current.CancellationToken);
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Start DiscardOperationsAsync on a second context while push is holding the synchronization lock.
        await using TestDbContext discardContext = CreateContext(connection);
        Task<int> discardTask = discardContext.DiscardOperationsAsync(o => o.ItemId == movie.Id, TestContext.Current.CancellationToken);

        Task winner = await Task.WhenAny(discardTask, Task.Delay(100, TestContext.Current.CancellationToken));
        winner.Should().NotBeSameAs(discardTask);

        // Release the in-flight push; push completes and removes the operation, then discard runs and finds 0 left.
        allowResponse.SetResult();
        PushResult pushResult = await pushTask;
        pushResult.IsSuccessful.Should().BeTrue();
        pushResult.CompletedOperations.Should().Be(1);

        int discarded = await discardTask;
        discarded.Should().Be(0);
    }
    #endregion

    #region ResetDeltaTokenAsync
    [Fact]
    public async Task ResetDeltaTokenAsync_Untyped_DisposedContext_Throws()
    {
        this.context.Dispose();
        Func<Task> act = async () => await this.context.ResetDeltaTokenAsync("abc", TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Theory]
    [MemberData(nameof(ClientTestData.InvalidIds), MemberType = typeof(ClientTestData))]
    public async Task ResetDeltaTokenAsync_Untyped_InvalidQueryId_Throws(string queryId)
    {
        Func<Task> act = async () => await this.context.ResetDeltaTokenAsync(queryId, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ResetDeltaTokenAsync_Untyped_MissingToken_IsNoop()
    {
        Func<Task> act = async () => await this.context.ResetDeltaTokenAsync("non-existent-token", TestContext.Current.CancellationToken);
        await act.Should().NotThrowAsync();
        this.context.DatasyncDeltaTokens.AsNoTracking().Should().BeEmpty();
    }

    [Fact]
    public async Task ResetDeltaTokenAsync_Untyped_RemovesToken_AndTriggersFullPull()
    {
        string tokenId = typeof(ClientMovie).FullName!;
        DatasyncDeltaToken token = new() { Id = tokenId, Value = 1724444574291L };
        this.context.DatasyncDeltaTokens.Add(token);
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Stage an unrelated unsaved change to ensure ResetDeltaTokenAsync leaves it untouched.
        ClientMovie unsavedMovie = new(TestData.Movies.BlackPanther) { Id = Guid.NewGuid().ToString("N") };
        this.context.Movies.Add(unsavedMovie);

        await this.context.ResetDeltaTokenAsync(tokenId, TestContext.Current.CancellationToken);

        this.context.Entry(token).State.Should().Be(EntityState.Detached);
        (await this.context.DatasyncDeltaTokens.FindAsync([tokenId], TestContext.Current.CancellationToken)).Should().BeNull();
        this.context.Entry(unsavedMovie).State.Should().Be(EntityState.Added);

        // Remove the unsaved change before pulling so the pull isn't blocked by a queued add.
        this.context.Entry(unsavedMovie).State = EntityState.Detached;

        Page<ClientMovie> page = CreatePage(2, 2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, page);
        PullResult pullResult = await this.context.Movies.PullAsync(TestContext.Current.CancellationToken);

        pullResult.IsSuccessful.Should().BeTrue();
        this.context.Handler.Requests.Should().ContainSingle();
        this.context.Handler.Requests[0].RequestUri!.ToString().Should().Be("https://test.zumo.net/tables/movies?$orderby=updatedAt&$count=true");
    }

    [Fact]
    public async Task ResetDeltaTokenAsync_Typed_DisposedContext_Throws()
    {
        this.context.Dispose();
        Func<Task> act = async () => await this.context.ResetDeltaTokenAsync<ClientMovie>(cancellationToken: TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task ResetDeltaTokenAsync_Typed_NonSynchronizableEntity_Throws()
    {
        Func<Task> act1 = async () => await this.context.ResetDeltaTokenAsync<Entity1>(cancellationToken: TestContext.Current.CancellationToken);
        Func<Task> act2 = async () => await this.context.ResetDeltaTokenAsync<Entity2>("abc", TestContext.Current.CancellationToken);

        await act1.Should().ThrowAsync<DatasyncException>();
        await act2.Should().ThrowAsync<DatasyncException>();
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("###")]
    [InlineData("bad query id")]
    public async Task ResetDeltaTokenAsync_Typed_InvalidQueryId_Throws(string queryId)
    {
        Func<Task> act = async () => await this.context.ResetDeltaTokenAsync<ClientMovie>(queryId, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ResetDeltaTokenAsync_Typed_DefaultUnfilteredQuery_RemovesToken_AndTriggersFullPull()
    {
        Page<ClientMovie> initialPage = CreatePage(2, 2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, initialPage);
        PullResult firstPull = await this.context.Movies.PullAsync(TestContext.Current.CancellationToken);
        firstPull.IsSuccessful.Should().BeTrue();

        this.context.DatasyncDeltaTokens.AsNoTracking().Should().ContainSingle(t => t.Id == typeof(ClientMovie).FullName);

        await this.context.ResetDeltaTokenAsync<ClientMovie>(cancellationToken: TestContext.Current.CancellationToken);

        this.context.DatasyncDeltaTokens.AsNoTracking().Should().BeEmpty();
        this.context.Movies.AsNoTracking().Should().HaveCount(2);

        Page<ClientMovie> secondPage = CreatePage(1, 1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, secondPage);
        PullResult secondPull = await this.context.Movies.PullAsync(TestContext.Current.CancellationToken);
        secondPull.IsSuccessful.Should().BeTrue();

        // No updatedAt gt filter on the second pull (local entities still exist so __includedeleted=true is expected).
        this.context.Handler.Requests[1].RequestUri!.ToString().Should().Be("https://test.zumo.net/tables/movies?$orderby=updatedAt&$count=true&__includedeleted=true");
    }

    [Fact]
    public async Task ResetDeltaTokenAsync_Typed_DefaultConfiguredQuery_RemovesHashedToken()
    {
        this.context.Configurator = optionsBuilder =>
        {
            optionsBuilder.Entity<ClientMovie>(cfg =>
            {
                cfg.Query.Where(x => x.Title.StartsWith("abc"));
            });
        };

        Page<ClientMovie> initialPage = CreatePage(2, 2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, initialPage);
        PullResult firstPull = await this.context.Movies.PullAsync(TestContext.Current.CancellationToken);
        firstPull.IsSuccessful.Should().BeTrue();

        this.context.DatasyncDeltaTokens.AsNoTracking().Should().ContainSingle(t => t.Id.StartsWith($"q-{typeof(ClientMovie).FullName}-"));

        await this.context.ResetDeltaTokenAsync<ClientMovie>(cancellationToken: TestContext.Current.CancellationToken);

        this.context.DatasyncDeltaTokens.AsNoTracking().Should().BeEmpty();
    }

    [Fact]
    public async Task ResetDeltaTokenAsync_Typed_NamedQuery_RemovesOnlyNamedToken_AndTriggersFullPull()
    {
        Page<ClientMovie> defaultPage = CreatePage(2, 2);
        Page<ClientMovie> namedPage = CreatePage(2, 2);
        this.context.Handler.AddResponse(HttpStatusCode.OK, defaultPage);
        this.context.Handler.AddResponse(HttpStatusCode.OK, namedPage);

        _ = await this.context.Movies.PullAsync(TestContext.Current.CancellationToken);
        _ = await this.context.PullAsync(cfg =>
        {
            cfg.AddPullRequest<ClientMovie>(options =>
            {
                options.QueryId = "_abc";
                options.Query.Where(x => x.Title.StartsWith("abc"));
            });
        }, TestContext.Current.CancellationToken);

        string defaultTokenId = typeof(ClientMovie).FullName!;
        string namedTokenId = $"q-{typeof(ClientMovie).FullName}-_abc";
        this.context.DatasyncDeltaTokens.AsNoTracking().Select(t => t.Id).Should().BeEquivalentTo([defaultTokenId, namedTokenId]);

        await this.context.ResetDeltaTokenAsync<ClientMovie>("_abc", TestContext.Current.CancellationToken);

        this.context.DatasyncDeltaTokens.AsNoTracking().Should().ContainSingle(t => t.Id == defaultTokenId);

        Page<ClientMovie> refreshedNamedPage = CreatePage(1, 1);
        this.context.Handler.AddResponse(HttpStatusCode.OK, refreshedNamedPage);
        PullResult secondNamedPull = await this.context.PullAsync(cfg =>
        {
            cfg.AddPullRequest<ClientMovie>(options =>
            {
                options.QueryId = "_abc";
                options.Query.Where(x => x.Title.StartsWith("abc"));
            });
        }, TestContext.Current.CancellationToken);

        secondNamedPull.IsSuccessful.Should().BeTrue();
        this.context.Handler.Requests[2].RequestUri!.ToString().Should().Be("https://test.zumo.net/tables/movies?$filter=startswith%28title%2C%27abc%27%29&$orderby=updatedAt&$count=true&__includedeleted=true");
    }

    [Fact]
    public async Task ResetDeltaTokenAsync_WaitsForSynchronizationLock()
    {
        string tokenId = typeof(ClientMovie).FullName!;
        this.context.DatasyncDeltaTokens.Add(new DatasyncDeltaToken() { Id = tokenId, Value = 1724444574291L });
        await this.context.SaveChangesAsync(TestContext.Current.CancellationToken);

        IDisposable heldLock = await LockManager.AcquireSynchronizationLockAsync(TestContext.Current.CancellationToken);
        Task resetTask;
        try
        {
            resetTask = this.context.ResetDeltaTokenAsync<ClientMovie>(cancellationToken: TestContext.Current.CancellationToken);
            Task completed = await Task.WhenAny(resetTask, Task.Delay(100, TestContext.Current.CancellationToken));
            completed.Should().NotBeSameAs(resetTask);
        }
        finally
        {
            heldLock.Dispose();
        }

        await resetTask;
        this.context.DatasyncDeltaTokens.AsNoTracking().Should().BeEmpty();
    }
    #endregion

    #region Recovery after a failed page
    [Theory, CombinatorialData]
    public async Task PullAsync_WhenPageFailsLocally_NextPullGetsMissingRows(bool savePerPage, bool hasToken)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        ClientMovie first = CreateMovie("first", time.AddMilliseconds(-5));
        ClientMovie sameTime = CreateMovie("same-time", time);
        ClientMovie updated = CreateMovie("existing", time, "after");
        ClientMovie bad = CreateMovie("bad", time);
        ClientMovie last = CreateMovie("last", time.AddMilliseconds(5));

        await using TestDbContext pullContext = CreateContext(o => o.AddInterceptors(new FailOnceInterceptor("bad")));
        pullContext.Movies.Add(CreateMovie("existing", time.AddDays(-2), "before"));
        if (hasToken)
        {
            pullContext.DatasyncDeltaTokens.Add(new DatasyncDeltaToken() { Id = typeof(ClientMovie).FullName!, Value = time.AddDays(-1).ToUnixTimeMilliseconds() });
        }

        await pullContext.SaveChangesAsync(true, false, TestContext.Current.CancellationToken);

        List<string> pullQueries = [];
        UseRoutes(pullContext, query =>
        {
            switch (query)
            {
                case "$skip=2":
                    return CreateResponse([updated, bad], "$skip=4");
                case "$skip=4":
                    return CreateResponse([last]);
                default:
                    pullQueries.Add(query);
                    return pullQueries.Count == 1 ? CreateResponse([first, sameTime], "$skip=2") : CreateResponse([sameTime, updated, bad, last]);
            }
        });
        PullOptions options = new() { SaveAfterEveryServiceRequest = savePerPage };

        PullResult firstPull = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        firstPull.IsSuccessful.Should().BeFalse();
        firstPull.LocalExceptions.Should().ContainKey("bad");
        firstPull.Additions.Should().Be(2);
        firstPull.Deletions.Should().Be(0);
        firstPull.Replacements.Should().Be(0);
        firstPull.OperationCount.Should().Be(2);
        firstPull.RolledBackOperations.Should().Be(1);
        (await GetTitles(pullContext)).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["existing"] = "before", ["first"] = first.Title, ["same-time"] = sameTime.Title
        });
        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Value.Should().Be(time.ToUnixTimeMilliseconds() - 1);

        PullResult secondPull = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        secondPull.IsSuccessful.Should().BeTrue();
        secondPull.Additions.Should().Be(2);
        secondPull.Deletions.Should().Be(0);
        secondPull.Replacements.Should().Be(2);
        secondPull.OperationCount.Should().Be(4);
        secondPull.RolledBackOperations.Should().Be(0);
        pullQueries.Should().HaveCount(2);
        pullQueries[1].Should().Contain("updatedAt gt cast(2024-08-23T20:22:54.290Z,Edm.DateTimeOffset)");
        (await GetTitles(pullContext)).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["existing"] = "after", ["first"] = first.Title, ["same-time"] = sameTime.Title, ["bad"] = bad.Title, ["last"] = last.Title
        });
        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Value.Should().Be(last.UpdatedAt!.Value.ToUnixTimeMilliseconds());
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenRowFailsAfterRowWithSameTime_DoesNotStoreFirstToken(bool savePerPage)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        ClientMovie[] movies = [CreateMovie("good", time), CreateMovie("bad", time)];
        await using TestDbContext pullContext = CreateContext(o => o.AddInterceptors(new FailOnceInterceptor("bad")));
        List<string> pullQueries = [];
        UseRoutes(pullContext, query =>
        {
            pullQueries.Add(query);
            return CreateResponse(movies);
        });
        PullOptions options = new() { SaveAfterEveryServiceRequest = savePerPage };

        PullResult firstPull = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        firstPull.IsSuccessful.Should().BeFalse();
        firstPull.Additions.Should().Be(0);
        firstPull.Deletions.Should().Be(0);
        firstPull.Replacements.Should().Be(0);
        firstPull.OperationCount.Should().Be(0);
        firstPull.RolledBackOperations.Should().Be(1);
        (await GetTitles(pullContext)).Should().BeEmpty();
        pullContext.DatasyncDeltaTokens.AsNoTracking().Should().BeEmpty();

        PullResult secondPull = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        secondPull.IsSuccessful.Should().BeTrue();
        secondPull.Additions.Should().Be(2);
        secondPull.Deletions.Should().Be(0);
        secondPull.Replacements.Should().Be(0);
        secondPull.OperationCount.Should().Be(2);
        secondPull.RolledBackOperations.Should().Be(0);
        pullQueries[1].Should().NotContain("updatedAt gt");
        (await GetTitles(pullContext)).Keys.Should().BeEquivalentTo("good", "bad");
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenSavingPageFails_StoresNoneOfItAndRecovers(bool hasToken)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        long oldToken = time.AddDays(-1).ToUnixTimeMilliseconds();
        await using TestDbContext pullContext = CreateContext();
        pullContext.Movies.AddRange(CreateMovie("changed", time.AddDays(-2), "before"), CreateMovie("deleted", time.AddDays(-2)));
        if (hasToken)
        {
            pullContext.DatasyncDeltaTokens.Add(new DatasyncDeltaToken() { Id = typeof(ClientMovie).FullName!, Value = oldToken });
        }

        await pullContext.SaveChangesAsync(true, false, TestContext.Current.CancellationToken);

        ClientMovie deleted = CreateMovie("deleted", time);
        deleted.Deleted = true;
        ClientMovie unknownDeleted = CreateMovie("unknown-deleted", time);
        unknownDeleted.Deleted = true;
        UseRoutes(pullContext, _ => CreateResponse([CreateMovie("added", time), CreateMovie("changed", time, "after"), deleted, unknownDeleted]));
        bool failed = false;
        pullContext.SavingChanges += (_, _) =>
        {
            if (!failed && pullContext.ChangeTracker.Entries<ClientMovie>().Any(e => e.State == EntityState.Added))
            {
                failed = true;
                throw new InvalidOperationException("Simulated failure");
            }
        };

        PullResult firstPull = await pullContext.Movies.PullAsync(TestContext.Current.CancellationToken);

        firstPull.IsSuccessful.Should().BeFalse();
        firstPull.Additions.Should().Be(0);
        firstPull.Deletions.Should().Be(0);
        firstPull.Replacements.Should().Be(0);
        firstPull.OperationCount.Should().Be(0);
        firstPull.RolledBackOperations.Should().Be(3);
        Dictionary<string, string> afterFailure = await GetTitles(pullContext);
        afterFailure.Keys.Should().BeEquivalentTo("changed", "deleted");
        afterFailure["changed"].Should().Be("before");
        pullContext.DatasyncDeltaTokens.AsNoTracking().Select(t => t.Value).ToArray().Should().Equal(hasToken ? [oldToken] : []);

        PullResult secondPull = await pullContext.Movies.PullAsync(TestContext.Current.CancellationToken);

        secondPull.IsSuccessful.Should().BeTrue();
        secondPull.Additions.Should().Be(1);
        secondPull.Deletions.Should().Be(1);
        secondPull.Replacements.Should().Be(1);
        secondPull.OperationCount.Should().Be(3);
        secondPull.RolledBackOperations.Should().Be(0);
        Dictionary<string, string> afterRetry = await GetTitles(pullContext);
        afterRetry.Keys.Should().BeEquivalentTo("changed", "added");
        afterRetry["changed"].Should().Be("after");
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenOneQueryFailsLocally_KeepsOtherQuery(bool savePerPage)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = CreateContext(o => o.AddInterceptors(new FailOnceInterceptor("bad")));
        UseRoutes(pullContext, query => query.Contains("'good'")
            ? CreateResponse([CreateMovie("good", time)])
            : CreateResponse([CreateMovie("undone", time), CreateMovie("bad", time)]));

        PullResult result = await pullContext.PullAsync(cfg =>
        {
            cfg.SaveAfterEveryServiceRequest(savePerPage);
            cfg.AddPullRequest<ClientMovie>(o => { o.QueryId = "good"; o.Query.Where(x => x.Title == "good"); });
            cfg.AddPullRequest<ClientMovie>(o => { o.QueryId = "fails"; o.Query.Where(x => x.Title == "fails"); });
        }, TestContext.Current.CancellationToken);

        result.IsSuccessful.Should().BeFalse();
        result.Additions.Should().Be(1);
        result.Deletions.Should().Be(0);
        result.Replacements.Should().Be(0);
        result.OperationCount.Should().Be(1);
        result.RolledBackOperations.Should().Be(1);
        (await GetTitles(pullContext)).Keys.Should().BeEquivalentTo("good");
        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Id.Should().EndWith("-good");
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenRequestFailsBetweenRowsWithSameTime_KeepsTokenBeforeThem(bool savePerPage)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = CreateContext();
        UseRoutes(pullContext, query => query == "$skip=1"
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : CreateResponse([CreateMovie("first", time)], "$skip=1"));
        PullOptions options = new() { SaveAfterEveryServiceRequest = savePerPage };

        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        result.FailedRequests.Should().ContainSingle();
        (await GetTitles(pullContext)).Keys.Should().BeEquivalentTo("first");
        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Value.Should().Be(time.ToUnixTimeMilliseconds() - 1);
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenMultiPagePullEndsOnEmptyFinalPage_AdvancesDeltaToken(bool savePerPage, bool hasToken)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        ClientMovie first = CreateMovie("first", time.AddMilliseconds(-5));
        ClientMovie second = CreateMovie("second", time);
        await using TestDbContext pullContext = CreateContext();
        if (hasToken)
        {
            pullContext.DatasyncDeltaTokens.Add(new DatasyncDeltaToken() { Id = typeof(ClientMovie).FullName!, Value = time.AddDays(-1).ToUnixTimeMilliseconds() });
            await pullContext.SaveChangesAsync(true, false, TestContext.Current.CancellationToken);
        }

        List<string> pullQueries = [];
        UseRoutes(pullContext, query => query switch
        {
            "$skip=1" => CreateResponse([second], "$skip=2"),
            "$skip=2" => CreateResponse([]),
            _ => RespondInitial(query)
        });

        HttpResponseMessage RespondInitial(string query)
        {
            pullQueries.Add(query);
            return pullQueries.Count == 1 ? CreateResponse([first], "$skip=1") : CreateResponse([]);
        }

        ConcurrentQueue<SynchronizationEventArgs> events = new();
        pullContext.SynchronizationProgress += (_, args) => events.Enqueue(args);

        PullOptions options = new() { SaveAfterEveryServiceRequest = savePerPage };
        PullResult firstPull = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        firstPull.IsSuccessful.Should().BeTrue();
        firstPull.Additions.Should().Be(2);
        firstPull.Deletions.Should().Be(0);
        firstPull.Replacements.Should().Be(0);
        firstPull.OperationCount.Should().Be(2);
        firstPull.RolledBackOperations.Should().Be(0);
        (await GetTitles(pullContext)).Keys.Should().BeEquivalentTo("first", "second");
        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Value.Should().Be(time.ToUnixTimeMilliseconds());
        events.Count(e => e.EventType == SynchronizationEventType.ItemsCommitted).Should().Be(2);
        events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullEnded && e.Exception == null);

        PullResult secondPull = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        secondPull.IsSuccessful.Should().BeTrue();
        pullQueries.Should().HaveCount(2);
        pullQueries[1].Should().Contain("updatedAt gt cast(2024-08-23T20:22:54.291Z,Edm.DateTimeOffset)");
        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Value.Should().Be(time.ToUnixTimeMilliseconds());
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenExistingTokenIsOneMillisecondBehindAndEndsOnEmptyFinalPage_AdvancesDeltaToken(bool savePerPage)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = CreateContext();
        pullContext.DatasyncDeltaTokens.Add(new DatasyncDeltaToken() { Id = typeof(ClientMovie).FullName!, Value = time.ToUnixTimeMilliseconds() - 1 });
        await pullContext.SaveChangesAsync(true, false, TestContext.Current.CancellationToken);

        UseRoutes(pullContext, query => query == "$skip=1"
            ? CreateResponse([])
            : CreateResponse([CreateMovie("first", time)], "$skip=1"));
        PullOptions options = new() { SaveAfterEveryServiceRequest = savePerPage };

        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        result.IsSuccessful.Should().BeTrue();
        (await GetTitles(pullContext)).Keys.Should().BeEquivalentTo("first");
        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Value.Should().Be(time.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task PullAsync_WhenSavingTokenOnEmptyFinalPageFails_RollsBackAndRecovers()
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = CreateContext();
        UseRoutes(pullContext, query => query == "$skip=1"
            ? CreateResponse([])
            : CreateResponse([CreateMovie("first", time)], "$skip=1"));

        bool failed = false;
        pullContext.SavingChanges += (_, _) =>
        {
            if (!failed && pullContext.ChangeTracker.Entries<DatasyncDeltaToken>().Any(e => e.State == EntityState.Modified && e.Entity.Value == time.ToUnixTimeMilliseconds()))
            {
                failed = true;
                throw new InvalidOperationException("Simulated failure");
            }
        };

        PullOptions options = new() { SaveAfterEveryServiceRequest = true };
        PullResult firstPull = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        failed.Should().BeTrue();
        firstPull.IsSuccessful.Should().BeFalse();
        firstPull.Additions.Should().Be(1);
        firstPull.Deletions.Should().Be(0);
        firstPull.Replacements.Should().Be(0);
        firstPull.OperationCount.Should().Be(1);
        firstPull.RolledBackOperations.Should().Be(0);
        firstPull.LocalExceptions.Should().ContainSingle().Which.Value.Should().BeOfType<InvalidOperationException>();
        (await GetTitles(pullContext)).Keys.Should().BeEquivalentTo("first");
        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Value.Should().Be(time.ToUnixTimeMilliseconds() - 1);

        PullResult secondPull = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        secondPull.IsSuccessful.Should().BeTrue();
        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Value.Should().Be(time.ToUnixTimeMilliseconds());
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenPageFailsLocallyBeforeEmptyFinalPage_KeepsTokenBeforeFailedPage(bool savePerPage)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = CreateContext(o => o.AddInterceptors(new FailOnceInterceptor("bad")));
        UseRoutes(pullContext, query => query switch
        {
            "$skip=1" => CreateResponse([CreateMovie("bad", time)], "$skip=2"),
            "$skip=2" => CreateResponse([]),
            _ => CreateResponse([CreateMovie("first", time)], "$skip=1")
        });
        PullOptions options = new() { SaveAfterEveryServiceRequest = savePerPage };

        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        result.IsSuccessful.Should().BeFalse();
        result.LocalExceptions.Should().ContainKey("bad");
        result.Additions.Should().Be(1);
        result.Deletions.Should().Be(0);
        result.Replacements.Should().Be(0);
        result.OperationCount.Should().Be(1);
        result.RolledBackOperations.Should().Be(0);
        (await GetTitles(pullContext)).Keys.Should().BeEquivalentTo("first");
        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Value.Should().Be(time.ToUnixTimeMilliseconds() - 1);
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenQueriesHaveDifferentOutcomesOnFinalPage_TracksLatestUpdatePerQuery(bool savePerPage)
    {
        DateTimeOffset earlier = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        DateTimeOffset later = earlier.AddSeconds(10);
        await using TestDbContext pullContext = CreateContext();
        UseRoutes(pullContext, query => query switch
        {
            "$skip=1&q=empty" => CreateResponse([]),
            "$skip=1&q=error" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            _ when query.Contains("'empty'") => CreateResponse([CreateMovie("empty-item", earlier)], "$skip=1&q=empty"),
            _ => CreateResponse([CreateMovie("error-item", later)], "$skip=1&q=error")
        });

        PullResult result = await pullContext.PullAsync(cfg =>
        {
            cfg.SaveAfterEveryServiceRequest(savePerPage);
            cfg.AddPullRequest<ClientMovie>(o => { o.QueryId = "empty"; o.Query.Where(x => x.Title == "empty"); });
            cfg.AddPullRequest<ClientMovie>(o => { o.QueryId = "error"; o.Query.Where(x => x.Title == "error"); });
        }, TestContext.Current.CancellationToken);

        result.IsSuccessful.Should().BeFalse();
        result.FailedRequests.Should().ContainSingle();
        Dictionary<string, long> tokens = await pullContext.DatasyncDeltaTokens.AsNoTracking()
            .ToDictionaryAsync(t => t.Id, t => t.Value, TestContext.Current.CancellationToken);
        tokens.Should().HaveCount(2);
        tokens.Single(kv => kv.Key.EndsWith("-empty")).Value.Should().Be(earlier.ToUnixTimeMilliseconds());
        tokens.Single(kv => kv.Key.EndsWith("-error")).Value.Should().Be(later.ToUnixTimeMilliseconds() - 1);
    }

    [Fact]
    public async Task PullAsync_WhenSavingSecondPageFails_CountsOnlyFirstPageOperations()
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = CreateContext();
        pullContext.Movies.AddRange(
            CreateMovie("changed-1", time.AddDays(-2), "before-1"),
            CreateMovie("deleted-1", time.AddDays(-2)),
            CreateMovie("changed-2", time.AddDays(-2), "before-2"),
            CreateMovie("deleted-2", time.AddDays(-2)));
        await pullContext.SaveChangesAsync(true, false, TestContext.Current.CancellationToken);

        ClientMovie deleted1 = CreateMovie("deleted-1", time);
        deleted1.Deleted = true;
        ClientMovie deleted2 = CreateMovie("deleted-2", time.AddMilliseconds(5));
        deleted2.Deleted = true;

        UseRoutes(pullContext, query => query == "$skip=3"
            ? CreateResponse([CreateMovie("added-2", time.AddMilliseconds(5)), CreateMovie("changed-2", time.AddMilliseconds(5), "after-2"), deleted2])
            : CreateResponse([CreateMovie("added-1", time), CreateMovie("changed-1", time, "after-1"), deleted1], "$skip=3"));

        pullContext.SavingChanges += (_, _) =>
        {
            if (pullContext.ChangeTracker.Entries<ClientMovie>().Any(e => e.State == EntityState.Added && e.Entity.Id == "added-2"))
            {
                throw new InvalidOperationException("Simulated page 2 save failure");
            }
        };

        PullOptions options = new() { SaveAfterEveryServiceRequest = true };
        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        result.IsSuccessful.Should().BeFalse();
        result.Additions.Should().Be(1);
        result.Deletions.Should().Be(1);
        result.Replacements.Should().Be(1);
        result.OperationCount.Should().Be(3);
        result.RolledBackOperations.Should().Be(3);
        (await GetTitles(pullContext)).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["added-1"] = "title",
            ["changed-1"] = "after-1",
            ["changed-2"] = "before-2",
            ["deleted-2"] = "title"
        });
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenItemsCommittedHandlerThrows_KeepsCommittedCountsAndZeroRolledBack(bool savePerPage)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = CreateContext();
        UseRoutes(pullContext, _ => CreateResponse([CreateMovie("first", time), CreateMovie("second", time)]));
        pullContext.SynchronizationProgress += (_, args) =>
        {
            if (args.EventType == SynchronizationEventType.ItemsCommitted)
            {
                throw new InvalidOperationException("Simulated event handler failure");
            }
        };

        PullOptions options = new() { SaveAfterEveryServiceRequest = savePerPage };
        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        result.IsSuccessful.Should().BeFalse();
        result.LocalExceptions.Should().ContainSingle().Which.Value.Should().BeOfType<InvalidOperationException>();
        result.Additions.Should().Be(2);
        result.Deletions.Should().Be(0);
        result.Replacements.Should().Be(0);
        result.OperationCount.Should().Be(2);
        result.RolledBackOperations.Should().Be(0);
        (await GetTitles(pullContext)).Keys.Should().BeEquivalentTo("first", "second");
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenSinglePageDatabaseFailureOccurs_EmitsLocalExceptionThenPullEndedOnce(bool savePerPage)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = CreateContext(o => o.AddInterceptors(new FailOnceInterceptor("bad")));
        UseRoutes(pullContext, _ => CreateResponse([CreateMovie("first", time), CreateMovie("bad", time)], totalCount: 2));

        ConcurrentQueue<SynchronizationEventArgs> recordedEvents = new();
        pullContext.SynchronizationProgress += (_, args) => recordedEvents.Enqueue(args);

        PullOptions options = new() { SaveAfterEveryServiceRequest = savePerPage };
        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        List<SynchronizationEventArgs> events = [.. recordedEvents];
        result.IsSuccessful.Should().BeFalse();
        result.LocalExceptions.Should().ContainKey("bad");
        events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullStarted);
        SynchronizationEventArgs localExEvent = events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.LocalException).Subject;
        SynchronizationEventArgs pullEndedEvent = events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullEnded).Subject;
        events.IndexOf(localExEvent).Should().BeLessThan(events.IndexOf(pullEndedEvent));

        localExEvent.EntityType.Should().Be<ClientMovie>();
        localExEvent.QueryId.Should().Be(typeof(ClientMovie).FullName);
        localExEvent.EntityMetadata?.Id.Should().Be("bad");
        localExEvent.Exception.Should().BeOfType<InvalidOperationException>();

        pullEndedEvent.EntityType.Should().Be<ClientMovie>();
        pullEndedEvent.QueryId.Should().Be(typeof(ClientMovie).FullName);
        pullEndedEvent.Exception.Should().BeSameAs(localExEvent.Exception);
        pullEndedEvent.ServiceResponse.Should().BeNull();
        pullEndedEvent.ItemsProcessed.Should().Be(0);
        pullEndedEvent.ItemsTotal.Should().Be(2);
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenMultiPageDatabaseFailureOccurs_EmitsLocalExceptionThenPullEndedOnce(bool savePerPage)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = CreateContext(o => o.AddInterceptors(new FailOnceInterceptor("bad")));
        UseRoutes(pullContext, query => query switch
        {
            "$skip=1" => CreateResponse([CreateMovie("bad", time)], "$skip=2", totalCount: 3),
            "$skip=2" => CreateResponse([CreateMovie("third", time)], totalCount: 3),
            _ => CreateResponse([CreateMovie("first", time)], "$skip=1", totalCount: 3)
        });

        ConcurrentQueue<SynchronizationEventArgs> recordedEvents = new();
        pullContext.SynchronizationProgress += (_, args) => recordedEvents.Enqueue(args);

        PullOptions options = new() { SaveAfterEveryServiceRequest = savePerPage };
        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        List<SynchronizationEventArgs> events = [.. recordedEvents];
        result.IsSuccessful.Should().BeFalse();
        result.LocalExceptions.Should().ContainKey("bad");
        events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullStarted);
        events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.ItemsCommitted);
        SynchronizationEventArgs localExEvent = events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.LocalException).Subject;
        SynchronizationEventArgs pullEndedEvent = events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullEnded).Subject;
        events.IndexOf(localExEvent).Should().BeLessThan(events.IndexOf(pullEndedEvent));

        pullEndedEvent.EntityType.Should().Be<ClientMovie>();
        pullEndedEvent.QueryId.Should().Be(typeof(ClientMovie).FullName);
        pullEndedEvent.Exception.Should().BeSameAs(localExEvent.Exception);
        pullEndedEvent.ServiceResponse.Should().BeNull();
        pullEndedEvent.ItemsProcessed.Should().Be(1);
        pullEndedEvent.ItemsTotal.Should().Be(3);
    }

    [Fact]
    public async Task PullAsync_WhenMultiPageDatabaseFailureFollowedByHttpError_EmitsPullEndedOnce()
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        TaskCompletionSource page2Returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using TestDbContext pullContext = CreateContext(o => o.AddInterceptors(new FailAfterGateInterceptor("bad", page2Returned.Task)));
        UseRoutes(pullContext, query =>
        {
            if (query == "$skip=1")
            {
                page2Returned.TrySetResult();
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            return CreateResponse([CreateMovie("bad", time)], "$skip=1", totalCount: 2);
        });

        ConcurrentQueue<SynchronizationEventArgs> recordedEvents = new();
        pullContext.SynchronizationProgress += (_, args) => recordedEvents.Enqueue(args);

        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], new PullOptions(), TestContext.Current.CancellationToken);

        List<SynchronizationEventArgs> events = [.. recordedEvents];
        result.IsSuccessful.Should().BeFalse();
        result.LocalExceptions.Should().ContainKey("bad");
        result.FailedRequests.Should().ContainSingle();
        events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullStarted);
        SynchronizationEventArgs localExEvent = events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.LocalException).Subject;
        SynchronizationEventArgs pullEndedEvent = events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullEnded).Subject;
        events.IndexOf(localExEvent).Should().BeLessThan(events.IndexOf(pullEndedEvent));
        pullEndedEvent.Exception.Should().BeSameAs(localExEvent.Exception);
        pullEndedEvent.ServiceResponse.Should().BeNull();
    }

    [Fact]
    public async Task PullAsync_WhenSinglePageServiceRequestLocalExceptionOccurs_EmitsLocalExceptionThenPullEndedOnce()
    {
        await using TestDbContext pullContext = CreateContext();
        HttpRequestException simulatedError = new("Simulated network error");
        UseRoutes(pullContext, _ => throw simulatedError);

        ConcurrentQueue<SynchronizationEventArgs> recordedEvents = new();
        pullContext.SynchronizationProgress += (_, args) => recordedEvents.Enqueue(args);

        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], new PullOptions(), TestContext.Current.CancellationToken);

        List<SynchronizationEventArgs> events = [.. recordedEvents];
        result.IsSuccessful.Should().BeFalse();
        result.LocalExceptions.Values.Should().ContainSingle().Which.Should().BeSameAs(simulatedError);
        events.Select(e => e.EventType).Should().Equal(
            SynchronizationEventType.PullStarted,
            SynchronizationEventType.LocalException,
            SynchronizationEventType.PullEnded);

        SynchronizationEventArgs localExEvent = events[1];
        localExEvent.EntityType.Should().Be<ClientMovie>();
        localExEvent.QueryId.Should().Be(typeof(ClientMovie).FullName);
        localExEvent.Exception.Should().BeSameAs(simulatedError);

        SynchronizationEventArgs pullEndedEvent = events[2];
        pullEndedEvent.EntityType.Should().Be<ClientMovie>();
        pullEndedEvent.QueryId.Should().Be(typeof(ClientMovie).FullName);
        pullEndedEvent.Exception.Should().BeSameAs(simulatedError);
        pullEndedEvent.ServiceResponse.Should().BeNull();
        pullEndedEvent.ItemsProcessed.Should().Be(0);
        pullEndedEvent.ItemsTotal.Should().Be(0);
    }

    [Fact]
    public async Task PullAsync_WhenMultiPageServiceRequestLocalExceptionOccurs_CommitsFirstPageThenEmitsLocalExceptionAndPullEndedOnce()
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = CreateContext();
        HttpRequestException simulatedError = new("Simulated page 2 network error");
        UseRoutes(pullContext, query => query == "$skip=2"
            ? throw simulatedError
            : CreateResponse([CreateMovie("first", time), CreateMovie("second", time)], "$skip=2", totalCount: 4));

        ConcurrentQueue<SynchronizationEventArgs> recordedEvents = new();
        pullContext.SynchronizationProgress += (_, args) => recordedEvents.Enqueue(args);

        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], new PullOptions(), TestContext.Current.CancellationToken);

        List<SynchronizationEventArgs> events = [.. recordedEvents];
        result.IsSuccessful.Should().BeFalse();
        result.Additions.Should().Be(2);
        result.LocalExceptions.Values.Should().ContainSingle().Which.Should().BeSameAs(simulatedError);

        SynchronizationEventArgs committedEvent = events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.ItemsCommitted).Subject;
        SynchronizationEventArgs localExEvent = events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.LocalException).Subject;
        SynchronizationEventArgs pullEndedEvent = events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullEnded).Subject;
        events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullStarted);

        events.IndexOf(committedEvent).Should().BeLessThan(events.IndexOf(localExEvent));
        events.IndexOf(localExEvent).Should().BeLessThan(events.IndexOf(pullEndedEvent));

        pullEndedEvent.EntityType.Should().Be<ClientMovie>();
        pullEndedEvent.QueryId.Should().Be(typeof(ClientMovie).FullName);
        pullEndedEvent.Exception.Should().BeSameAs(simulatedError);
        pullEndedEvent.ServiceResponse.Should().BeNull();
        pullEndedEvent.ItemsProcessed.Should().Be(2);
        pullEndedEvent.ItemsTotal.Should().Be(4);
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenItemsCommittedHandlerThrows_EmitsLocalExceptionThenPullEndedOnce(bool savePerPage)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = CreateContext();
        UseRoutes(pullContext, query => query == "$skip=2"
            ? CreateResponse([CreateMovie("third", time), CreateMovie("fourth", time)], totalCount: 4)
            : CreateResponse([CreateMovie("first", time), CreateMovie("second", time)], "$skip=2", totalCount: 4));

        InvalidOperationException handlerError = new("Simulated ItemsCommitted failure");
        ConcurrentQueue<SynchronizationEventArgs> recordedEvents = new();
        pullContext.SynchronizationProgress += (_, args) =>
        {
            recordedEvents.Enqueue(args);
            if (args.EventType == SynchronizationEventType.ItemsCommitted)
            {
                throw handlerError;
            }
        };

        PullOptions options = new() { SaveAfterEveryServiceRequest = savePerPage };
        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);

        List<SynchronizationEventArgs> events = [.. recordedEvents];
        result.IsSuccessful.Should().BeFalse();
        result.LocalExceptions.Values.Should().ContainSingle().Which.Should().BeSameAs(handlerError);
        events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullStarted);
        events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.ItemsCommitted);
        SynchronizationEventArgs localExEvent = events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.LocalException).Subject;
        SynchronizationEventArgs pullEndedEvent = events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullEnded).Subject;
        events.IndexOf(localExEvent).Should().BeLessThan(events.IndexOf(pullEndedEvent));

        pullEndedEvent.Exception.Should().BeSameAs(handlerError);
        pullEndedEvent.ServiceResponse.Should().BeNull();
        pullEndedEvent.ItemsProcessed.Should().Be(2);
        pullEndedEvent.ItemsTotal.Should().Be(4);
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_WhenPullEndedHandlerThrows_DoesNotEmitSecondPullEnded(bool localFailure)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        await using TestDbContext pullContext = localFailure
            ? CreateContext(o => o.AddInterceptors(new FailOnceInterceptor("bad")))
            : CreateContext();
        UseRoutes(pullContext, _ => CreateResponse([CreateMovie(localFailure ? "bad" : "first", time)], totalCount: 1));

        InvalidOperationException handlerError = new("Simulated PullEnded failure");
        ConcurrentQueue<SynchronizationEventArgs> recordedEvents = new();
        pullContext.SynchronizationProgress += (_, args) =>
        {
            recordedEvents.Enqueue(args);
            if (args.EventType == SynchronizationEventType.PullEnded)
            {
                throw handlerError;
            }
        };

        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], new PullOptions(), TestContext.Current.CancellationToken);

        List<SynchronizationEventArgs> events = [.. recordedEvents];
        result.IsSuccessful.Should().BeFalse();
        result.LocalExceptions.Values.Should().Contain(handlerError);
        events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullStarted);
        events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullEnded);
        events.Should().Contain(e => e.EventType == SynchronizationEventType.LocalException && ReferenceEquals(e.Exception, handlerError));
    }

    [Fact]
    public async Task PullAsync_WhenPullStartedHandlerThrows_EmitsLocalExceptionThenPullEndedOnce()
    {
        await using TestDbContext pullContext = CreateContext();
        UseRoutes(pullContext, _ => CreateResponse([]));

        InvalidOperationException handlerError = new("Simulated PullStarted failure");
        ConcurrentQueue<SynchronizationEventArgs> recordedEvents = new();
        pullContext.SynchronizationProgress += (_, args) =>
        {
            recordedEvents.Enqueue(args);
            if (args.EventType == SynchronizationEventType.PullStarted)
            {
                throw handlerError;
            }
        };

        PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], new PullOptions(), TestContext.Current.CancellationToken);

        List<SynchronizationEventArgs> events = [.. recordedEvents];
        result.IsSuccessful.Should().BeFalse();
        result.LocalExceptions.Values.Should().ContainSingle().Which.Should().BeSameAs(handlerError);
        events.Select(e => e.EventType).Should().Equal(
            SynchronizationEventType.PullStarted,
            SynchronizationEventType.LocalException,
            SynchronizationEventType.PullEnded);
        events[2].Exception.Should().BeSameAs(handlerError);
        events[2].ServiceResponse.Should().BeNull();
    }

    private static ClientMovie CreateMovie(string id, DateTimeOffset updatedAt, string title = "title")
        => new(TestData.Movies.BlackPanther) { Id = id, Title = title, UpdatedAt = updatedAt, Version = Guid.NewGuid().ToString("N") };

    private static HttpResponseMessage CreateResponse(ClientMovie[] items, string nextLink = null, long? totalCount = null)
        => GetResponse(DatasyncSerializer.Serialize(new Page<ClientMovie>() { Items = items, Count = totalCount ?? items.Length, NextLink = nextLink }), HttpStatusCode.OK);

    private static Task<Dictionary<string, string>> GetTitles(TestDbContext context)
        => context.Movies.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Title, TestContext.Current.CancellationToken);

    /// <summary>
    /// Answers each request by its (decoded) query string, so the test doesn't depend on how many pages are requested.
    /// </summary>
    private static void UseRoutes(TestDbContext context, Func<string, HttpResponseMessage> respond)
        => context.Configurator = optionsBuilder => optionsBuilder.UseHttpClient(new HttpClient(new RoutingHandler(respond)) { BaseAddress = new Uri("https://test.zumo.net") });

    private sealed class RoutingHandler(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(Uri.UnescapeDataString(request.RequestUri!.Query.TrimStart('?'))));
    }

    /// <summary>
    /// Fails the first database read that looks for the given entity ID.
    /// </summary>
    private sealed class FailOnceInterceptor(string id) : DbCommandInterceptor
    {
        private bool failed;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!this.failed && command.CommandText.StartsWith("SELECT") && command.Parameters.Cast<DbParameter>().Any(p => id.Equals(p.Value)))
            {
                this.failed = true;
                throw new InvalidOperationException("Simulated failure");
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    /// <summary>
    /// Waits for <paramref name="gate"/> before failing the first database read that looks for the given entity ID.
    /// </summary>
    private sealed class FailAfterGateInterceptor(string id, Task gate) : DbCommandInterceptor
    {
        private bool failed;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!this.failed && command.CommandText.StartsWith("SELECT") && command.Parameters.Cast<DbParameter>().Any(p => id.Equals(p.Value)))
            {
                this.failed = true;
                await gate.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                throw new InvalidOperationException("Simulated failure");
            }

            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
    #endregion

    #region Saving during a pull
    public enum SaveHook { SavingChanges, SavedChanges, AsyncInterceptor }

    private static readonly TimeSpan SaveTimeout = TimeSpan.FromSeconds(10);
#pragma warning disable DATASYNC0001 // Intentionally testing experimental AllowSavesDuringPull API.
    private static readonly PullOptions AllowSaves = new() { AllowSavesDuringPull = true };

    [Fact]
    public async Task PullAsync_AllowSavesDuringPull_WithoutSavePerPage_Throws()
    {
        PullOptions options = new() { AllowSavesDuringPull = true, SaveAfterEveryServiceRequest = false };

        Func<Task> withOptions = () => this.context.PullAsync([typeof(ClientMovie)], options, TestContext.Current.CancellationToken);
        Func<Task> withBuilder = () => this.context.PullAsync(cfg => cfg.AllowSavesDuringPull(true).SaveAfterEveryServiceRequest(false).AddPullRequest<ClientMovie>(), TestContext.Current.CancellationToken);

        (await withOptions.Should().ThrowAsync<ArgumentValidationException>()).Which.ValidationErrors.Should().ContainSingle();
        await withBuilder.Should().ThrowAsync<ArgumentValidationException>();
        this.context.Handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public void AllowSavesDuringPull_HasExperimentalAttribute()
    {
        PropertyInfo property = typeof(PullOptions).GetProperty(nameof(PullOptions.AllowSavesDuringPull));
        property.Should().NotBeNull();
        ExperimentalAttribute propertyAttribute = property.GetCustomAttribute<ExperimentalAttribute>();
        propertyAttribute.Should().NotBeNull();
        propertyAttribute.DiagnosticId.Should().Be("DATASYNC0001");
        propertyAttribute.UrlFormat.Should().Be("https://CommunityToolkit.github.io/Datasync/diagnostics/#datasync0001");

        MethodInfo method = typeof(PullRequestBuilder).GetMethod(nameof(PullRequestBuilder.AllowSavesDuringPull), [typeof(bool)]);
        method.Should().NotBeNull();
        ExperimentalAttribute methodAttribute = method.GetCustomAttribute<ExperimentalAttribute>();
        methodAttribute.Should().NotBeNull();
        methodAttribute.DiagnosticId.Should().Be("DATASYNC0001");
        methodAttribute.UrlFormat.Should().Be("https://CommunityToolkit.github.io/Datasync/diagnostics/#datasync0001");
    }
#pragma warning restore DATASYNC0001

    [Theory, CombinatorialData]
    public async Task SaveChanges_DuringDefaultPull_Waits(bool sync)
    {
        using StalledPull stalled = new();
        Task<PullResult> pull = await stalled.StartAsync(new PullOptions());
        await using TestDbContext saveContext = stalled.CreateSaveContext();
        saveContext.Movies.Add(CreateMovie("local", DateTimeOffset.UtcNow));

        Task save = SaveAsync(saveContext, sync);

        (await Task.WhenAny(save, Task.Delay(100, TestContext.Current.CancellationToken))).Should().NotBeSameAs(save);
        stalled.Release();
        (await pull).IsSuccessful.Should().BeTrue();
        await save;
        (await GetTitles(saveContext)).Keys.Should().BeEquivalentTo("page1", "page2", "local");
    }

    [Theory, CombinatorialData]
    public async Task SaveChanges_WithNothingToQueue_DoesNotWaitForDefaultPull(bool sync)
    {
        using StalledPull stalled = new();
        Task<PullResult> pull = await stalled.StartAsync(new PullOptions());
        await using TestDbContext saveContext = stalled.CreateSaveContext();
        saveContext.EntitySet1.Add(new Entity1("local", DateTimeOffset.UtcNow, "1"));

        await SaveAsync(saveContext, sync).WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);

        stalled.Release();
        (await pull).IsSuccessful.Should().BeTrue();
    }

    [Theory, CombinatorialData]
    public async Task SaveChanges_OfOtherType_DuringPull_DoesNotWaitOrStopPull(bool sync)
    {
        using StalledPull stalled = new();
        Task<PullResult> pull = await stalled.StartAsync(AllowSaves);
        await using TestDbContext saveContext = stalled.CreateSaveContext();
        saveContext.EntitySet3.Add(new Entity3("local", DateTimeOffset.UtcNow, "1"));

        await SaveAsync(saveContext, sync).WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);

        stalled.Release();
        (await pull).IsSuccessful.Should().BeTrue();
        (await GetTitles(saveContext)).Keys.Should().BeEquivalentTo("page1", "page2");
        saveContext.DatasyncOperationsQueue.AsNoTracking().Should().ContainSingle(o => o.ItemId == "local");
    }

    [Theory, CombinatorialData]
    public async Task SaveChanges_OfSameType_DuringPull_StopsThatTypeAndRecovers(bool sync, bool sameRow)
    {
        using StalledPull stalled = new();
        string id = sameRow ? "page2" : "local";
        await using TestDbContext saveContext = stalled.CreateSaveContext();
        if (sameRow)
        {
            saveContext.Movies.Add(CreateMovie(id, StalledPull.Time.AddDays(-1), "before"));
            await saveContext.SaveChangesAsync(true, false, TestContext.Current.CancellationToken);
        }

        Task<PullResult> pull = await stalled.StartAsync(AllowSaves, typeof(ClientMovie), typeof(Entity3));
        if (sameRow)
        {
            saveContext.Movies.Single(m => m.Id == id).Title = "edited";
        }
        else
        {
            saveContext.Movies.Add(CreateMovie(id, StalledPull.Time, "edited"));
        }

        await SaveAsync(saveContext, sync).WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);
        stalled.Release();
        PullResult stopped = await pull;

        // The page before the save is stored, the change is kept, and the token stays behind the page that was not stored.
        stopped.LocalExceptions.Values.Should().ContainSingle().Which.Should().BeOfType<DatasyncException>()
            .Which.Message.Should().Contain("pending operations");
        (await GetTitles(saveContext)).Should().BeEquivalentTo(new Dictionary<string, string> { ["page1"] = "title", [id] = "edited" });
        DatasyncDeltaToken token = saveContext.DatasyncDeltaTokens.AsNoTracking().Single(t => t.Id == typeof(ClientMovie).FullName);
        token.Value.Should().Be(StalledPull.Time.ToUnixTimeMilliseconds() - 1);

        // The other entity type is not affected.
        saveContext.EntitySet3.AsNoTracking().Should().ContainSingle(e => e.Id == "other");

        (await saveContext.PushAsync(TestContext.Current.CancellationToken)).IsSuccessful.Should().BeTrue();
        await using TestDbContext pullContext = stalled.CreateSaveContext();
        (await pullContext.PullAsync([typeof(ClientMovie)], AllowSaves, TestContext.Current.CancellationToken)).IsSuccessful.Should().BeTrue();
        (await GetTitles(pullContext)).Keys.Should().BeEquivalentTo(new[] { "page1", "page2", id }.Distinct());
    }

    [Theory, CombinatorialData]
    public async Task SaveChanges_OfSameType_DuringPull_BeforeEmptyFinalPage_AdvancesDeltaTokenAndPreservesEdit(bool sync, bool editPulledRow)
    {
        using StalledPull stalled = new(emptySecondPage: true);
        Task<PullResult> pull = await stalled.StartAsync(AllowSaves);

        await using TestDbContext saveContext = stalled.CreateSaveContext();
        saveContext.DatasyncDeltaTokens.AsNoTracking()
            .Single(t => t.Id == typeof(ClientMovie).FullName)
            .Value.Should().Be(StalledPull.Time.ToUnixTimeMilliseconds() - 1);

        string id = editPulledRow ? "page1" : "local";
        if (editPulledRow)
        {
            saveContext.Movies.Single(m => m.Id == id).Title = "edited";
        }
        else
        {
            saveContext.Movies.Add(CreateMovie(id, StalledPull.Time, "edited"));
        }

        await SaveAsync(saveContext, sync).WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);
        stalled.Release();
        PullResult result = await pull.WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);

        result.IsSuccessful.Should().BeTrue();
        result.LocalExceptions.Should().BeEmpty();
        Dictionary<string, string> expectedTitles = editPulledRow
            ? new Dictionary<string, string> { ["page1"] = "edited" }
            : new Dictionary<string, string> { ["page1"] = "title", ["local"] = "edited" };
        (await GetTitles(saveContext)).Should().BeEquivalentTo(expectedTitles);
        saveContext.DatasyncDeltaTokens.AsNoTracking()
            .Single(t => t.Id == typeof(ClientMovie).FullName)
            .Value.Should().Be(StalledPull.Time.ToUnixTimeMilliseconds());
        saveContext.DatasyncOperationsQueue.AsNoTracking().Should().ContainSingle(o => o.ItemId == id);
    }

    [Fact]
    public async Task PullAsync_WhenQueuedChangeIsNotCommittedYet_WaitsAndDoesNotOverwriteIt()
    {
        using StalledPull stalled = new();
        await using TestDbContext saveContext = stalled.CreateSaveContext();
        saveContext.Movies.Add(CreateMovie("page2", StalledPull.Time.AddDays(-1), "before"));
        await saveContext.SaveChangesAsync(true, false, TestContext.Current.CancellationToken);
        Task<PullResult> pull = await stalled.StartAsync(AllowSaves);

        // SavingChanges is raised after the operation is created, but before it is in the database.
        saveContext.SavingChanges += (_, _) =>
        {
            stalled.ReleaseAndWaitForPageAsync().GetAwaiter().GetResult();
            pull.IsCompleted.Should().BeFalse();
        };
        saveContext.Movies.Single(m => m.Id == "page2").Title = "edited";
        await saveContext.SaveChangesAsync(TestContext.Current.CancellationToken).WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);

        (await pull).IsSuccessful.Should().BeFalse();
        (await GetTitles(saveContext))["page2"].Should().Be("edited");
    }

    [Theory, CombinatorialData]
    public async Task SaveChanges_OnOtherContextWithinSave_DoesNotDeadlock(SaveHook hook, bool sync, bool pullIsWaiting)
    {
        using StalledPull stalled = new();
        await using TestDbContext inner = stalled.CreateSaveContext();
        int nested = 0;
        async Task SaveInner()
        {
            if (pullIsWaiting)
            {
                await stalled.ReleaseAndWaitForPageAsync();
            }

            inner.EntitySet3.Add(new Entity3("inner", DateTimeOffset.UtcNow, "1"));
            nested += await inner.SaveChangesAsync(TestContext.Current.CancellationToken).WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);
        }

        await using TestDbContext outer = stalled.CreateSaveContext(o =>
        {
            if (hook == SaveHook.AsyncInterceptor)
            {
                o.AddInterceptors(new SavedInterceptor(SaveInner));
            }
        });
        if (hook == SaveHook.SavingChanges)
        {
            outer.SavingChanges += (_, _) => SaveInner().GetAwaiter().GetResult();
        }
        else if (hook == SaveHook.SavedChanges)
        {
            outer.SavedChanges += (_, _) => SaveInner().GetAwaiter().GetResult();
        }

        Task<PullResult> pull = pullIsWaiting ? await stalled.StartAsync(AllowSaves) : null;
        outer.EntitySet3.Add(new Entity3("outer", DateTimeOffset.UtcNow, "1"));
        await SaveAsync(outer, sync);

        nested.Should().Be(2); // The entity and its queued operation
        outer.DatasyncOperationsQueue.AsNoTracking().Select(o => o.ItemId).Should().BeEquivalentTo("outer", "inner");
        if (pull is not null)
        {
            (await pull).IsSuccessful.Should().BeTrue();
        }
    }

    [Fact]
    public async Task PushAsync_OnOtherContextWithinSave_DoesNotDeadlock()
    {
        using StalledPull stalled = new();
        await using TestDbContext outer = stalled.CreateSaveContext();
        await using TestDbContext inner = stalled.CreateSaveContext();
        PushResult result = null;
        outer.SavedChanges += (_, _) => result = inner.PushAsync(TestContext.Current.CancellationToken)
            .WaitAsync(SaveTimeout, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

        outer.Movies.Add(CreateMovie("local", DateTimeOffset.UtcNow));
        await outer.SaveChangesAsync(TestContext.Current.CancellationToken);

        result.CompletedOperations.Should().Be(1);
    }

    [Fact]
    public async Task OtherSyncOperations_DuringPullThatAllowsSaves_Wait()
    {
        using StalledPull stalled = new();
        Task<PullResult> pull = await stalled.StartAsync(AllowSaves);
        await using TestDbContext push = stalled.CreateSaveContext();
        await using TestDbContext discard = stalled.CreateSaveContext();
        await using TestDbContext reset = stalled.CreateSaveContext();

        Task[] operations =
        [
            push.PushAsync(TestContext.Current.CancellationToken),
            discard.DiscardOperationsAsync(_ => false, TestContext.Current.CancellationToken),
            reset.ResetDeltaTokenAsync("unused", TestContext.Current.CancellationToken)
        ];
        await Task.Delay(100, TestContext.Current.CancellationToken);

        operations.Should().OnlyContain(o => !o.IsCompleted);
        stalled.Release();
        (await pull).IsSuccessful.Should().BeTrue();
        await Task.WhenAll(operations);
    }

    [Theory, CombinatorialData]
    public async Task SaveChangesAsync_CancelledWhileWaiting_LeavesLocksUsable(bool waitForPush)
    {
        using StalledPull stalled = new();
        await using TestDbContext pushContext = stalled.CreateSaveContext();
        pushContext.EntitySet3.Add(new Entity3("push", DateTimeOffset.UtcNow, "1"));
        await pushContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        Task running = waitForPush ? await stalled.StartPushAsync(pushContext) : await stalled.StartAsync(new PullOptions());
        await using TestDbContext saveContext = stalled.CreateSaveContext();
        saveContext.EntitySet3.Add(new Entity3("local", DateTimeOffset.UtcNow, "1"));
        using CancellationTokenSource source = new(TimeSpan.FromMilliseconds(100));

        Func<Task> save = () => saveContext.SaveChangesAsync(source.Token);

        await save.Should().ThrowAsync<OperationCanceledException>();
        stalled.Release();
        await running;
        await saveContext.SaveChangesAsync(TestContext.Current.CancellationToken).WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);
        await AssertLocksAreFree(stalled);
    }

    [Theory, CombinatorialData]
    public async Task PullAsync_Cancelled_LeavesLocksUsable(bool whileWaitingForSave)
    {
        using StalledPull stalled = new();
        using CancellationTokenSource source = new();
        Task<PullResult> pull = await stalled.StartAsync(AllowSaves, source.Token);
        if (whileWaitingForSave)
        {
            using (await LockManager.SaveBarrier.AcquireSharedAsync(TestContext.Current.CancellationToken))
            {
                await stalled.ReleaseAndWaitForPageAsync();
                await source.CancelAsync();
                (await pull.WaitAsync(SaveTimeout, TestContext.Current.CancellationToken)).IsSuccessful.Should().BeFalse();
            }
        }
        else
        {
            await source.CancelAsync();
            (await pull.WaitAsync(SaveTimeout, TestContext.Current.CancellationToken)).IsSuccessful.Should().BeFalse();
            stalled.Release();
        }

        await AssertLocksAreFree(stalled);
        await using TestDbContext check = stalled.CreateSaveContext();
        (await GetTitles(check)).Keys.Should().BeEquivalentTo("page1", "page2");
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task PullAsync_AllowSavesDuringPull_EmptyOrFailedResponse_DoesNotWaitForSaveBarrier(HttpStatusCode statusCode)
    {
        await using TestDbContext pullContext = CreateContext();
        UseRoutes(pullContext, _ => statusCode == HttpStatusCode.OK
            ? CreateResponse([])
            : new HttpResponseMessage(statusCode));

        ConcurrentQueue<SynchronizationEventArgs> events = new();
        pullContext.SynchronizationProgress += (_, args) => events.Enqueue(args);

        using (await LockManager.SaveBarrier.AcquireSharedAsync(TestContext.Current.CancellationToken))
        {
            PullResult result = await pullContext.PullAsync([typeof(ClientMovie)], AllowSaves, TestContext.Current.CancellationToken)
                .WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);

            if (statusCode == HttpStatusCode.OK)
            {
                result.IsSuccessful.Should().BeTrue();
                result.OperationCount.Should().Be(0);
                events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullEnded && e.Exception == null);
            }
            else
            {
                result.IsSuccessful.Should().BeFalse();
                result.FailedRequests.Should().ContainSingle();
                events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullEnded && e.Exception is Client.Exceptions.DatasyncPullException);
            }
        }
    }

    [Fact]
    public async Task PullAsync_AllowSavesDuringPull_MultiPageFailedFinalPage_DoesNotWaitForSaveBarrier()
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        TaskCompletionSource page1Committed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releasePage2 = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using TestDbContext pullContext = CreateContext();
        pullContext.Configurator = o => o.UseHttpClient(new HttpClient(new AsyncHandler(async (request, cancellationToken) =>
        {
            if (request.RequestUri!.Query == "?$skip=1")
            {
                await releasePage2.Task.WaitAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            return CreateResponse([CreateMovie("first", time)], "$skip=1");
        })) { BaseAddress = new Uri("https://test.zumo.net") });

        ConcurrentQueue<SynchronizationEventArgs> events = new();
        pullContext.SynchronizationProgress += (_, args) =>
        {
            events.Enqueue(args);
            if (args.EventType == SynchronizationEventType.ItemsCommitted)
            {
                _ = page1Committed.TrySetResult();
            }
        };

        Task<PullResult> pull = pullContext.PullAsync([typeof(ClientMovie)], AllowSaves, TestContext.Current.CancellationToken);
        await page1Committed.Task.WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);

        using (await LockManager.SaveBarrier.AcquireSharedAsync(TestContext.Current.CancellationToken))
        {
            _ = releasePage2.TrySetResult();
            PullResult result = await pull.WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);

            result.IsSuccessful.Should().BeFalse();
            result.FailedRequests.Should().ContainSingle();
            events.Should().ContainSingle(e => e.EventType == SynchronizationEventType.PullEnded && e.Exception is Client.Exceptions.DatasyncPullException);
        }

        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Value.Should().Be(time.ToUnixTimeMilliseconds() - 1);
    }

    [Fact]
    public async Task PullAsync_AllowSavesDuringPull_MultiPageEmptyFinalPage_WaitsForSaveBarrierAndReleasesBeforePullEnded()
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        TaskCompletionSource page1Committed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource page2Fetched = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releasePage2 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int fetchedCount = 0;
        bool pullEndedSawBarrierFree = false;

        await using TestDbContext pullContext = CreateContext();
        pullContext.Configurator = o => o.UseHttpClient(new HttpClient(new AsyncHandler(async (request, cancellationToken) =>
        {
            if (request.RequestUri!.Query == "?$skip=1")
            {
                await releasePage2.Task.WaitAsync(cancellationToken);
                return CreateResponse([]);
            }

            return CreateResponse([CreateMovie("first", time)], "$skip=1");
        })) { BaseAddress = new Uri("https://test.zumo.net") });

        pullContext.SynchronizationProgress += (_, args) =>
        {
            if (args.EventType == SynchronizationEventType.ItemsCommitted)
            {
                _ = page1Committed.TrySetResult();
            }
            else if (args.EventType == SynchronizationEventType.ItemsFetched && Interlocked.Increment(ref fetchedCount) == 2)
            {
                _ = page2Fetched.TrySetResult();
            }
            else if (args.EventType == SynchronizationEventType.PullEnded)
            {
                using IDisposable check = LockManager.SaveBarrier.AcquireExclusiveAsync(TestContext.Current.CancellationToken)
                    .WaitAsync(SaveTimeout, TestContext.Current.CancellationToken)
                    .GetAwaiter()
                    .GetResult();
                pullEndedSawBarrierFree = true;
            }
        };

        Task<PullResult> pull = pullContext.PullAsync([typeof(ClientMovie)], AllowSaves, TestContext.Current.CancellationToken);
        await page1Committed.Task.WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);

        using (await LockManager.SaveBarrier.AcquireSharedAsync(TestContext.Current.CancellationToken))
        {
            _ = releasePage2.TrySetResult();
            await page2Fetched.Task.WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);

            (await Task.WhenAny(pull, Task.Delay(100, TestContext.Current.CancellationToken))).Should().NotBeSameAs(pull);
        }

        PullResult result = await pull.WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);

        result.IsSuccessful.Should().BeTrue();
        pullEndedSawBarrierFree.Should().BeTrue();
        pullContext.DatasyncDeltaTokens.AsNoTracking().Single().Value.Should().Be(time.ToUnixTimeMilliseconds());
    }

    private static async Task AssertLocksAreFree(StalledPull stalled)
    {
        await using TestDbContext context = stalled.CreateSaveContext();
        context.EntitySet3.Add(new Entity3("check", DateTimeOffset.UtcNow, "1"));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken).WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);
        (await context.PushAsync(TestContext.Current.CancellationToken).WaitAsync(SaveTimeout, TestContext.Current.CancellationToken)).IsSuccessful.Should().BeTrue();
        (await context.PullAsync([typeof(ClientMovie)], AllowSaves, TestContext.Current.CancellationToken).WaitAsync(SaveTimeout, TestContext.Current.CancellationToken)).IsSuccessful.Should().BeTrue();
    }

    private static Task SaveAsync(TestDbContext context, bool sync)
        => sync ? Task.Run(() => context.SaveChanges()) : context.SaveChangesAsync(TestContext.Current.CancellationToken);

    /// <summary>
    /// A pull of two pages of movies that share a timestamp, where the service holds back the second page.  All the
    /// contexts use the same database and service.  Each has its own connection, since a connection isn't thread-safe.
    /// </summary>
    private sealed class StalledPull(bool emptySecondPage = false) : IDisposable
    {
        public static readonly DateTimeOffset Time = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);

        private readonly string databasePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.db");
        private readonly List<SqliteConnection> connections = [];
        private readonly TaskCompletionSource stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource pageFetched = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TestDbContext pullContext;
        private bool stallPush;

        public async Task<Task<PullResult>> StartAsync(PullOptions options, params Type[] types)
            => await StartAsync(options, TestContext.Current.CancellationToken, types);

        public async Task<Task<PullResult>> StartAsync(PullOptions options, CancellationToken cancellationToken, params Type[] types)
        {
            this.pullContext = CreateSaveContext();
            this.pullContext.SynchronizationProgress += (_, e) =>
            {
                if (e.EventType == SynchronizationEventType.ItemsFetched && e.EntityType == typeof(ClientMovie) && e.ItemsProcessed == 2)
                {
                    _ = this.pageFetched.TrySetResult();
                }
            };
            TaskCompletionSource firstPageStored = new(TaskCreationOptions.RunContinuationsAsynchronously);
            this.pullContext.SynchronizationProgress += (_, e) =>
            {
                if (e.EventType == SynchronizationEventType.ItemsCommitted && e.EntityType == typeof(ClientMovie))
                {
                    _ = firstPageStored.TrySetResult();
                }
            };
            Task<PullResult> pull = this.pullContext.PullAsync(types.Length == 0 ? [typeof(ClientMovie)] : types, options, cancellationToken);
            await Task.WhenAll(this.stalled.Task, firstPageStored.Task).WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);
            return pull;
        }

        public async Task<Task<PushResult>> StartPushAsync(TestDbContext context)
        {
            this.stallPush = true;
            Task<PushResult> push = context.PushAsync(TestContext.Current.CancellationToken);
            await this.stalled.Task.WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);
            return push;
        }

        public void Release()
            => this.released.TrySetResult();

        /// <summary>
        /// Lets the second page through, and gives the pull time to reach the point where it stores the page.
        /// </summary>
        public async Task ReleaseAndWaitForPageAsync()
        {
            Release();
            await this.pageFetched.Task.WaitAsync(SaveTimeout, TestContext.Current.CancellationToken);
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        public TestDbContext CreateSaveContext(Action<DbContextOptionsBuilder<TestDbContext>> configureOptions = null)
        {
            SqliteConnection connection = new($"Data Source={this.databasePath};Pooling=False");
            this.connections.Add(connection);
            connection.Open();
            TestDbContext context = CreateContext(connection, configureOptions);
            context.Configurator = o => o.UseHttpClient(new HttpClient(new AsyncHandler(RespondAsync)) { BaseAddress = new Uri("https://test.zumo.net") });
            return context;
        }

        private async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get)
            {
                if (this.stallPush)
                {
                    await StallAsync(cancellationToken);
                }

                return GetResponse(await request.Content!.ReadAsStringAsync(cancellationToken), HttpStatusCode.OK);
            }

            if (!request.RequestUri!.AbsolutePath.EndsWith("/movies"))
            {
                Page<Entity3> other = new() { Items = [new Entity3("other", Time, "1")] };
                return GetResponse(DatasyncSerializer.Serialize(other), HttpStatusCode.OK);
            }

            if (request.RequestUri.Query != "?$skip=1")
            {
                return CreateResponse([CreateMovie("page1", Time)], "$skip=1");
            }

            await StallAsync(cancellationToken);
            return CreateResponse(emptySecondPage ? [] : [CreateMovie("page2", Time)]);
        }

        private async Task StallAsync(CancellationToken cancellationToken)
        {
            _ = this.stalled.TrySetResult();
            await this.released.Task.WaitAsync(cancellationToken);
        }

        public void Dispose()
        {
            Release();
            this.pullContext?.Dispose();
            this.connections.ForEach(c => c.Dispose());
            File.Delete(this.databasePath);
        }
    }

    private sealed class AsyncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }

    /// <summary>
    /// Runs an action after each save, for both kinds of save.
    /// </summary>
    private sealed class SavedInterceptor(Func<Task> action) : SaveChangesInterceptor
    {
        public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
        {
            action().GetAwaiter().GetResult();
            return result;
        }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }
    #endregion

    private sealed class GatedHandler(TaskCompletionSource requestStarted, TaskCompletionSource allowResponse, Func<HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _ = requestStarted.TrySetResult();
            await allowResponse.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return responseFactory();
        }
    }

    public class NotOfflineDbContext : DbContext
    {
        public NotOfflineDbContext() : base()
        {
        }

        public NotOfflineDbContext(DbContextOptions<NotOfflineDbContext> options) : base(options)
        {
        }

        internal SqliteConnection Connection { get; set; }

        public DbSet<ClientMovie> Movies => Set<ClientMovie>();

        public static NotOfflineDbContext CreateContext()
        {
            SqliteConnection connection = new("Data Source=:memory:");
            connection.Open();
            DbContextOptionsBuilder<NotOfflineDbContext> optionsBuilder = new DbContextOptionsBuilder<NotOfflineDbContext>()
                .UseSqlite(connection);
            NotOfflineDbContext context = new(optionsBuilder.Options) { Connection = connection };
            context.Database.EnsureCreated();
            return context;
        }
    }
}
