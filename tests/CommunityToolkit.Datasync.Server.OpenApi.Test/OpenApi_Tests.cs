// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.Server.OpenApi.Test.Service;
using CommunityToolkit.Datasync.TestCommon;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.OpenApi;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CommunityToolkit.Datasync.Server.OpenApi.Test;

[ExcludeFromCodeCoverage]
public class OpenApi_Tests
{
    [Fact]
    public async Task GeneratesCorrectOpenApiFile()
    {
        using IHost host = new HostBuilder().ConfigureWebHost(builder =>
        {
            builder
                .UseTestServer()
                .UseEnvironment("Test")
                .UseContentRoot(AppContext.BaseDirectory)
                .UseStartup<ServiceStartup>();
        }).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);

        TestServer server = host.GetTestServer();

        using IServiceScope scope = server.Services.CreateScope();
        ServiceDbContext context = scope.ServiceProvider.GetRequiredService<ServiceDbContext>();
        context.InitializeDatabase();

        HttpClient client = server.CreateClient();
        string actualContent = (await client.GetStringAsync("openapi/v1.json", TestContext.Current.CancellationToken)).NormalizeContent();
        string expectedContent = Assembly.GetExecutingAssembly().ReadExternalFile("openapi.json");

        // There is an x-generator field that is library specific and completely irrelevant
        // to the comparison, so this line will remove it for comparison purposes.
        Regex generatorRegex = new("\"x-generator\": \"[^\\\"]+\",[\r\n]+");
        actualContent = generatorRegex.Replace(actualContent, "", 1);
        expectedContent = generatorRegex.Replace(expectedContent, "", 1);

        // If the expected content is different, it is really hard to diagnose why.
        // Likelihood is that the OpenApi generator changed the formatting, and you
        // just need to copy the new file into the swagger.json file location.  However,
        // do an actual diff and open up with a Swagger Editor before you just assume this
        // is the case.
        if (expectedContent != actualContent)
        {
            string outputPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await using StreamWriter output = new(Path.Combine(outputPath, "openapi.out.json"));
            output.Write(actualContent);
            output.Flush();
            output.Close();
        }

        actualContent.Should().Be(expectedContent);

        string repeatedContent = (await client.GetStringAsync("openapi/v1.json", TestContext.Current.CancellationToken)).NormalizeContent();
        generatorRegex.Replace(repeatedContent, "", 1).Should().Be(actualContent);
    }

    [Fact]
    public void PreservesExplicitOperationMetadata()
    {
        OpenApiOperation operation = new() { OperationId = "ListTodos", Summary = "List the current tasks." };

        operation.SetOperationMetadata("TodoItem", "Query", "Queries TodoItem entities.");

        operation.OperationId.Should().Be("ListTodos");
        operation.Summary.Should().Be("List the current tasks.");
    }

    [Fact]
    public async Task PreservesExplicitOpenApi31VersionConfiguration()
    {
        using IHost host = new HostBuilder().ConfigureWebHost(builder =>
        {
            builder
                .UseTestServer()
                .UseEnvironment("Test")
                .UseContentRoot(AppContext.BaseDirectory)
                .UseStartup<ServiceStartup>()
                .ConfigureServices(services =>
                {
                    services.AddDatasyncOpenApi("v2", options => options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1);
                });
        }).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);

        TestServer server = host.GetTestServer();
        HttpClient client = server.CreateClient();
        string actualContent = (await client.GetStringAsync("openapi/v2.json", TestContext.Current.CancellationToken)).NormalizeContent();

        using JsonDocument doc = JsonDocument.Parse(actualContent);
        doc.RootElement.GetProperty("openapi").GetString().Should().StartWith("3.1.");
        doc.RootElement.GetProperty("paths").TryGetProperty("/tables/TodoItem", out _).Should().BeTrue();
        doc.RootElement.GetProperty("components").GetProperty("schemas").TryGetProperty("TodoItem", out _).Should().BeTrue();
        doc.RootElement.GetProperty("components").GetProperty("schemas").TryGetProperty("TodoItemPage", out _).Should().BeTrue();
    }
}
