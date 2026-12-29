// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using CommunityToolkit.Datasync.Client.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace CommunityToolkit.Datasync.Client.Offline.DeltaTokenStore;

/// <summary>
/// A default implementation of the <see cref="DeltaTokenStore"/> that will
/// store the delta tokens for each query in an Entity Framework table.
/// </summary>
internal class DefaultDeltaTokenStore(OfflineDbContext context) : IDeltaTokenStore
{
    /// <summary>
    /// Obtains the current delta token for a table/queryId from persistent store.
    /// </summary>
    /// <param name="queryId">The query ID of the table.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>A task that returns the delta token when complete.</returns>
    public async Task<DateTimeOffset> GetDeltaTokenAsync(string queryId, CancellationToken cancellationToken = default)
    {
        ValidateQueryId(queryId);
        DatasyncDeltaToken? deltaToken = await context.DatasyncDeltaTokens.FindAsync([queryId], cancellationToken).ConfigureAwait(false);
        long unixms = deltaToken?.Value ?? 0L;
        return DateTimeOffset.FromUnixTimeMilliseconds(unixms);
    }

    /// <summary>
    /// Resets the delta token for a table/queryId from persistent store.
    /// </summary>
    /// <param name="queryId">The query ID of the table.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>A task that completes when the delta token has been reset.</returns>
    public async Task ResetDeltaTokenAsync(string queryId, CancellationToken cancellationToken = default)
    {
        ValidateQueryId(queryId);
        _ = await context.DatasyncDeltaTokens
            .Where(t => t.Id == queryId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (EntityEntry<DatasyncDeltaToken> entry in context.ChangeTracker.Entries<DatasyncDeltaToken>().ToList())
        {
            if (string.Equals(entry.Entity.Id, queryId, StringComparison.Ordinal))
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    /// <summary>
    /// Sets the delta token for a table/queryId in the persistent store.
    /// </summary>
    /// <param name="queryId">The query ID of the table.</param>
    /// <param name="value">The value of the delta token.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> to observe.</param>
    /// <returns>
    /// A task that returns an <see cref="Action"/> which reverts the change to the tracked delta token entity,
    /// or a no-op delegate if the delta token value was unchanged.
    /// </returns>
    public async Task<Action> SetDeltaTokenAsync(string queryId, DateTimeOffset value, CancellationToken cancellationToken = default)
    {
        ValidateQueryId(queryId);
        long unixms = value.ToUnixTimeMilliseconds();
        DatasyncDeltaToken? deltaToken = await context.DatasyncDeltaTokens.FindAsync([queryId], cancellationToken).ConfigureAwait(false);
        if (deltaToken is null)
        {
            EntityEntry<DatasyncDeltaToken> addedEntry = context.DatasyncDeltaTokens.Add(new DatasyncDeltaToken() { Id = queryId, Value = unixms });
            return () => addedEntry.State = EntityState.Detached;
        }
        else if (deltaToken.Value != unixms)
        {
            EntityEntry<DatasyncDeltaToken> entry = context.Entry(deltaToken);
            EntityState state = entry.State;
            PropertyValues values = entry.CurrentValues.Clone();
            deltaToken.Value = unixms;

            // Update() changes an entity that has not been saved yet from Added to Modified, which then fails to save.
            if (state is not EntityState.Added)
            {
                _ = context.DatasyncDeltaTokens.Update(deltaToken);
            }

            return () =>
            {
                entry.CurrentValues.SetValues(values);
                entry.State = state;
            };
        }

        return static () => { };
    }

    /// <summary>
    /// Checks to see if the provided queryId is valid.
    /// </summary>
    /// <param name="queryId">The queryId to check.</param>
    /// <exception cref="ArgumentException">Thrown if the queryId is not valid.</exception>
    internal static void ValidateQueryId(string queryId)
    {
        if (!EntityResolver.EntityIdIsValid(queryId))
        {
            throw new ArgumentException("Provided QueryId is not valid", nameof(queryId));
        }
    }
}
