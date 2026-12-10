using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Application.Features.FieldSearch;
using AuthorizationAuthority.Application.Features.RecordChallenges;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Keys;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.RecordChallenges;
using AuthorizationAuthority.Domain.Features.Sessions;
using AuthorizationAuthority.Infrastructure.Faults;
using AuthorizationAuthority.Infrastructure.Signing;
using EnterpriseForms.Integrity.Canonical;
using Xunit;
using static AuthorizationAuthority.Tests.ContributorWriteFixtures;
using H = AuthorizationAuthority.Tests.ContributorWriteProtocolTests.Harness;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a test world: the real <see cref="ContentService"/> (writes through the contributor-write harness, reads with a SpiceDB
/// double that allows the record owner), the real <see cref="SecurityCommandService"/> with the synthetic step-up gate (Testing only), a proven
/// K_pin in an in-process <see cref="LocalHmacProvider"/> behind a switchable wrapper, and a fast deterministic stand-in for Argon2id that
/// counts evaluations and can be held (the real Argon2id is exercised by its own tests). Synthetic data only.
/// </summary>
internal sealed class DocumentPinWorld
{
    /// <summary>Test PINs (they satisfy the PIN rules). The secret-hygiene test scans everything for them.</summary>
    public const string Pin = "482915";
    public const string OtherPin = "730264";
    public const string WrongPin = "590417";

    public static readonly HumanCommandStepUpGate Gate = HumanCommandStepUpGate.Create(HumanCommandStepUpGate.SyntheticMode, "Testing", "TestIdentityProvider");

    private DocumentPinWorld(RecordChallengeOptions options, bool provisionKey)
    {
        PinMac = new SwitchableMac(new LocalHmacProvider());
        Derivation = new FastDerivation();
        HashingGate = new DocumentPinHashingGate(new RecordChallengeHashingLimiter(options), options);
        Crypto = new DocumentPinCrypto(PinMac, Derivation, HashingGate);
        H = new H(documentSecurityAvailability: DocumentSecurityAvailability.ProtectedDeployment, documentPinCrypto: Crypto);
        H.State.WithJournalDigest();
        if (provisionKey)
        {
            Key = DocumentPinKeys.ProvisionAndProveAsync(PinMac, H.Org, DateTimeOffset.UtcNow, CancellationToken.None).GetAwaiter().GetResult();
            Store.Keys.Add(Key);
        }

        var proxy = DispatchProxy.Create<ISpiceDbProjection, ContentHistoryTests.SpiceDb>();
        Spice = (ContentHistoryTests.SpiceDb)(object)proxy;
        Spice.Markers = org => TestProjection.MarkerFor(Store.Organizations.Single(o => o.OrganizationId == org));
        Allow(H.Owner);
        Reader = new ContentService(Store, H.Signer, TestProjection.Verifier(Store, proxy), new NoOpFaultInjector(), TimeProvider.System, H.Switch,
            documentSecurityAvailability: DocumentSecurityAvailability.ProtectedDeployment, documentPinCrypto: Crypto);
        Commands = new SecurityCommandService(Store, new NoOpFaultInjector(), TimeProvider.System, FieldSearchApprovalGate.Unavailable, humanCommandGate: Gate,
            documentSecurityAvailability: DocumentSecurityAvailability.ProtectedDeployment, documentPinCrypto: Crypto);
        Sessions[H.Owner] = NewSession(H.Owner);
        Sessions[H.Contributor] = NewSession(H.Contributor);
    }

    public H H { get; }

    public InMemoryAuthorityStore Store => H.Store;

    public Guid Org => H.Org;

    public Guid Record => H.Record;

    public Guid Owner => H.Owner;

    /// <summary>A second user of the organization (no share; given full read in a test with <see cref="Allow"/>).</summary>
    public Guid Other => H.Contributor;

    public SwitchableMac PinMac { get; }

    public FastDerivation Derivation { get; }

    public DocumentPinHashingGate HashingGate { get; }

    public DocumentPinCrypto Crypto { get; }

    public IntegrityKeyRegistration? Key { get; private set; }

    public ContentService Reader { get; }

    public SecurityCommandService Commands { get; }

    public ContentHistoryTests.SpiceDb Spice { get; }

    public Dictionary<Guid, string> Sessions { get; } = [];

    /// <summary>The documents added to the record so far (rewritten with every content write so none is removed by accident).</summary>
    public List<Row> Documents { get; } = [];

    public List<AuthorityException> Refusals { get; } = [];

    public static async Task<DocumentPinWorld> CreateAsync(bool provisionKey = true, int verifyRequestsPerMinute = 120, int hashingConcurrency = 16, int hashingWaitMilliseconds = 1000,
        PublishedDocumentSecuritySettings? settings = null)
    {
        var world = new DocumentPinWorld(new RecordChallengeOptions { HashingConcurrencyLimit = hashingConcurrency, HashingWaitMilliseconds = hashingWaitMilliseconds, VerifyRequestsPerMinute = verifyRequestsPerMinute },
            provisionKey);
        await world.H.CreatedAsync();
        world.Publish(1, settings);
        return world;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Publish(int number, PublishedDocumentSecuritySettings? settings) =>
        Store.PublishedVersions.Add(new PublishedFormVersion
        {
            PublishedFormVersionId = Guid.CreateVersion7(),
            OrganizationId = Org,
            FormDefinitionId = Ids.Form,
            FormVersionNumber = number,
            LayoutDigest = new byte[32],
            FieldManifestJson = FieldSearchRules.WriteManifest([new PublishedFieldEntry(Ids.DocumentField, "File", "Confidential", "ApplicationEncrypted", "Documents", DocumentSecurity: settings)]),
            RegisteredOn = DateTimeOffset.UtcNow,
        });

    public void Allow(Guid user)
    {
        Spice.Allowed.Add(("read", user.ToString("D")));
        Spice.Allowed.Add(("discover", user.ToString("D")));
    }

    public string NewSession(Guid user)
    {
        var digest = RandomNumberGenerator.GetBytes(32);
        var binding = Store.Bindings.Single(b => b.OrganizationId == Org && b.AuthorityUserId == user);
        Store.Sessions.Add(new AuthenticatedSession
        {
            AuthenticatedSessionId = Guid.CreateVersion7(), OrganizationId = Org, IdentityBindingId = binding.IdentityBindingId, SessionSecretDigest = digest,
            SessionCreatedOn = DateTimeOffset.UtcNow, SessionExpiresOn = DateTimeOffset.UtcNow.AddHours(8), SessionLastSeenOn = DateTimeOffset.UtcNow,
            SessionIdleTimeoutSeconds = 1800, CreatedByWorkloadName = "test",
        });
        return Convert.ToBase64String(digest);
    }

    /// <summary>A further user of the organization with a binding, a live session and full read (for multi-user throttling).</summary>
    public Guid AddUser()
    {
        var user = Guid.CreateVersion7();
        Store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = Org, AuthorityUserId = user, IdentityIssuerUri = "https://issuer.test", IdentitySubjectIdentifier = user.ToString("D"), IdentityBindingEnabled = true });
        Sessions[user] = NewSession(user);
        Allow(user);
        return user;
    }

    /// <summary>Makes the record challenged at <paramref name="version"/> and gives <paramref name="user"/> a record unlock of that version in its session.</summary>
    public void Challenge(long version, Guid? user = null)
    {
        var challenge = Store.RecordChallenges.SingleOrDefault(c => c.FormRecordId == Record);
        if (challenge is null)
        {
            Store.RecordChallenges.Add(challenge = new RecordAccessChallenge
            {
                RecordAccessChallengeId = Guid.CreateVersion7(), OrganizationId = Org, FormRecordId = Record, ChallengeSecretHash = new byte[32], ChallengeHashSalt = new byte[16],
                ChallengeHashParametersVersion = 1, IsChallengeEnabled = true, UnlockLifetimeMinutes = 15,
            });
        }

        challenge.ChallengePolicyVersion = version;
        if (user is { } unlocked)
        {
            Store.RecordUnlocks.Add(new RecordAccessUnlock
            {
                RecordAccessUnlockId = Guid.CreateVersion7(), OrganizationId = Org, FormRecordId = Record, AuthorityUserId = unlocked, AuthenticatedSessionId = SessionOf(unlocked).AuthenticatedSessionId,
                ChallengePolicyVersion = version, UnlockAuthorizationRevision = H.State.AuthorizationRevision, UnlockIssuedOn = DateTimeOffset.UtcNow, UnlockExpiresOn = DateTimeOffset.UtcNow.AddMinutes(15),
            });
        }
    }

    public AuthenticatedSession SessionOf(Guid user) => Store.Sessions.Single(s => s.SessionSecretDigest.SequenceEqual(Convert.FromBase64String(Sessions[user])));

    public VerifiedActor Actor(Guid? user = null) => H.Actor(user ?? Owner) with { DelegatedSessionDigestBase64 = Sessions[user ?? Owner] };

    /// <summary>Every journal entry delivered (the shared read gate needs a delivered content checkpoint).</summary>
    public void Anchor()
    {
        foreach (var entry in Store.Journal)
        {
            entry.ArchiveDeliveryState = ArchiveDeliveryStates.Anchored;
        }
    }

    /// <summary>The projection catches up with the committed authorization revision (as the projector does after a security command).</summary>
    public void CatchUp() => H.State.ProjectionAppliedRevision = H.State.AuthorizationRevision;

    public static Row Doc(DocumentPinWorld w, Guid id, byte fill = 9, int version = 1) =>
        Attachment(w.Org, w.Record, id, "objects/" + id.ToString("N") + "/" + version)
            .With("plaintext_sha256", RowValue.Bytes(Fill(32, fill))).With("plaintext_size_bytes", RowValue.Int64(1000))
            .With("version_number", RowValue.Int32(version)).With("scan_verdict", RowValue.Text("Clean")).With("field_definition_id", RowValue.Uuid(Ids.DocumentField));

    public Task<ContentRevision> WriteAsync() => H.WriteAsync(Owner, [.. H.Rows(), .. Documents], withCurrent: true);

    public Task<DocumentAttachmentIntentResult> RegisterAsync(RegisterDocumentIntentRequest request, Guid? user = null, bool withSession = true) =>
        H.Service.RegisterDocumentIntentAsync(withSession ? Actor(user) : H.Actor(user ?? Owner), request, Guid.CreateVersion7(), Ct);

    public RegisterDocumentIntentRequest NewIntent(string? level = DocumentSecurityLevels.Protected, string? pin = Pin) =>
        new(Org, Record, Ids.DocumentField, DocumentIntentKinds.NewDocument, 1000, "upload-" + Guid.NewGuid().ToString("N")[..8], level, DocumentPin: pin);

    public RegisterDocumentIntentRequest ReplacementIntent(Guid attachment) =>
        new(Org, Record, Ids.DocumentField, DocumentIntentKinds.Replacement, 1000, "replace-" + Guid.NewGuid().ToString("N")[..8], ReplacesFileAttachmentId: attachment);

    public async Task BindAsync(DocumentAttachmentIntentResult intent, byte fill, Guid? user = null) =>
        await H.Service.BindDocumentIntentContentAsync(H.Actor(user ?? Owner), new BindDocumentIntentContentRequest(Org, intent.DocumentAttachmentIntentId, intent.IntentTokenBase64!,
            Convert.ToHexStringLower(Fill(32, fill))), Guid.CreateVersion7(), Ct);

    /// <summary>A new document through an intent and Commit (Protected with <paramref name="pin"/> by default); returns its attachment id.</summary>
    public async Task<Guid> AddDocumentAsync(string level = DocumentSecurityLevels.Protected, string? pin = Pin, byte fill = 5)
    {
        var intent = await RegisterAsync(NewIntent(level, level == DocumentSecurityLevels.Protected ? pin : null));
        await BindAsync(intent, fill);
        Documents.Add(Doc(this, intent.FileAttachmentId, fill));
        await WriteAsync();
        return intent.FileAttachmentId;
    }

    public DocumentSecurityRegistration Registration(Guid attachment) => Store.DocumentRegistrations.Single(r => r.FileAttachmentId == attachment);

    public Task<DocumentUnlockResult> VerifyAsync(Guid attachment, string? pin = Pin, Guid? user = null, int? lifetime = null)
    {
        Anchor();
        return Reader.VerifyDocumentPinAsync(Actor(user), new VerifyDocumentPinRequest(Org, Record, attachment, pin, lifetime), Guid.CreateVersion7(), Ct);
    }

    public Task<DocumentContentReleaseDecision> ReleaseAsync(Guid attachment, string purpose = DocumentContentReleasePurposes.InteractiveDownload, Guid? user = null, Guid? export = null)
    {
        Anchor();
        return Reader.AuthorizeDocumentContentReleaseAsync(Actor(user), new AuthorizeDocumentContentReleaseRequest(Org, Record, attachment, purpose, null, export), Guid.CreateVersion7(), Ct);
    }

    public Task<DocumentPinState> StateAsync(Guid attachment, Guid? user = null)
    {
        Anchor();
        return Reader.GetDocumentPinStateAsync(Actor(user), Org, Record, attachment, Guid.CreateVersion7(), Ct);
    }

    public async Task<string> RefusedAsync(Func<Task> action)
    {
        var refusal = await Assert.ThrowsAsync<AuthorityException>(action);
        Refusals.Add(refusal);
        return refusal.ErrorCode;
    }

    // ---- owner commands ----

    public SecurityCommandRequest Command(SecurityCommandKind kind, object payload) =>
        new(Org, kind, new ResourceRef(ResourceKind.FormRecord, Record), H.State.AuthorizationRevision, JsonSerializer.SerializeToElement(payload, CanonicalJson.Options));

    public async Task<OperationStatus> SubmitAsync(SecurityCommandKind kind, object payload, Guid? user = null, string? key = null)
    {
        var status = await Commands.SubmitAsync(H.Actor(user ?? Owner), Command(kind, payload), key ?? "pin-" + Guid.NewGuid().ToString("N")[..12], Guid.CreateVersion7(), Ct);
        CatchUp();
        return status;
    }

    public Task<OperationStatus> ProtectAsync(Guid attachment, string? pin = Pin, long? expected = null, string? stepUp = HumanCommandStepUpGate.SyntheticStepUpEvidence, Guid? user = null, string? key = null) =>
        SubmitAsync(SecurityCommandKind.ProtectDocument, new DocumentPinCommandPayload(attachment, pin, expected ?? RegistrationRevision(attachment), stepUp), user, key);

    public Task<OperationStatus> ChangePinAsync(Guid attachment, string? pin = OtherPin, long? expected = null, Guid? user = null, string? key = null) =>
        SubmitAsync(SecurityCommandKind.ChangeDocumentPin, new DocumentPinCommandPayload(attachment, pin, expected ?? RegistrationRevision(attachment), HumanCommandStepUpGate.SyntheticStepUpEvidence), user, key);

    public Task<OperationStatus> UnprotectAsync(Guid attachment, long? expected = null, Guid? user = null) =>
        SubmitAsync(SecurityCommandKind.UnprotectDocument, new UnprotectDocumentPayload(attachment, expected ?? RegistrationRevision(attachment), HumanCommandStepUpGate.SyntheticStepUpEvidence), user);

    public Task<OperationStatus> ReadmitAsync(Guid attachment, Guid readmitted, long? expected = null, Guid? user = null) =>
        SubmitAsync(SecurityCommandKind.ReadmitDocumentPinUser, new ReadmitDocumentPinUserPayload(attachment, readmitted, expected ?? RegistrationRevision(attachment), HumanCommandStepUpGate.SyntheticStepUpEvidence), user);

    public long RegistrationRevision(Guid attachment) => Store.DocumentRegistrations.SingleOrDefault(r => r.FileAttachmentId == attachment)?.RegistrationRevision ?? 0;

    /// <summary>Moves the user's window counters and lockouts an hour back (as if the lockout had elapsed); blocks and consecutive counts stay.</summary>
    public void ElapseWindows()
    {
        foreach (var row in Store.DocumentPinAttempts.Where(a => a.AttemptScopeName != DocumentPinAttemptScopes.UserDocumentConsecutive))
        {
            row.AttemptWindowStartedOn -= TimeSpan.FromHours(2);
            row.AttemptLastFailureOn -= TimeSpan.FromHours(2);
            row.AttemptLockoutUntil = row.AttemptLockoutUntil is { } until ? until - TimeSpan.FromHours(2) : null;
        }
    }

    public int Failures(string scope, Guid user, Guid? lineage = null) =>
        Store.DocumentPinAttempts.Where(a => a.AttemptScopeName == scope && a.AuthorityUserId == user && (lineage is null || a.PinProtectionLineageId == lineage)).Sum(a => a.AttemptFailureCount);

    public List<SecurityJournalEntry> Audit(string kind) => Store.Journal.Where(e => e.JournalStreamName == JournalStreamNames.Audit && e.JournalEventKind == kind).ToList();

    /// <summary>
    /// A fast deterministic stand-in for Argon2id (SHA-256 over salt ‖ PIN): counts derivations, can be made to fail, and can hold every
    /// derivation until released (to keep evaluations in flight).
    /// </summary>
    internal sealed class FastDerivation : IDocumentPinSecretDerivation
    {
        private int calls;

        public int Calls => Volatile.Read(ref calls);

        /// <summary>When set, every derivation waits for one release of this semaphore (tests release them one at a time).</summary>
        public SemaphoreSlim? Hold { get; set; }

        public bool Fail { get; set; }

        /// <summary>Throws after the reservation was committed (a crash of the evaluating process: the attempt stays counted).</summary>
        public bool Crash { get; set; }

        public int CurrentParametersVersion => 1;

        public int SaltLength => 16;

        public int OutputLength => 32;

        public bool TryDerive(string pin, ReadOnlySpan<byte> salt, int parametersVersion, Span<byte> destination)
        {
            Interlocked.Increment(ref calls);
            Hold?.Wait(TimeSpan.FromSeconds(30));
            if (Crash)
            {
                throw new InvalidOperationException("simulated crash during the evaluation");
            }

            if (Fail || parametersVersion != 1 || salt.Length != 16 || destination.Length != 32)
            {
                return false;
            }

            var input = new byte[16 + Encoding.UTF8.GetByteCount(pin)];
            salt.CopyTo(input);
            Encoding.UTF8.GetBytes(pin, input.AsSpan(16));
            SHA256.HashData(input, destination);
            CryptographicOperations.ZeroMemory(input);
            return true;
        }
    }

    /// <summary>The K_pin provider with an outage switch (sign and verify throw <see cref="IntegrityProviderUnavailableException"/>).</summary>
    internal sealed class SwitchableMac(LocalHmacProvider inner) : IIntegrityMacProvider
    {
        /// <summary>Settable: a test replaces it with a new provider to model a lost or recreated K_pin (AI review m-3).</summary>
        public LocalHmacProvider Inner { get; set; } = inner;

        public bool Down { get; set; }

        /// <summary>Signing fails (unavailable) while verification still works (AI review m-5: a re-computation that cannot be signed).</summary>
        public bool SignDown { get; set; }

        /// <summary>Vault Transit semantics for a key that is no longer the proven one: every verification answers <c>valid=false</c> (AI review m-3).</summary>
        public bool AnswerInvalid { get; set; }

        public int Signs { get; private set; }

        private int verifies;

        /// <summary>Every verification call (N1: the provider calls of a correct and of a wrong PIN are compared).</summary>
        public int Verifies => Volatile.Read(ref verifies);

        /// <summary>
        /// Re-review N1: key versions the provider no longer accepts while the others still work (Vault: a version below
        /// <c>min_decryption_version</c>, answered with an error; an HSM: an unknown version). The refusal is
        /// <see cref="IntegrityProviderUnavailableException"/> when <see cref="RefuseAsUnavailable"/> is set, otherwise
        /// <see cref="CryptographicException"/>.
        /// </summary>
        public HashSet<int> RefusedVersions { get; } = [];

        public bool RefuseAsUnavailable { get; set; }

        public string ProviderName => Inner.ProviderName;

        private void RequireAccepted(IntegrityKeyReference keyReference)
        {
            if (RefusedVersions.Contains(keyReference.KeyVersion))
            {
                throw RefuseAsUnavailable ? new IntegrityProviderUnavailableException("test: version refused") : new CryptographicException("test: version refused");
            }
        }

        public Task<IntegrityMacResult> SignAsync(IntegrityKeyReference keyReference, ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken)
        {
            Signs++;
            if (Down || SignDown)
            {
                throw new IntegrityProviderUnavailableException("test outage");
            }

            RequireAccepted(keyReference);
            return Inner.SignAsync(keyReference, canonicalPayload, cancellationToken);
        }

        public Task<bool> VerifyAsync(IntegrityKeyReference keyReference, ReadOnlyMemory<byte> canonicalPayload, ReadOnlyMemory<byte> expectedMac, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref verifies);
            if (Down)
            {
                throw new IntegrityProviderUnavailableException("test outage");
            }

            RequireAccepted(keyReference);
            return AnswerInvalid ? Task.FromResult(false) : Inner.VerifyAsync(keyReference, canonicalPayload, expectedMac, cancellationToken);
        }

        public Task<int> ProvisionKeyAsync(Guid organizationId, string keyPurpose, string providerKeyName, CancellationToken cancellationToken) =>
            Down ? throw new IntegrityProviderUnavailableException("test outage") : Inner.ProvisionKeyAsync(organizationId, keyPurpose, providerKeyName, cancellationToken);

        public Task<(bool Ready, string Detail)> ProbeAsync(CancellationToken cancellationToken) => Inner.ProbeAsync(cancellationToken);

        public Task<IntegrityKeyInspection> InspectKeyAsync(string providerKeyName, CancellationToken cancellationToken) =>
            Down ? throw new IntegrityProviderUnavailableException("test outage") : Inner.InspectKeyAsync(providerKeyName, cancellationToken);
    }
}
