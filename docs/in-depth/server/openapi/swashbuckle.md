# Swashbuckle support

!!! warning "Deprecated in Datasync 11.0.0"
    `CommunityToolkit.Datasync.Server.Swashbuckle` is deprecated in Datasync 11.0.0. It remains available and supported throughout 11.x, and is planned for removal in **12.0.0**. Migrate to `CommunityToolkit.Datasync.Server.OpenApi` ([.NET 11.0 OpenAPI support](net11.md)) before upgrading to 12.0.0.

Follow the [basic instructions for Swashbuckle integration](https://learn.microsoft.com/aspnet/core/tutorials/getting-started-with-swashbuckle), then modify as follows:

1. Add packages to your project to support Swashbuckle.  The following packages are required:

    * [Swashbuckle.AspNetCore](https://www.nuget.org/packages/Swashbuckle.AspNetCore).
    * [CommunityToolkit.Datasync.Server.Swashbuckle](https://www.nuget.org/packages/CommunityToolkit.Datasync.Server.Swashbuckle).

2. Add a service to generate an OpenAPI definition to your `Program.cs` file:

        builder.Services.AddSwaggerGen(options => 
        {
            options.AddDatasyncControllers();
        });

    !!! tip
        `AddDatasyncControllers()` scans the calling assembly. If your table controllers live in another assembly, register `options.DocumentFilter<DatasyncDocumentFilter>(assembly)` directly.

3. Enable the middleware for serving the generated JSON document and the Swagger UI, also in `Program.cs`:

        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI(options => 
            {
                options.SwaggerEndpoint("/swagger/v1/swagger.json", "v1");
                options.RoutePrefix = string.Empty;
            });
        }

With this configuration, browsing to the root of the web service allows you to browse the API.  The OpenAPI definition can then be imported into other services (such as Azure API Management).  On Datasync 11.0.0, `CommunityToolkit.Datasync.Server.Swashbuckle` builds on `Swashbuckle.AspNetCore` 11.x (`Microsoft.OpenApi` 3.x) and emits OpenAPI 3.0.4 by default.  For more information on configuring Swashbuckle, see [Get started with Swashbuckle and ASP.NET Core](https://learn.microsoft.com/aspnet/core/tutorials/getting-started-with-swashbuckle).

## Migrating to ASP.NET Core OpenAPI

To migrate from Swashbuckle to built-in ASP.NET Core OpenAPI on Datasync 11.x:

1. Remove the `CommunityToolkit.Datasync.Server.Swashbuckle` and `Swashbuckle.AspNetCore` packages, and add `CommunityToolkit.Datasync.Server.OpenApi`.
2. In `Program.cs`, replace `using CommunityToolkit.Datasync.Server.Swashbuckle;` with `using CommunityToolkit.Datasync.Server.OpenApi;`.
3. Replace `builder.Services.AddSwaggerGen(options => options.AddDatasyncControllers());` (or `options.DocumentFilter<DatasyncDocumentFilter>(...)`) with `builder.Services.AddDatasyncOpenApi();`. Datasync table controllers across application assemblies are discovered automatically.
4. Replace `app.UseSwagger();` and `app.UseSwaggerUI(...);` with `app.MapOpenApi();`. If you want an interactive UI, add `Scalar.AspNetCore` and call `app.MapScalarApiReference();` (served at `/scalar/v1`).
5. Update any gateways, scripts, or client generators to fetch the document from `/openapi/v1.json` instead of `/swagger/v1/swagger.json`.
6. Check the OpenAPI version expected by your consumers. `CommunityToolkit.Datasync.Server.OpenApi` emits **OpenAPI 3.2** by default; configure `OpenApiSpecVersion.OpenApi3_1` or `OpenApiSpecVersion.OpenApi3_0` if downstream tools require an earlier version.

See [.NET 11.0 OpenAPI support](net11.md) for the full configuration reference, including [choosing an output version](net11.md#choose-an-output-version) and [adding an interactive UI](net11.md#add-an-interactive-ui).
