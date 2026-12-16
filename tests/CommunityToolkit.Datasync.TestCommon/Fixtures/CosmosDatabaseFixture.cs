// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.TestCommon.Databases;
using DotNet.Testcontainers.Builders;
using Microsoft.Azure.Cosmos;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Testcontainers.CosmosDb;
using Xunit;

namespace CommunityToolkit.Datasync.TestCommon.Fixtures;

/// <summary>
/// A test fixture for Cosmos DB (NoSQL API) that uses an isolated Testcontainers Azure Cosmos DB
/// vNext emulator by default, or falls back to a disposable live Azure Cosmos DB endpoint when a
/// connection string is configured via environment variable.
/// </summary>
[ExcludeFromCodeCoverage]
public class CosmosDatabaseFixture : IAsyncLifetime
{
    /// <summary>
    /// Pinned GA image for the Linux-based Azure Cosmos DB vNext emulator (supports linux/amd64 and linux/arm64).
    /// </summary>
    public const string EmulatorImage = "mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-EN20261123";

    private const ushort HealthProbePort = 8080;

    private readonly string liveConnectionString;
    private readonly CosmosDbContainer container;

    /// <summary>
    /// Initializes a new instance of <see cref="CosmosDatabaseFixture"/> using <see cref="ConnectionStrings.CosmosDb"/>
    /// (<c>COSMOS_CONNECTION_STRING</c>) if configured, or a local Testcontainers emulator otherwise.
    /// </summary>
    public CosmosDatabaseFixture()
        : this(ConnectionStrings.CosmosDb)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="CosmosDatabaseFixture"/> with an optional live connection string override.
    /// </summary>
    /// <param name="liveConnectionString">If non-empty, connects to this live Cosmos DB endpoint instead of starting an emulator container.</param>
    protected CosmosDatabaseFixture(string liveConnectionString)
    {
        this.liveConnectionString = liveConnectionString?.Trim();
        if (string.IsNullOrWhiteSpace(this.liveConnectionString))
        {
            this.container = new CosmosDbBuilder(EmulatorImage)
                .WithCleanUp(true)
                .WithPortBinding(HealthProbePort, true)
                .WithWaitStrategy(Wait.ForUnixContainer()
                    .UntilHttpRequestIsSucceeded(request => request.ForPort(HealthProbePort).ForPath("/ready")))
                .Build();
        }
    }

    /// <summary>
    /// Gets the connection string for the Cosmos DB account (either live Azure or the local emulator).
    /// </summary>
    public string ConnectionString { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether this fixture is backed by the local Testcontainers emulator.
    /// </summary>
    public bool IsEmulator => this.container is not null;

    /// <inheritdoc />
    public virtual async ValueTask InitializeAsync()
    {
        if (this.container is not null)
        {
            await this.container.StartAsync();
            ConnectionString = this.container.GetConnectionString();
        }
        else
        {
            ConnectionString = this.liveConnectionString;
        }
    }

    /// <inheritdoc />
    public virtual async ValueTask DisposeAsync()
    {
        if (this.container is not null)
        {
            await this.container.DisposeAsync();
        }
    }

    /// <summary>
    /// Creates a fresh <see cref="HttpClient"/> configured for the emulator container.
    /// </summary>
    /// <returns>An <see cref="HttpClient"/> that routes requests to the emulator container.</returns>
    /// <exception cref="InvalidOperationException">Thrown when this fixture is not backed by an emulator.</exception>
    public HttpClient CreateEmulatorHttpClient()
        => this.container is not null
            ? new HttpClient(this.container.HttpMessageHandler, disposeHandler: true)
            : throw new InvalidOperationException("Emulator HTTP client is only available when running against the local emulator.");

    /// <summary>
    /// Configures <see cref="CosmosClientOptions"/> for this fixture. When backed by the emulator,
    /// selects Gateway mode, limits requests to the emulator endpoint, and attaches an emulator HTTP client factory.
    /// When backed by a live Azure endpoint, leaves transport/TLS settings untouched.
    /// </summary>
    /// <param name="options">The <see cref="CosmosClientOptions"/> to configure.</param>
    public void ConfigureCosmosClientOptions(CosmosClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (IsEmulator)
        {
            options.ConnectionMode = ConnectionMode.Gateway;
            options.LimitToEndpoint = true;
            options.HttpClientFactory = CreateEmulatorHttpClient;
        }
    }

    /// <summary>
    /// Configures EF Core <see cref="CosmosDbContextOptionsBuilder"/> for this fixture. When backed by
    /// the emulator, selects Gateway mode, limits requests to the emulator endpoint, and attaches an
    /// emulator HTTP client factory. When backed by a live Azure endpoint, leaves transport/TLS settings untouched.
    /// </summary>
    /// <param name="optionsBuilder">The EF Core Cosmos options builder to configure.</param>
    public void ConfigureCosmosDbContextOptions(CosmosDbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        if (IsEmulator)
        {
            optionsBuilder.ConnectionMode(ConnectionMode.Gateway);
            optionsBuilder.LimitToEndpoint(true);
            optionsBuilder.HttpClientFactory(CreateEmulatorHttpClient);
        }
    }

    /// <summary>
    /// Creates a <see cref="CosmosClient"/> configured for this fixture.
    /// </summary>
    /// <param name="configure">Optional callback to customize <see cref="CosmosClientOptions"/>.</param>
    /// <returns>A configured <see cref="CosmosClient"/>.</returns>
    public CosmosClient CreateCosmosClient(Action<CosmosClientOptions> configure = null)
    {
        CosmosClientOptions options = new();
        configure?.Invoke(options);
        ConfigureCosmosClientOptions(options);
        return new CosmosClient(ConnectionString, options);
    }
}
