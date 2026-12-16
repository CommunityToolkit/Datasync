# Swashbuckle support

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
