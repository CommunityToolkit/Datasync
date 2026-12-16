# .NET 11.0 OpenAPI support

Use `CommunityToolkit.Datasync.Server.OpenApi` **11.0.0** with `Microsoft.AspNetCore.OpenApi` **11.x**. These integrations use Microsoft.OpenApi 3.x; rebuild and review any custom transformers that use the older object model. For Datasync 10.x, see [.NET 10.x OpenAPI support](net10.md).

Follow the [ASP.NET Core OpenAPI documentation](https://learn.microsoft.com/aspnet/core/fundamentals/openapi/aspnetcore-openapi) and register the Datasync transformer in `Program.cs`:

```csharp
using CommunityToolkit.Datasync.Server.OpenApi;

// Before builder.Build():
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi(options => options.AddDatasyncTransformers());

// After builder.Build():
app.MapOpenApi();
```

Set `[ApiExplorerSettings(IgnoreApi = false)]` on each table controller you want to document. The transformer adds Datasync entity and page schemas, query parameters and conditional request headers. `MapOpenApi()` serves JSON at `/openapi/v1.json` by default; configure any interactive UI separately.

## Choose an output version

The default output verified by Datasync is **OpenAPI 3.2.0**. If a gateway or client generator requires **3.1**, use this registration instead (explicit 3.1 is covered by the integration tests):

```csharp
using CommunityToolkit.Datasync.Server.OpenApi;
using Microsoft.OpenApi;

builder.Services.AddOpenApi(options =>
{
    options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
    options.AddDatasyncTransformers();
});
```

If your tooling needs **3.0**, evaluate `OpenApiSpecVersion.OpenApi3_0` with your actual consumers, or use the separately tested [Swashbuckle](swashbuckle.md) or [NSwag](nswag.md) integrations. Before rollout, regenerate a client and verify entity and paging schemas as well as concurrency headers; downstream generators are not tested by Datasync.
