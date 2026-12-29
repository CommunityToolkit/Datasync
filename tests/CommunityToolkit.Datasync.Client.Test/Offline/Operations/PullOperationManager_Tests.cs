// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.Client.Exceptions;
using CommunityToolkit.Datasync.Client.Offline;
using CommunityToolkit.Datasync.Client.Offline.Models;
using CommunityToolkit.Datasync.Client.Offline.Operations;
using CommunityToolkit.Datasync.Client.Query.Linq;
using CommunityToolkit.Datasync.Client.Query.OData;
using CommunityToolkit.Datasync.Client.Test.Offline.Helpers;
using CommunityToolkit.Datasync.TestCommon.Databases;
using CommunityToolkit.Datasync.TestCommon.Mocks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using System.Net;

using TestData = CommunityToolkit.Datasync.TestCommon.TestData;

namespace CommunityToolkit.Datasync.Client.Test.Offline.Operations;

[ExcludeFromCodeCoverage]
public class PullOperationManager_Tests : BaseTest
{
    private readonly TestDbContext context = CreateContext();

    private PullOperationManager operationManager { get => this.context.PullOperationManager as PullOperationManager; }

    [Fact]
    public void Ctor_SetsValues()
    {
        operationManager.Should().NotBeNull();

        operationManager.DeltaTokenStore.Should().NotBeNull();
        operationManager.SynchronizableTypes.Should().BeEquivalentTo([typeof(ClientMovie), typeof(Entity3)]);
    }

    #region GetPageAsync(HttpClient, Uri, PageType)
    [Fact]
    public async Task GetPageAsync_Throws_NoItemProperty()
    {
        Type sut = typeof(GPA_E1);

        MockDelegatingHandler handler = new();
        HttpClient client = new(handler);
        Uri requestUri = new("http://localhost/tables/kitchensink");

        Func<Task> act = async () => _ = await operationManager.GetPageAsync(client, requestUri, sut);
        await act.Should().ThrowAsync<DatasyncException>();
    }

    class GPA_E1
    {
        public string NextLink { get; set; }
    }

    [Fact]
    public async Task GetPageAsync_Throws_NoNextLinkProperty()
    {
        Type sut = typeof(GPA_E2);

        MockDelegatingHandler handler = new();
        HttpClient client = new(handler);
        Uri requestUri = new("http://localhost/tables/kitchensink");

        Func<Task> act = async () => _ = await operationManager.GetPageAsync(client, requestUri, sut);
        await act.Should().ThrowAsync<DatasyncException>();
    }

    class GPA_E2
    {
        public IEnumerable<ClientMovie> Items { get; set; }
    }

    [Fact]
    public async Task GetPageAsync_Success_NoNextLink()
    {
        MockDelegatingHandler handler = new();
        HttpClient client = new(handler);

        Page<ClientMovie> page = CreatePage(5);
        handler.AddResponse(HttpStatusCode.OK, page);

        Page<object> actual = await operationManager.GetPageAsync(client, new Uri("http://localhost/tables/kitchensink"), typeof(Page<ClientMovie>), TestContext.Current.CancellationToken);

        HttpRequestMessage request = handler.Requests.SingleOrDefault();
        request.Should().NotBeNull();
        request.Method.Should().Be(HttpMethod.Get);
        request.RequestUri.ToString().Should().Be("http://localhost/tables/kitchensink");

        actual.Should().BeEquivalentTo(page);
    }

    [Fact]
    public async Task GetPageAsync_Success_WithNextLink()
    {
        MockDelegatingHandler handler = new();
        HttpClient client = new(handler);

        Page<ClientMovie> page = CreatePage(5, null, "$filter=booleanValue&$skip=5");
        handler.AddResponse(HttpStatusCode.OK, page);

        Page<object> actual = await operationManager.GetPageAsync(client, new Uri("http://localhost/tables/kitchensink"), typeof(Page<ClientMovie>), TestContext.Current.CancellationToken);

        HttpRequestMessage request = handler.Requests.SingleOrDefault();
        request.Should().NotBeNull();
        request.Method.Should().Be(HttpMethod.Get);
        request.RequestUri.ToString().Should().Be("http://localhost/tables/kitchensink");

        actual.Should().BeEquivalentTo(page);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotModified)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    public async Task GetPageAsync_Error(HttpStatusCode code)
    {
        MockDelegatingHandler handler = new();
        HttpClient client = new(handler);
        handler.AddResponse(code);
        Uri requestUri = new("http://localhost/tables/movies");

        Func<Task> act = async () => _ = await operationManager.GetPageAsync(client, requestUri, typeof(Page<ClientMovie>));
        DatasyncPullException ex = (await act.Should().ThrowAsync<DatasyncPullException>()).Subject.First();
        ex.ServiceResponse.Should().NotBeNull();
        ex.ServiceResponse.StatusCode.Should().Be((int)code);
        ex.ServiceResponse.IsSuccessful.Should().BeFalse();
        ex.ServiceResponse.HasContent.Should().BeFalse();
    }

    [Fact]
    public async Task GetPageAsync_SuccessNoContent()
    {
        MockDelegatingHandler handler = new();
        HttpClient client = new(handler);
        handler.AddResponse(HttpStatusCode.OK);
        Uri requestUri = new("http://localhost/tables/movies");

        Func<Task> act = async () => _ = await operationManager.GetPageAsync(client, requestUri, typeof(Page<ClientMovie>));
        DatasyncPullException ex = (await act.Should().ThrowAsync<DatasyncPullException>()).Subject.First();
        ex.ServiceResponse.Should().NotBeNull();
        ex.ServiceResponse.StatusCode.Should().Be(200);
        ex.ServiceResponse.IsSuccessful.Should().BeTrue();
        ex.ServiceResponse.HasContent.Should().BeFalse();
    }

    [Fact]
    public async Task GetPageAsync_BadJson()
    {
        MockDelegatingHandler handler = new();
        HttpClient client = new(handler);
        handler.AddResponseContent("""{bad-json-content""", HttpStatusCode.OK);
        Uri requestUri = new("http://localhost/tables/movies");

        Func<Task> act = async () => _ = await operationManager.GetPageAsync(client, requestUri, typeof(Page<ClientMovie>));
        DatasyncPullException ex = (await act.Should().ThrowAsync<DatasyncPullException>()).Subject.First();
        ex.ServiceResponse.Should().NotBeNull();
        ex.ServiceResponse.StatusCode.Should().Be(200);
        ex.ServiceResponse.IsSuccessful.Should().BeTrue();
        ex.ServiceResponse.HasContent.Should().BeTrue();
    }

    [Fact]
    public async Task GetPageAsync_NoItems()
    {
        MockDelegatingHandler handler = new();
        HttpClient client = new(handler);
        handler.AddResponseContent("""{"nextLink":"abc"}""", HttpStatusCode.OK);
        Uri requestUri = new("http://localhost/tables/movies");

        Page<object> result = await operationManager.GetPageAsync(client, requestUri, typeof(Page<ClientMovie>), TestContext.Current.CancellationToken);
        result.Should().NotBeNull();
        result.Items.Should().BeEmpty();
        result.NextLink.Should().Be("abc");
    }
    #endregion

    #region PrepareQueryDescription
    [Fact]
    public void PrepareQueryDescription_NQ_NS()
    {
        DatasyncPullQuery<ClientMovie> query = new();
        QueryDescription qd = new QueryTranslator<ClientMovie>(query).Translate();
        string expected = qd.ToODataQueryString();

        DateTimeOffset lastSynchronization = DateTimeOffset.FromUnixTimeSeconds(0L);
        QueryDescription actualQD = PullOperationManager.PrepareQueryDescription(qd, lastSynchronization, false);

        string actual = Uri.UnescapeDataString(actualQD.ToODataQueryString());
        actual.Should().Be("$orderby=updatedAt&$count=true");
        qd.ToODataQueryString().Should().Be(expected);
    }

    [Fact]
    public void PrepareQueryDescription_Q_NS()
    {
        DatasyncPullQuery<ClientMovie> query = new();
        query.Where(x => x.Rating == TestCommon.Models.MovieRating.G);
        QueryDescription qd = new QueryTranslator<ClientMovie>(query).Translate();
        string expected = qd.ToODataQueryString();

        DateTimeOffset lastSynchronization = DateTimeOffset.FromUnixTimeSeconds(0L);
        QueryDescription actualQD = PullOperationManager.PrepareQueryDescription(qd, lastSynchronization, false);

        string actual = Uri.UnescapeDataString(actualQD.ToODataQueryString());
        actual.Should().Be("$filter=(rating eq 'G')&$orderby=updatedAt&$count=true");
        qd.ToODataQueryString().Should().Be(expected);
    }

    [Fact]
    public void PrepareQueryDescription_NQ_S()
    {
        DatasyncPullQuery<ClientMovie> query = new();
        QueryDescription qd = new QueryTranslator<ClientMovie>(query).Translate();
        string expected = qd.ToODataQueryString();

        DateTimeOffset lastSynchronization = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        QueryDescription actualQD = PullOperationManager.PrepareQueryDescription(qd, lastSynchronization, true);

        string actual = Uri.UnescapeDataString(actualQD.ToODataQueryString());
        actual.Should().Be("$filter=(updatedAt gt cast(2024-08-23T20:22:54.291Z,Edm.DateTimeOffset))&$orderby=updatedAt&$count=true&__includedeleted=true");
        qd.ToODataQueryString().Should().Be(expected);
    }

    [Fact]
    public void PrepareQueryDescription_Q_S()
    {
        DatasyncPullQuery<ClientMovie> query = new();
        query.Where(x => x.Rating == TestCommon.Models.MovieRating.G);
        QueryDescription qd = new QueryTranslator<ClientMovie>(query).Translate();
        string expected = qd.ToODataQueryString();

        DateTimeOffset lastSynchronization = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        QueryDescription actualQD = PullOperationManager.PrepareQueryDescription(qd, lastSynchronization, true);

        string actual = Uri.UnescapeDataString(actualQD.ToODataQueryString());
        actual.Should().Be("$filter=((rating eq 'G') and (updatedAt gt cast(2024-08-23T20:22:54.291Z,Edm.DateTimeOffset)))&$orderby=updatedAt&$count=true&__includedeleted=true");
        qd.ToODataQueryString().Should().Be(expected);
    }

    [Fact]
    public void PrepareQueryDescription_NQ_NS_LocalEntities_IncludesDeleted()
    {
        DatasyncPullQuery<ClientMovie> query = new();
        QueryDescription qd = new QueryTranslator<ClientMovie>(query).Translate();

        DateTimeOffset lastSynchronization = DateTimeOffset.FromUnixTimeSeconds(0L);
        QueryDescription actualQD = PullOperationManager.PrepareQueryDescription(qd, lastSynchronization, true);

        string actual = Uri.UnescapeDataString(actualQD.ToODataQueryString());
        actual.Should().Be("$orderby=updatedAt&$count=true&__includedeleted=true");
    }

    [Fact]
    public void PrepareQueryDescription_NS_RemovesExistingIncludeDeleted()
    {
        DatasyncPullQuery<ClientMovie> query = new();
        QueryDescription qd = new QueryTranslator<ClientMovie>(query).Translate();
        qd.QueryParameters[ODataQueryParameters.IncludeDeleted] = "true";

        DateTimeOffset lastSynchronization = DateTimeOffset.FromUnixTimeSeconds(0L);
        QueryDescription actualQD = PullOperationManager.PrepareQueryDescription(qd, lastSynchronization, false);

        string actual = Uri.UnescapeDataString(actualQD.ToODataQueryString());
        actual.Should().Be("$orderby=updatedAt&$count=true");
    }

    [Fact]
    public void PrepareQueryDescription_S_NoLocalEntities_IncludesDeleted()
    {
        DatasyncPullQuery<ClientMovie> query = new();
        QueryDescription qd = new QueryTranslator<ClientMovie>(query).Translate();

        DateTimeOffset lastSynchronization = DateTimeOffset.FromUnixTimeMilliseconds(1724444574291L);
        QueryDescription actualQD = PullOperationManager.PrepareQueryDescription(qd, lastSynchronization, false);

        string actual = Uri.UnescapeDataString(actualQD.ToODataQueryString());
        actual.Should().Contain("__includedeleted=true");
    }
    #endregion

    #region HasLocalEntitiesAsync
    [Fact]
    public async Task HasLocalEntitiesAsync_EmptyTable_ReturnsFalse()
    {
        bool actual = await operationManager.HasLocalEntitiesAsync(typeof(ClientMovie), TestContext.Current.CancellationToken);
        actual.Should().BeFalse();
    }

    [Fact]
    public async Task HasLocalEntitiesAsync_WithEntities_ReturnsTrue()
    {
        ClientMovie movie = new() { Id = Guid.NewGuid().ToString("N"), Title = "Test Movie" };
        _ = this.context.Movies.Add(movie);
        _ = await this.context.SaveChangesAsync(true, false, TestContext.Current.CancellationToken);

        bool actual = await operationManager.HasLocalEntitiesAsync(typeof(ClientMovie), TestContext.Current.CancellationToken);
        actual.Should().BeTrue();
    }
    #endregion

    #region ExecuteAsync
    [Fact]
    public async Task ExecuteAsync_WithCustomDeltaTokenStore_CommitsWithoutTouchingDatasyncDeltaTokens()
    {
        DeltaTokenCommandCountingInterceptor interceptor = new();
        await using TestDbContext pullContext = CreateContext(o => o.AddInterceptors(interceptor));
        interceptor.Reset();
        InMemoryDeltaTokenStore customStore = new();
        pullContext.DeltaTokenStore = customStore;

        DateTimeOffset firstTimestamp = DateTimeOffset.FromUnixTimeMilliseconds(1724444574000L);
        DateTimeOffset secondTimestamp = DateTimeOffset.FromUnixTimeMilliseconds(1724444574500L);
        Page<ClientMovie> page = new()
        {
            Items =
            [
                new ClientMovie(TestData.Movies.BlackPanther) { Id = "movie-1", UpdatedAt = firstTimestamp, Version = "v1" },
                new ClientMovie(TestData.Movies.BlackPanther) { Id = "movie-2", UpdatedAt = secondTimestamp, Version = "v2" }
            ],
            Count = 2
        };

        MockDelegatingHandler handler = new();
        handler.AddResponse(HttpStatusCode.OK, page);
        using HttpClient client = new(handler) { BaseAddress = new Uri("https://test.zumo.net") };

        string queryId = typeof(ClientMovie).FullName!;
        PullRequest request = new()
        {
            EntityType = typeof(ClientMovie),
            QueryId = queryId,
            HttpClient = client,
            Endpoint = new Uri("/tables/movies", UriKind.Relative)
        };

        PullResult result = await pullContext.PullOperationManager.ExecuteAsync([request], new PullOptions(), TestContext.Current.CancellationToken);

        result.IsSuccessful.Should().BeTrue();
        result.Additions.Should().Be(2);
        (await pullContext.Movies.AsNoTracking().Select(m => m.Id).ToListAsync(TestContext.Current.CancellationToken))
            .Should().BeEquivalentTo(["movie-1", "movie-2"]);
        (await customStore.GetDeltaTokenAsync(queryId, TestContext.Current.CancellationToken)).Should().Be(secondTimestamp);
        customStore.RollbackCount.Should().Be(0);
        interceptor.DeltaTokenCommandCount.Should().Be(0);
        (await pullContext.DatasyncDeltaTokens.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_WithCustomDeltaTokenStore_RollsBackOnLocalFailure(bool hasExistingToken)
    {
        DeltaTokenCommandCountingInterceptor interceptor = new();
        await using TestDbContext pullContext = CreateContext(o => o.AddInterceptors(interceptor));
        interceptor.Reset();
        InMemoryDeltaTokenStore customStore = new();
        pullContext.DeltaTokenStore = customStore;

        string queryId = typeof(ClientMovie).FullName!;
        DateTimeOffset existingTimestamp = DateTimeOffset.FromUnixTimeMilliseconds(1724444574000L);
        DateTimeOffset newTimestamp = DateTimeOffset.FromUnixTimeMilliseconds(1724444574500L);
        if (hasExistingToken)
        {
            _ = await customStore.SetDeltaTokenAsync(queryId, existingTimestamp, TestContext.Current.CancellationToken);
        }

        Page<ClientMovie> page = new()
        {
            Items =
            [
                new ClientMovie(TestData.Movies.BlackPanther) { Id = "movie-1", UpdatedAt = newTimestamp, Version = "v1" }
            ],
            Count = 1
        };

        MockDelegatingHandler handler = new();
        handler.AddResponse(HttpStatusCode.OK, page);
        using HttpClient client = new(handler) { BaseAddress = new Uri("https://test.zumo.net") };

        bool failed = false;
        pullContext.SavingChanges += (_, _) =>
        {
            if (!failed && pullContext.ChangeTracker.Entries<ClientMovie>().Any(e => e.State == EntityState.Added))
            {
                failed = true;
                throw new InvalidOperationException("Simulated save failure");
            }
        };

        PullRequest request = new()
        {
            EntityType = typeof(ClientMovie),
            QueryId = queryId,
            HttpClient = client,
            Endpoint = new Uri("/tables/movies", UriKind.Relative)
        };

        PullResult result = await pullContext.PullOperationManager.ExecuteAsync(
            [request],
            new PullOptions() { SaveAfterEveryServiceRequest = true },
            TestContext.Current.CancellationToken);

        result.IsSuccessful.Should().BeFalse();
        result.Additions.Should().Be(0);
        result.RolledBackOperations.Should().Be(1);
        customStore.RollbackCount.Should().Be(1);
        DateTimeOffset expectedToken = hasExistingToken ? existingTimestamp : DateTimeOffset.FromUnixTimeMilliseconds(0L);
        (await customStore.GetDeltaTokenAsync(queryId, TestContext.Current.CancellationToken)).Should().Be(expectedToken);
        (await pullContext.Movies.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        interceptor.DeltaTokenCommandCount.Should().Be(0);
        (await pullContext.DatasyncDeltaTokens.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_DefaultDeltaTokenStore_DoesNotIssueRedundantFindQueries()
    {
        DeltaTokenCommandCountingInterceptor interceptor = new();
        await using TestDbContext pullContext = CreateContext(o => o.AddInterceptors(interceptor));
        interceptor.Reset();
        ObservingDeltaTokenStore observer = new(pullContext.DeltaTokenStore, interceptor);
        pullContext.DeltaTokenStore = observer;

        DateTimeOffset timestamp = DateTimeOffset.FromUnixTimeMilliseconds(1724444574500L);
        Page<ClientMovie> page = new()
        {
            Items =
            [
                new ClientMovie(TestData.Movies.BlackPanther) { Id = "movie-1", UpdatedAt = timestamp, Version = "v1" }
            ],
            Count = 1
        };

        MockDelegatingHandler handler = new();
        handler.AddResponse(HttpStatusCode.OK, page);
        using HttpClient client = new(handler) { BaseAddress = new Uri("https://test.zumo.net") };

        string queryId = typeof(ClientMovie).FullName!;
        PullRequest request = new()
        {
            EntityType = typeof(ClientMovie),
            QueryId = queryId,
            HttpClient = client,
            Endpoint = new Uri("/tables/movies", UriKind.Relative)
        };

        PullResult result = await pullContext.PullOperationManager.ExecuteAsync([request], new PullOptions(), TestContext.Current.CancellationToken);

        result.IsSuccessful.Should().BeTrue();
        observer.SetCalls.Should().Be(1);
        observer.SelectsBetweenLastGetAndSet.Should().Be(0);
        observer.SelectsDuringSet.Should().Be(1);
        interceptor.DeltaTokenSelectCount.Should().Be(3);
        (await pullContext.DatasyncDeltaTokens.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken))
            .Value.Should().Be(timestamp.ToUnixTimeMilliseconds());
    }

    private sealed class InMemoryDeltaTokenStore : IDeltaTokenStore
    {
        private readonly Dictionary<string, DateTimeOffset> tokens = [];

        public int RollbackCount { get; private set; }

        public Task<DateTimeOffset> GetDeltaTokenAsync(string queryId, CancellationToken cancellationToken = default)
            => Task.FromResult(this.tokens.TryGetValue(queryId, out DateTimeOffset value) ? value : DateTimeOffset.FromUnixTimeMilliseconds(0L));

        public Task ResetDeltaTokenAsync(string queryId, CancellationToken cancellationToken = default)
        {
            _ = this.tokens.Remove(queryId);
            return Task.CompletedTask;
        }

        public Task<Action> SetDeltaTokenAsync(string queryId, DateTimeOffset value, CancellationToken cancellationToken = default)
        {
            bool existed = this.tokens.TryGetValue(queryId, out DateTimeOffset previous);
            if (existed && previous.ToUnixTimeMilliseconds() == value.ToUnixTimeMilliseconds())
            {
                return Task.FromResult<Action>(static () => { });
            }

            this.tokens[queryId] = value;
            return Task.FromResult<Action>(() =>
            {
                RollbackCount++;
                if (existed)
                {
                    this.tokens[queryId] = previous;
                }
                else
                {
                    _ = this.tokens.Remove(queryId);
                }
            });
        }
    }

    private sealed class ObservingDeltaTokenStore(IDeltaTokenStore inner, DeltaTokenCommandCountingInterceptor interceptor) : IDeltaTokenStore
    {
        private int selectsAfterLastGet;

        public int SetCalls { get; private set; }

        public int SelectsBetweenLastGetAndSet { get; private set; }

        public int SelectsDuringSet { get; private set; }

        public async Task<DateTimeOffset> GetDeltaTokenAsync(string queryId, CancellationToken cancellationToken = default)
        {
            DateTimeOffset result = await inner.GetDeltaTokenAsync(queryId, cancellationToken).ConfigureAwait(false);
            this.selectsAfterLastGet = interceptor.DeltaTokenSelectCount;
            return result;
        }

        public Task ResetDeltaTokenAsync(string queryId, CancellationToken cancellationToken = default)
            => inner.ResetDeltaTokenAsync(queryId, cancellationToken);

        public async Task<Action> SetDeltaTokenAsync(string queryId, DateTimeOffset value, CancellationToken cancellationToken = default)
        {
            SetCalls++;
            int beforeSet = interceptor.DeltaTokenSelectCount;
            SelectsBetweenLastGetAndSet += beforeSet - this.selectsAfterLastGet;
            Action rollback = await inner.SetDeltaTokenAsync(queryId, value, cancellationToken).ConfigureAwait(false);
            SelectsDuringSet += interceptor.DeltaTokenSelectCount - beforeSet;
            return rollback;
        }
    }

    private sealed class DeltaTokenCommandCountingInterceptor : DbCommandInterceptor
    {
        public int DeltaTokenCommandCount { get; private set; }

        public int DeltaTokenSelectCount { get; private set; }

        public void Reset()
        {
            DeltaTokenCommandCount = 0;
            DeltaTokenSelectCount = 0;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Record(command);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Record(DbCommand command)
        {
            if (command.CommandText.Contains("DatasyncDeltaTokens", StringComparison.OrdinalIgnoreCase))
            {
                DeltaTokenCommandCount++;
                if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
                {
                    DeltaTokenSelectCount++;
                }
            }
        }
    }
    #endregion
}
