// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.Server.Filters;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace CommunityToolkit.Datasync.Server.OpenApi;

/// <summary>
/// An <see cref="IControllerModelConvention"/> that automatically exposes Datasync table controllers
/// to ASP.NET Core's API Explorer without requiring per-controller
/// <c>[ApiExplorerSettings(IgnoreApi = false)]</c> attributes.
/// </summary>
/// <remarks>
/// Controllers that explicitly opt out via <c>[ApiExplorerSettings(IgnoreApi = true)]</c> are respected
/// and remain excluded from API Explorer. Non-Datasync controllers are left unchanged.
/// </remarks>
public class DatasyncApiExplorerConvention : IControllerModelConvention
{
    /// <inheritdoc />
    public void Apply(ControllerModel controller)
    {
        ArgumentNullException.ThrowIfNull(controller);

        if (IsDatasyncController(controller))
        {
            controller.ApiExplorer.IsVisible ??= true;
        }
    }

    /// <summary>
    /// Determines whether the specified controller model represents a Datasync controller.
    /// </summary>
    /// <param name="controller">The controller model to inspect.</param>
    /// <returns><c>true</c> if the controller is a Datasync controller; otherwise, <c>false</c>.</returns>
    internal static bool IsDatasyncController(ControllerModel controller)
        => controller.Attributes.OfType<DatasyncControllerAttribute>().Any()
           || controller.ControllerType.IsDefined(typeof(DatasyncControllerAttribute), inherit: true);
}
