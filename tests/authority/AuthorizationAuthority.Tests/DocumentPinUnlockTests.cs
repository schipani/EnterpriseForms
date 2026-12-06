using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.Sessions;
using Xunit;
using W = AuthorizationAuthority.Tests.DocumentPinWorld;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a unlock invalidation (§5.10 with C-254's record challenge binding): every binding of the validity predicate, and the
/// end-to-end invalidations by logout, session expiry and idleness, a new session or organization switch, a PIN change, a policy change,
/// any ownership or sharing change (each advances the authorization revision), unprotect and re-protect, and expiry. The runbook revocation
/// and the record challenge change are covered in <see cref="DocumentPinKeyTests"/> and <see cref="DocumentPinVerificationTests"/>.
/// </summary>
public sealed class DocumentPinUnlockTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static readonly byte[] GateDigest = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    private sealed record Fixture(DocumentAccessUnlock Unlock, OrganizationAuthorizationState State, Guid User, AuthenticatedSession Session, DocumentSecurityRegistration Registration, long ChallengeVersion)
    {
        public byte[] Gate { get; init; } = GateDigest;

        public bool Valid => ContentService.IsDocumentUnlockValid(Unlock, State, User, Session, Registration, ChallengeVersion, Gate, Now);
    }

    private static Fixture Valid()
    {
        var org = Guid.CreateVersion7();
        var record = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var session = new AuthenticatedSession { AuthenticatedSessionId = Guid.CreateVersion7(), OrganizationId = org };
        var state = new OrganizationAuthorizationState { OrganizationId = org, AuthorizationRevision = 12 };
        var registration = new DocumentSecurityRegistration
        {
            OrganizationId = org, FormRecordId = record, FileAttachmentId = attachment, DocumentSecurityLevel = DocumentSecurityLevels.Protected,
            PinProtectionStateName = DocumentPinProtectionStateNames.Active, RegistrationRevision = 3, PinCredentialRevision = 2,
        };
        var unlock = new DocumentAccessUnlock
        {
            DocumentAccessUnlockId = Guid.CreateVersion7(), OrganizationId = org, FormRecordId = record, FileAttachmentId = attachment, AuthorityUserId = user,
            AuthenticatedSessionId = session.AuthenticatedSessionId, UnlockAuthorizationRevision = 12, UnlockPinCredentialRevision = 2, UnlockRegistrationRevision = 3,
            UnlockRecordChallengePolicyVersion = 4, UnlockRecordGateDigest = [.. GateDigest], UnlockCreatedOn = Now.AddMinutes(-1), UnlockExpiresOn = Now.AddMinutes(14),
        };
        return new Fixture(unlock, state, user, session, registration, 4);
    }

    private static bool ValidAfter(Action<Fixture> change)
    {
        var fixture = Valid();
        change(fixture);
        return fixture.Valid;
    }

    [Fact]
    public void TheValidityPredicateBindsEveryField()
    {
        Assert.True(Valid().Valid);

        Assert.False(ValidAfter(f => f.Unlock.OrganizationId = Guid.CreateVersion7()));
        Assert.False(ValidAfter(f => f.Unlock.FileAttachmentId = Guid.CreateVersion7()));
        Assert.False(ValidAfter(f => f.Unlock.FormRecordId = Guid.CreateVersion7()));
        Assert.False((Valid() with { User = Guid.CreateVersion7() }).Valid);
        Assert.False((Valid() with { Session = new AuthenticatedSession { AuthenticatedSessionId = Guid.CreateVersion7() } }).Valid);
        Assert.False(ValidAfter(f => f.State.AuthorizationRevision = 13));
        Assert.False(ValidAfter(f => f.Registration.PinCredentialRevision = 3));
        Assert.False(ValidAfter(f => f.Registration.RegistrationRevision = 4));
        Assert.False((Valid() with { ChallengeVersion = 5 }).Valid);
        // AI review m-1, m-2: the record gate binding (ancestor challenges, record security policies), and an unlock without one.
        Assert.False((Valid() with { Gate = [.. Enumerable.Repeat((byte)9, 32)] }).Valid);
        Assert.False(ValidAfter(f => f.Unlock.UnlockRecordGateDigest = null));
        Assert.False(ValidAfter(f => f.Registration.DocumentSecurityLevel = DocumentSecurityLevels.Secured));
        Assert.False(ValidAfter(f => f.Registration.PinProtectionStateName = DocumentPinProtectionStateNames.PinResetRequired));
        Assert.False(ValidAfter(f => f.Unlock.UnlockExpiresOn = Now));
        Assert.False(ValidAfter(f => f.Unlock.UnlockRevokedOn = Now));
        // A hostile row: an expiry beyond the longest allowed lifetime (30 minutes) is never valid.
        Assert.False(ValidAfter(f => f.Unlock.UnlockExpiresOn = f.Unlock.UnlockCreatedOn.AddMinutes(31)));
        Assert.True(ValidAfter(f => f.Unlock.UnlockExpiresOn = f.Unlock.UnlockCreatedOn.AddMinutes(30)));
    }

    [Fact]
    public async Task LogoutExpiryAndIdlenessEndTheSessionAndWithItTheUnlock()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();

        await w.VerifyAsync(doc);
        w.SessionOf(w.Owner).SessionRevokedOn = DateTimeOffset.UtcNow; // logout or session revocation
        Assert.Equal(DocumentSecurityErrorCodes.ReleaseSessionRequired, await w.RefusedAsync(() => w.ReleaseAsync(doc)));

        w.Sessions[w.Owner] = w.NewSession(w.Owner);
        await w.VerifyAsync(doc);
        w.SessionOf(w.Owner).SessionExpiresOn = DateTimeOffset.UtcNow.AddSeconds(-1); // session expiry
        Assert.Equal(DocumentSecurityErrorCodes.ReleaseSessionRequired, await w.RefusedAsync(() => w.ReleaseAsync(doc)));

        w.Sessions[w.Owner] = w.NewSession(w.Owner);
        await w.VerifyAsync(doc);
        w.SessionOf(w.Owner).SessionLastSeenOn = DateTimeOffset.UtcNow.AddHours(-2); // idle timeout
        Assert.Equal(DocumentSecurityErrorCodes.ReleaseSessionRequired, await w.RefusedAsync(() => w.ReleaseAsync(doc)));

        // A new sign-in (or a switch back from another organization) is a new session: no unlock carries over.
        w.Sessions[w.Owner] = w.NewSession(w.Owner);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
    }

    [Fact]
    public async Task TheUnlockExpires()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        await w.VerifyAsync(doc, lifetime: 5);
        var unlock = Assert.Single(w.Store.DocumentUnlocks);
        unlock.UnlockCreatedOn = DateTimeOffset.UtcNow.AddMinutes(-6);
        unlock.UnlockExpiresOn = DateTimeOffset.UtcNow.AddMinutes(-1);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
        Assert.Null((await w.StateAsync(doc)).CallerUnlockExpiresOn);
    }

    [Fact]
    public async Task AnySecurityCommandOfTheOrganizationInvalidatesEveryDocumentUnlock()
    {
        var w = await W.CreateAsync();
        var first = await w.AddDocumentAsync(fill: 5);
        var second = await w.AddDocumentAsync(fill: 6);
        w.Allow(w.Other);
        await w.VerifyAsync(first, W.Pin, w.Other);
        await w.VerifyAsync(first);

        // An owner command on another document (the PIN of the second document changes).
        await w.ChangePinAsync(second);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(first, user: w.Other)).RefusalReasonCode);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(first)).RefusalReasonCode);
        Assert.Null(w.Store.DocumentUnlocks.First().UnlockRevokedOn); // not revoked: it simply no longer matches the revision

        // An ownership or sharing change (modelled as the revision advance every such command makes).
        await w.VerifyAsync(first, W.Pin, w.Other);
        var share = w.H.Edge(ResourceTypeNames.FormRecord, w.Record, "shared_via", ResourceTypeNames.RecordShare, Guid.CreateVersion7());
        w.H.Remove(share);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(first, user: w.Other)).RefusalReasonCode);

        // An organization document security policy change by the organization owner.
        await w.VerifyAsync(first);
        w.H.Edge(ResourceTypeNames.Organization, w.Org, OrganizationRoleNames.OrganizationOwner, ResourceTypeNames.User, w.Owner);
        var policy = new SecurityCommandRequest(w.Org, SecurityCommandKind.UpdateDocumentSecurityPolicy, new ResourceRef(ResourceKind.Organization, w.Org), w.H.State.AuthorizationRevision,
            System.Text.Json.JsonSerializer.SerializeToElement(new UpdateDocumentSecurityPolicyPayload([DocumentSecurityLevels.Secured, DocumentSecurityLevels.Protected], DocumentSecurityLevels.Secured, 0,
                HumanCommandStepUpGate.SyntheticStepUpEvidence), Application.Common.CanonicalJson.Options));
        await w.Commands.SubmitAsync(ContributorWriteProtocolTests.Harness.Actor(w.Owner), policy, "policy-1", Guid.CreateVersion7(), TestContext.Current.CancellationToken);
        w.CatchUp();
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(first)).RefusalReasonCode);
    }

    [Fact]
    public async Task UnprotectAndReprotectRevokeTheUnlocksOfTheDocument()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        await w.VerifyAsync(doc);
        await w.UnprotectAsync(doc);
        Assert.True((await w.ReleaseAsync(doc)).Released); // Secured now
        await w.ProtectAsync(doc, W.OtherPin);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
        Assert.All(w.Store.DocumentUnlocks, u => Assert.NotNull(u.UnlockRevokedOn));
    }

    [Fact]
    public async Task AnUnlockFromBeforeAPinChangeStaysInvalidEvenIfTheRegistrationRowIsRolledBack()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        await w.VerifyAsync(doc);
        var registration = w.Registration(doc);
        var (verifier, salt, revision, credential) = (registration.PinSecretVerifier!.ToArray(), registration.PinHashSalt!.ToArray(), registration.RegistrationRevision, registration.PinCredentialRevision);
        var unlock = Assert.Single(w.Store.DocumentUnlocks);

        await w.ChangePinAsync(doc);
        // A hostile rollback of the registration row (and of the unlock's revocation) to the pre-change values.
        (registration.PinSecretVerifier, registration.PinHashSalt, registration.RegistrationRevision, registration.PinCredentialRevision) = (verifier, salt, revision, credential);
        unlock.UnlockRevokedOn = null;
        unlock.UnlockRevocationReason = null;

        // The unlock is bound to the authorization revision, which only moves forward.
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
    }
}
