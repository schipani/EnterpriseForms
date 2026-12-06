using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Keys;

namespace AuthorizationAuthority.Application.Features.DocumentSecurity;

/// <summary>
/// BL-DOCSEC-01 DS-2a operator plane (§5.9.1, §5.10): the idempotent K_pin provisioning ceremony for an organization that has no proven
/// PIN-protection key (organizations bootstrapped before DS-2a, or onboarded), and the recovery runbook's revocation of every live document
/// unlock of an organization. Both run under the organization lock and journal on the audit stream; neither signs caller-chosen bytes.
/// </summary>
public sealed class DocumentPinOperatorService(IAuthorityStore store, IIntegrityMacProvider macProvider, TimeProvider clock)
{
    public const string KeyProvisionedEvent = "DocumentPinKeyProvisioned";
    public const string KeyProvenEvent = "DocumentPinKeyProven";
    public const string UnlocksRevokedEvent = "DocumentUnlocksRevokedByRunbook";

    /// <summary>
    /// Provision (when absent), inspect and probe the organization's K_pin, then record it as proven. Idempotent: a key already proven and
    /// still proving changes nothing (<c>AlreadyProvisioned</c>). A registration of another provider, a paused key or a failed proof is refused
    /// and nothing changes.
    /// </summary>
    public async Task<DocumentPinKeyProvisioningResult> ProvisionKeyAsync(Guid organizationId, ProvisionDocumentPinKeyRequest request, string operatorName, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireReason(request.ChangeReason);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false, "organization not registered");
        var now = clock.GetUtcNow();
        var key = await scope.FindKeyRegistrationForUpdateAsync(organizationId, IntegrityKeyPurposes.DocumentPinVerifierV1, cancellationToken).ConfigureAwait(false);
        string eventKind;
        var already = false;
        if (key is null)
        {
            key = await DocumentPinKeys.ProvisionAndProveAsync(macProvider, organizationId, now, cancellationToken).ConfigureAwait(false);
            scope.AddKeyRegistration(key);
            eventKind = KeyProvisionedEvent;
        }
        else
        {
            if (!string.Equals(key.ProviderName, macProvider.ProviderName, StringComparison.Ordinal))
            {
                throw new AuthorityException(AuthorityErrorCodes.KeyUnavailable, 503, false, "the registration does not belong to the configured signing provider");
            }

            if (key.KeyUsagePaused)
            {
                throw new AuthorityException(AuthorityErrorCodes.KeyUnavailable, 503, false, "the PIN-protection key's usage is paused");
            }

            var check = await DocumentPinKeys.ProveAsync(macProvider, organizationId, key.ProviderKeyName, key.CurrentSigningKeyVersion, cancellationToken).ConfigureAwait(false);
            if (key.KeyCheckMac is { } recorded && key.KeyCheckKeyVersion == key.CurrentSigningKeyVersion
                && !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(recorded, check))
            {
                // AI review m-3: the provider's key is not the key that was proven (lost and recreated, or another key under the same name).
                // Re-proving it would make every existing verifier's correct PIN count as a failure: refused; the original key must be restored.
                throw new AuthorityException(AuthorityErrorCodes.OrganizationKeyNotProvisioned, 409, false, "the PIN-protection key differs from the key that was proven; restore the original key");
            }

            already = key.KeyProvenOn is not null && key.KeyCheckMac is not null && key.KeyCheckKeyVersion == key.CurrentSigningKeyVersion;
            eventKind = KeyProvenEvent;
            if (!already)
            {
                key.KeyProvenOn ??= now;
                DocumentPinKeys.RecordKeyCheck(key, key.CurrentSigningKeyVersion, check);
                key.KeyModifiedOn = now;
            }
        }

        if (!already)
        {
            AuditJournal.Append(scope, state, eventKind, new
            {
                organization_id = organizationId,
                key_purpose_name = key.KeyPurposeName,
                provider_name = key.ProviderName,
                provider_key_name = key.ProviderKeyName,
                current_signing_key_version = key.CurrentSigningKeyVersion,
                minimum_verification_key_version = key.MinimumVerificationKeyVersion,
                provider_key_version_reference = key.ProviderKeyVersionReference,
                key_check_key_version = key.KeyCheckKeyVersion,
                key_proven_on = key.KeyProvenOn,
                operator_workload = operatorName,
                change_reason = request.ChangeReason,
                correlation_id = correlationId,
            }, clock);
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new DocumentPinKeyProvisioningResult(organizationId, key.KeyPurposeName, key.ProviderName, key.ProviderKeyName, key.CurrentSigningKeyVersion, key.ProviderKeyVersionReference, key.KeyProvenOn!.Value, already);
    }

    /// <summary>The recovery runbook step (until G14's epoch exists): revokes every live document unlock of the organization, journalled with the count.</summary>
    public async Task<RevokeDocumentUnlocksResult> RevokeAllUnlocksAsync(Guid organizationId, RevokeDocumentUnlocksRequest request, string operatorName, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireReason(request.ChangeReason);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false, "organization not registered");
        var now = clock.GetUtcNow();
        var unlocks = await scope.DocumentSecurity.GetOrganizationUnrevokedUnlocksAsync(organizationId, cancellationToken).ConfigureAwait(false);
        foreach (var unlock in unlocks)
        {
            unlock.UnlockRevokedOn = now;
            unlock.UnlockRevocationReason = DocumentUnlockRevocationReasons.RecoveryRunbook;
        }

        AuditJournal.Append(scope, state, UnlocksRevokedEvent, new
        {
            organization_id = organizationId,
            revoked_unlock_count = unlocks.Count,
            unlock_revocation_reason = DocumentUnlockRevocationReasons.RecoveryRunbook,
            operator_workload = operatorName,
            change_reason = request.ChangeReason,
            correlation_id = correlationId,
        }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new RevokeDocumentUnlocksResult(organizationId, unlocks.Count, now);
    }

    private static void RequireReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 200 || reason.Any(char.IsControl))
        {
            throw AuthorityException.Invalid("a change reason of at most 200 printable characters is required");
        }
    }
}
