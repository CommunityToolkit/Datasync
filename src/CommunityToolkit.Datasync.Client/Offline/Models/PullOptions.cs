// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;

namespace CommunityToolkit.Datasync.Client.Offline;

/// <summary>
/// The options to use for pushing operations to the service.
/// </summary>
public class PullOptions : IValidatableObject
{
    /// <summary>
    /// The number of parallel operations to use for the push operation.
    /// </summary>
    [Required, Range(1, 8, ErrorMessage = "Invalid number of parallel operations.")]
    public int ParallelOperations { get; set; } = 1;

    /// <summary>
    /// If true, SaveChangesAsync() is called after every service request is received.
    /// </summary>
    public bool SaveAfterEveryServiceRequest { get; set; } = true;

    /// <summary>
    /// If true, other contexts can save changes while the pull is waiting for the service.  If false (the default),
    /// those saves wait until the pull is complete.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This setting is in preview.  Its behavior may change based on feedback.
    /// </para>
    /// <para>
    /// If a change is saved for an entity type that is still being pulled, then the pull stops for that entity type
    /// before it stores any remaining page with items, and reports a <see cref="DatasyncException"/> in <see cref="PullResult.LocalExceptions"/>.
    /// If no more items remain to be stored (for example, an empty final page), the pull completes cleanly and preserves
    /// the local change.  When stopped, push the change and pull again to continue.  Other entity types are not affected.
    /// </para>
    /// <para>
    /// Saves still wait while a push is running.  Code that runs as part of a save (such as a <c>SavedChanges</c> handler
    /// or an interceptor) must not wait for a push, pull, discard, or delta-token reset, because a pull may be waiting for
    /// that save.  Code that runs when the pull itself saves a page must not wait for a save on another context.  A change
    /// saved within your own transaction is not visible to the pull until you commit the transaction.
    /// </para>
    /// <para>
    /// This requires <see cref="SaveAfterEveryServiceRequest"/>.
    /// </para>
    /// </remarks>
    [Experimental(ExperimentalDiagnostics.AllowSavesDuringPullId, UrlFormat = ExperimentalDiagnostics.AllowSavesDuringPullUrl)]
    public bool AllowSavesDuringPull { get; set; }

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
#pragma warning disable DATASYNC0001 // AllowSavesDuringPull is experimental.
        if (AllowSavesDuringPull && !SaveAfterEveryServiceRequest)
        {
            yield return new ValidationResult(
                $"{nameof(AllowSavesDuringPull)} requires {nameof(SaveAfterEveryServiceRequest)}.",
                [nameof(AllowSavesDuringPull), nameof(SaveAfterEveryServiceRequest)]);
        }
#pragma warning restore DATASYNC0001
    }
}
