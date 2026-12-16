# NSwag support

!!! warning "Deprecated in Datasync 11.0.0"
    `CommunityToolkit.Datasync.Server.NSwag` is deprecated in Datasync 11.0.0. It remains available and supported throughout 11.x, and is planned for removal in **12.0.0**. Migrate to `CommunityToolkit.Datasync.Server.OpenApi` ([.NET 11.0 OpenAPI support](net11.md)) before upgrading to 12.0.0.

Follow [the basic instructions for NSwag integration](https://github.com/RicoSuter/NSwag/wiki/AspNetCore-Middleware), then modify as follows:

1. Add packages to your project to support NSwag.  The following packages are required:

    * [NSwag.AspNetCore](https://www.nuget.org/packages/NSwag.AspNetCore).
    * [CommunityToolkit.Datasync.Server.NSwag](https://www.nuget.org/packages/CommunityToolkit.Datasync.Server.NSwag).

2. Add the following to the top of your `Program.cs` file:

        using CommunityToolkit.Datasync.Server.NSwag;

3. Add a service to generate an OpenAPI definition to your `Program.cs` file:

        builder.Services.AddOpenApiDocument(options =>
        {
            options.AddDatasyncProcessor();
        });

4. Enable the middleware for serving the generated JSON document and the Swagger UI, also in `Program.cs`:

        if (app.Environment.IsDevelopment())
        {
            app.UseOpenApi();
            app.UseSwaggerUi();
        }

Browsing to the `/swagger` endpoint of the web service allows you to browse the API.  The OpenAPI definition can then be imported into other services (such as Azure API Management).  On Datasync 11.0.0, `CommunityToolkit.Datasync.Server.NSwag` builds on `NSwag.AspNetCore` 14.x and emits OpenAPI 3.0.0 by default.  For more information on configuring NSwag, see [Get started with NSwag and ASP.NET Core](https://learn.microsoft.com/aspnet/core/tutorials/getting-started-with-nswag).

## Migrating to ASP.NET Core OpenAPI

To migrate from NSwag to built-in ASP.NET Core OpenAPI on Datasync 11.x:

1. Remove the `CommunityToolkit.Datasync.Server.NSwag` and `NSwag.AspNetCore` packages, and add `CommunityToolkit.Datasync.Server.OpenApi`.
2. In `Program.cs`, replace `using CommunityToolkit.Datasync.Server.NSwag;` with `using CommunityToolkit.Datasync.Server.OpenApi;`.
3. Replace `builder.Services.AddOpenApiDocument(options => options.AddDatasyncProcessor());` (or direct `DatasyncOperationProcessor` / `DatasyncSchemaProcessor` registration) with `builder.Services.AddDatasyncOpenApi();`.
4. Replace `app.UseOpenApi();` and `app.UseSwaggerUi();` with `app.MapOpenApi();`. If you want an interactive UI, add `Scalar.AspNetCore` and call `app.MapScalarApiReference();` (served at `/scalar/v1`).
5. Update any gateways, scripts, or client generators to fetch the document from `/openapi/v1.json` instead of `/swagger/v1/swagger.json`.
6. Check the OpenAPI version expected by your consumers. `CommunityToolkit.Datasync.Server.OpenApi` emits **OpenAPI 3.2** by default; configure `OpenApiSpecVersion.OpenApi3_1` or `OpenApiSpecVersion.OpenApi3_0` if downstream tools require an earlier version.

See [.NET 11.0 OpenAPI support](net11.md) for the full configuration reference, including [choosing an output version](net11.md#choose-an-output-version) and [adding an interactive UI](net11.md#add-an-interactive-ui).
