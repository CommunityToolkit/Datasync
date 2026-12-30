// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

namespace CommunityToolkit.Datasync.Client;

/// <summary>
/// Diagnostic IDs and documentation URLs for experimental Datasync client APIs marked with
/// <see cref="System.Diagnostics.CodeAnalysis.ExperimentalAttribute"/>.
/// </summary>
/// <remarks>
/// Experimental diagnostic IDs use the <c>DATASYNCxxxx</c> format: a <c>DATASYNC</c> prefix followed
/// by a 4-digit zero-padded number starting at <c>DATASYNC0001</c>.  Assign new IDs sequentially,
/// record them in <c>docs/diagnostics.md</c>, and never reuse an ID after a preview API graduates
/// or is removed.
/// </remarks>
internal static class ExperimentalDiagnostics
{
    /// <summary>
    /// Diagnostic ID for the preview <c>AllowSavesDuringPull</c> option on
    /// <see cref="Offline.PullOptions.AllowSavesDuringPull"/> and
    /// <see cref="Offline.PullRequestBuilder.AllowSavesDuringPull(bool)"/>.
    /// </summary>
    internal const string AllowSavesDuringPullId = "DATASYNC0001";

    /// <summary>
    /// Documentation URL for <see cref="AllowSavesDuringPullId"/>.
    /// </summary>
    internal const string AllowSavesDuringPullUrl = "https://CommunityToolkit.github.io/Datasync/diagnostics/#datasync0001";
}