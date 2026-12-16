// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;

namespace CommunityToolkit.Datasync.Server.OpenApi;

/// <summary>
/// A set of extension methods to make it easier to configure the OpenAPI options for the Datasync services.
/// </summary>
public static class OpenApiExtensions
{
    /// <summary>
    /// Adds <see cref="DatasyncApiExplorerConvention"/> to the MVC options so Datasync table controllers
    /// are automatically visible to ASP.NET Core's API Explorer without requiring per-controller
    /// <c>[ApiExplorerSettings(IgnoreApi = false)]</c> attributes.
    /// </summary>
    /// <param name="options">The <see cref="MvcOptions"/> to modify.</param>
    /// <returns>The modified <see cref="MvcOptions"/> for chaining.</returns>
    public static MvcOptions AddDatasyncApiExplorer(this MvcOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!options.Conventions.OfType<DatasyncApiExplorerConvention>().Any())
        {
            options.Conventions.Add(new DatasyncApiExplorerConvention());
        }

        return options;
    }

    /// <summary>
    /// Registers ASP.NET Core OpenAPI services configured for Datasync table controllers, including
    /// automatic API Explorer visibility and Datasync operation/schema transformers.
    /// </summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to register services with.</param>
    /// <returns>The <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddDatasyncOpenApi(this IServiceCollection services)
        => services.AddDatasyncOpenApi("v1");

    /// <summary>
    /// Registers ASP.NET Core OpenAPI services configured for Datasync table controllers, including
    /// automatic API Explorer visibility and Datasync operation/schema transformers, with additional
    /// <see cref="OpenApiOptions"/> customization.
    /// </summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to register services with.</param>
    /// <param name="configureOptions">A delegate used to configure the <see cref="OpenApiOptions"/>.</param>
    /// <returns>The <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddDatasyncOpenApi(this IServiceCollection services, Action<OpenApiOptions> configureOptions)
        => services.AddDatasyncOpenApi("v1", configureOptions);

    /// <summary>
    /// Registers ASP.NET Core OpenAPI services for the specified document name, configured for Datasync
    /// table controllers with automatic API Explorer visibility and Datasync operation/schema transformers.
    /// </summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to register services with.</param>
    /// <param name="documentName">The name of the OpenAPI document to register.</param>
    /// <returns>The <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddDatasyncOpenApi(this IServiceCollection services, string documentName)
        => services.AddDatasyncOpenApi(documentName, _ => { });

    /// <summary>
    /// Registers ASP.NET Core OpenAPI services for the specified document name, configured for Datasync
    /// table controllers with automatic API Explorer visibility, Datasync operation/schema transformers,
    /// and additional <see cref="OpenApiOptions"/> customization.
    /// </summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to register services with.</param>
    /// <param name="documentName">The name of the OpenAPI document to register.</param>
    /// <param name="configureOptions">A delegate used to configure the <see cref="OpenApiOptions"/>.</param>
    /// <returns>The <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddDatasyncOpenApi(this IServiceCollection services, string documentName, Action<OpenApiOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentName);
        ArgumentNullException.ThrowIfNull(configureOptions);

        _ = services.Configure<MvcOptions>(options => options.AddDatasyncApiExplorer());
        _ = services.AddEndpointsApiExplorer();
        _ = services.AddOpenApi(documentName, options =>
        {
            _ = options.AddDatasyncTransformers();
            configureOptions(options);
        });

        return services;
    }

    /// <summary>
    /// Adds the appropriate transformers to the OpenAPI options to support the Datasync services.
    /// </summary>
    /// <param name="options">The <see cref="OpenApiOptions"/> to modify.</param>
    /// <returns>The modified <see cref="OpenApiOptions"/> for chaining.</returns>
    public static OpenApiOptions AddDatasyncTransformers(this OpenApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _ = options
            .AddOperationTransformer<DatasyncOperationTransformer>();

        return options;
    }
}
