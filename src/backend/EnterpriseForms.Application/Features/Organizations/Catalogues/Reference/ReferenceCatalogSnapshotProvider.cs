using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;

/// <summary>The verified reference snapshot source (singleton).</summary>
public interface IReferenceCatalogSnapshotProvider
{
    /// <summary>
    /// The verified snapshot. A snapshot with unverified tables is still returned (callers fail closed per type). Returns null only when the
    /// rows could not be loaded at all (database unavailable): callers then fail closed for every type of the request.
    /// </summary>
    Task<ReferenceCatalogSnapshot?> GetAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Phase C14b (OD-C14b-1 A): loads the global reference tables ONCE, recomputes every <c>reference-catalog/v1</c> table digest and compares it
/// with the build-compiled <see cref="ReferenceCatalogSeed.Digests"/>. A fully verified snapshot is kept for the process lifetime (reference
/// data changes only with a release and its migration). A snapshot with a mismatch is kept only for <see cref="MismatchRetention"/> and then
/// reloaded, so a repaired database is picked up without serving the tampered rows meanwhile; a load failure is not cached at all.
/// </summary>
public sealed class ReferenceCatalogSnapshotProvider(IOrganizationCatalogueStore store, TimeProvider clock) : IReferenceCatalogSnapshotProvider, IDisposable
{
    public static readonly TimeSpan MismatchRetention = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim gate = new(1, 1);
    private ReferenceCatalogSnapshot? current;
    private DateTimeOffset loadedOn;

    public void Dispose() => gate.Dispose();

    public async Task<ReferenceCatalogSnapshot?> GetAsync(CancellationToken cancellationToken)
    {
        var snapshot = Volatile.Read(ref current);
        if (snapshot is not null && (snapshot.IsFullyVerified || clock.GetUtcNow() - loadedOn < MismatchRetention))
        {
            return snapshot;
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            snapshot = current;
            if (snapshot is not null && (snapshot.IsFullyVerified || clock.GetUtcNow() - loadedOn < MismatchRetention))
            {
                return snapshot;
            }

            ReferenceCatalogData data;
            try
            {
                data = await store.LoadReferenceCatalogAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return null;
            }

            snapshot = new ReferenceCatalogSnapshot(data, ReferenceCatalogSeed.Digests, ReferenceCatalogSeed.CatalogVersion);
            loadedOn = clock.GetUtcNow();
            Volatile.Write(ref current, snapshot);
            return snapshot;
        }
        finally
        {
            gate.Release();
        }
    }
}
