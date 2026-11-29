using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;

namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>
/// C12 review findings 3, 5, 7 and 9: the caller's exact readable projection of a record as the Authority decides it, shared by Resolve
/// (the readable-projection digest bound at submission and resume) and Bind (the digest recomputed, then exact equality of the manifest's
/// items and documents with it), and the Authority-held field classifications. The projection itself (pinned decisions) is computed in
/// ExportAuthorizationService.Publication.cs (ExpectedProjectionAsync), inside the caller's pin.
/// <list type="bullet">
/// <item>Complete projection (full read of the record): every field leaf of the head whose bound field is in the selection (all field
/// leaves for "all readable fields"), repeating-section values included.</item>
/// <item>Partial projection: the readable field leaves (<c>field_item#read</c> at the pinned decision) outside repeating sections whose
/// bound field is in the selection.</item>
/// <item>Documents (when requested): the current attachment leaves the caller may download (complete: all of them; partial: the share
/// document readability rule), whose bound file field is in the selection (all file fields for "all readable fields").</item>
/// </list>
/// A field leaf whose binding the selection or the projection needs but which has no Authority-held identity cannot be confirmed: the
/// projection fails closed (<c>ITEM_IDENTITY_UNCONFIRMED</c>).
/// </summary>
public sealed partial class ExportAuthorizationService
{
    /// <summary>SHA-256 over the canonical per-record projections (record id order): what Bind recomputes and compares (finding 9).</summary>
    internal static byte[] ReadableProjectionDigest(IEnumerable<ExpectedProjection> projections) => CanonicalJson.Digest(CanonicalJson.SerializeBytes(new ReadableProjectionDigestBody(
        "EnterpriseForms/ExportReadableProjection/v1",
        projections.OrderBy(p => p.FormRecordId).Select(p => new ReadableRecordProjection(p.FormRecordId, p.Complete,
            p.Items.Select(i => i.Kind.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + i.ItemId.ToString("D")).Order(StringComparer.Ordinal).ToList(),
            p.DocumentFields.Keys.Order().ToList())).ToList())));

    /// <summary>
    /// C12 review finding 5: the Authority-held classification of every field of the forms, from the latest registered published version
    /// that contains the field (a field removed from the layout keeps the classification it was last published with), never weaker than the
    /// organization's minimum field classification.
    /// </summary>
    internal static async Task<List<ExportFieldClassification>> ClassificationsAsync(IAuthorityScope scope, Guid organizationId, IEnumerable<Guid> forms, CancellationToken cancellationToken)
    {
        var floor = (await scope.FindProtectionPolicyAsync(organizationId, cancellationToken).ConfigureAwait(false))?.MinimumFieldClassification;
        var result = new List<ExportFieldClassification>();
        foreach (var form in forms)
        {
            var seen = new HashSet<Guid>();
            foreach (var version in (await scope.GetPublishedFormVersionsAsync(organizationId, form, cancellationToken).ConfigureAwait(false)).OrderByDescending(v => v.FormVersionNumber))
            {
                foreach (var entry in FieldSearchRules.ReadManifest(version).Where(e => seen.Add(e.FieldDefinitionId)))
                {
                    var classification = floor is not null && CommandPlanner.Rank(entry.FieldClassification) < CommandPlanner.Rank(floor) ? floor : entry.FieldClassification;
                    result.Add(new ExportFieldClassification(form, entry.FieldDefinitionId, entry.FieldDataType, classification, entry.ProtectionMode));
                }
            }
        }

        return result;
    }

    private sealed record ReadableProjectionDigestBody(string Domain, IReadOnlyList<ReadableRecordProjection> Records);

    private sealed record ReadableRecordProjection(Guid FormRecordId, bool CompleteProjection, IReadOnlyList<string> Items, IReadOnlyList<Guid> Documents);
}
