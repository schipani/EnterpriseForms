using System.Reflection;
using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Application.Features.SearchIndex;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Domain.Features.Sessions;
using AuthorizationAuthority.Infrastructure.Signing;
using EnterpriseForms.Integrity.Exports;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C12 WP1: an Authority world for the export-authorization service. Everything the service decides from is an Authority fact set
/// here directly (registry, heads, manifest commits and leaves, item identities, parent edges, published versions, sessions) plus a
/// SpiceDB stand-in that answers checks from <see cref="Allowed"/> and records every check it was asked.
/// </summary>
internal sealed class ExportWorld : IDisposable
{
    public const string Issuer = "https://issuer.test";
    public const string ExportKeyName = "export-manifest-seal-v1";

    public Guid Org { get; } = Guid.CreateVersion7();
    public Guid OtherOrg { get; } = Guid.CreateVersion7();
    public Guid Owner { get; } = Guid.CreateVersion7();
    public Guid Reader { get; } = Guid.CreateVersion7();
    public Guid Other { get; } = Guid.CreateVersion7();
    public Guid FormA { get; } = Guid.CreateVersion7();
    public Guid FormB { get; } = Guid.CreateVersion7();
    public Guid FieldA1 { get; } = Guid.CreateVersion7();
    public Guid FieldA2 { get; } = Guid.CreateVersion7();
    public Guid FieldB1 { get; } = Guid.CreateVersion7();

    /// <summary>The file fields of the two forms (the attachments of <see cref="AddRecord"/> are bound to them).</summary>
    public Guid FileA { get; } = Guid.CreateVersion7();

    public Guid FileB { get; } = Guid.CreateVersion7();

    public InMemoryAuthorityStore Store { get; } = new();
    public Spice SpiceDb { get; }
    public ExportAuthorizationOptions Options { get; } = new();
    public HumanCommandStepUpGate StepUp { get; set; } = HumanCommandStepUpGate.Create(HumanCommandStepUpGate.SyntheticMode, "Testing", "TestIdentityProvider");
    public ECDsa SealKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public ExportManifestSealOptions SealOptions { get; }
    public ExportManifestVerifier SealVerifier { get; }
    public ExportManifestSigningGate SealGate { get; }
    public Dictionary<Guid, byte[]> Sessions { get; } = [];
    public Dictionary<Guid, RecordFacts> Records { get; } = [];

    private readonly ProjectionIntegrityVerifier verifier;

    /// <summary>The projection verifier over the SpiceDB stand-in (for other Authority services of the same world).</summary>
    public ProjectionIntegrityVerifier Verifier => verifier;

    public ExportWorld()
    {
        var proxy = DispatchProxy.Create<ISpiceDbProjection, Spice>();
        SpiceDb = (Spice)(object)proxy;
        SpiceDb.Markers = org => TestProjection.MarkerFor(Store.Organizations.Single(o => o.OrganizationId == org));
        verifier = TestProjection.Verifier(Store, proxy);
        foreach (var org in new[] { Org, OtherOrg })
        {
            Store.Organizations.Add(new OrganizationAuthorizationState { OrganizationId = org, AuthorizationRevision = 7, ProjectionAppliedRevision = 7, ProjectionZedToken = "zed-7", CheckpointEnforcementModeName = CheckpointEnforcementModes.Asynchronous }.WithJournalDigest());
        }

        foreach (var user in new[] { Owner, Reader, Other })
        {
            AddUser(Org, user);
        }

        foreach (var form in new[] { FormA, FormB })
        {
            Store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = form, ResourceLifecycleState = ResourceLifecycleStates.Active });
        }

        Store.PublishedVersions.Add(Version(FormA, [new(FieldA1, "String", "Public", "Standard", "Surname"), new(FieldA2, "String", "Confidential", "ApplicationEncrypted", "Notes"), new(FileA, "File", "Confidential", "ApplicationEncrypted", "Evidence")]));
        Store.PublishedVersions.Add(Version(FormB, [new(FieldB1, "String", "Internal", "Standard", "Street"), new(FileB, "File", "Confidential", "ApplicationEncrypted", "Photos")]));

        var pkcs8 = Convert.ToBase64String(SealKey.ExportPkcs8PrivateKey());
        SealOptions = new ExportManifestSealOptions
        {
            Provider = ExportManifestSealProviderKind.LocalDevelopment,
            SigningKeyName = ExportKeyName,
            SigningKeyVersion = 1,
            LocalPrivateKeyPkcs8Base64 = pkcs8,
            PinnedKeys = [new PinnedExportSealKey { KeyName = ExportKeyName, KeyVersion = 1, SubjectPublicKeyInfoBase64 = Convert.ToBase64String(SealKey.ExportSubjectPublicKeyInfo()) }],
        };
        SealVerifier = new ExportManifestVerifier(SealOptions);
        var signer = new ExportManifestSigner(new LocalSearchSealSigner(new SearchSealOptions { SigningKeyName = ExportKeyName, SigningKeyVersion = 1, LocalPrivateKeyPkcs8Base64 = pkcs8 }));
        SealGate = new ExportManifestSigningGate(signer, SealVerifier);
    }

    public ExportAuthorizationService Service => new(Store, verifier, TimeProvider.System, Options, StepUp, SealGate, SealVerifier);

    public OrganizationAuthorizationState State => Store.Organizations.Single(o => o.OrganizationId == Org);

    public static VerifiedActor Actor(Guid user) => new(Issuer, user.ToString("D"), "enterpriseforms-api");

    public string SessionOf(Guid user) => Convert.ToBase64String(Sessions[user]);

    /// <summary>Adds a second live session for the user and returns its digest (base64).</summary>
    public string NewSession(Guid user, Guid? organizationId = null)
    {
        var digest = RandomNumberGenerator.GetBytes(32);
        var binding = Store.Bindings.Single(b => b.OrganizationId == (organizationId ?? Org) && b.AuthorityUserId == user);
        Store.Sessions.Add(new AuthenticatedSession
        {
            AuthenticatedSessionId = Guid.CreateVersion7(),
            OrganizationId = organizationId ?? Org,
            IdentityBindingId = binding.IdentityBindingId,
            SessionSecretDigest = digest,
            SessionCreatedOn = DateTimeOffset.UtcNow,
            SessionExpiresOn = DateTimeOffset.UtcNow.AddHours(8),
            SessionLastSeenOn = DateTimeOffset.UtcNow,
            SessionIdleTimeoutSeconds = 1800,
            CreatedByWorkloadName = "test",
        });
        return Convert.ToBase64String(digest);
    }

    public void AddUser(Guid organizationId, Guid user)
    {
        Store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = organizationId, AuthorityUserId = user, IdentityIssuerUri = Issuer, IdentitySubjectIdentifier = user.ToString("D"), IdentityBindingEnabled = true });
        var session = NewSession(user, organizationId);
        if (organizationId == Org)
        {
            Sessions[user] = Convert.FromBase64String(session);
        }
    }

    public void Allow(string type, Guid id, string permission, Guid user) => SpiceDb.Allowed.Add((type, id.ToString("D"), permission, user.ToString("D")));

    public void Deny(string type, Guid id, string permission, Guid user) => SpiceDb.Allowed.Remove((type, id.ToString("D"), permission, user.ToString("D")));

    public void AllowExport(Guid form, Guid user) => Allow(ResourceTypeNames.FormDefinition, form, ExportAuthorizationService.ExportRecordsPermission, user);

    /// <summary>
    /// A record of <paramref name="form"/> with accepted content: two commits (an earlier one holding attachment version 1, the head
    /// holding version 2), a header leaf, one field value leaf per field and the attachment leaf; discover and read for the owner.
    /// </summary>
    public RecordFacts AddRecord(Guid form, Guid? parent = null, bool withAttachment = true, bool withContent = true, Guid? organizationId = null)
    {
        var org = organizationId ?? Org;
        var record = Guid.CreateVersion7();
        Store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = org, ResourceTypeName = ResourceTypeNames.FormRecord, ResourceEntityId = record, ParentResourceEntityId = form, ResourceLifecycleState = ResourceLifecycleStates.Active });
        var facts = new RecordFacts(record, form, parent);
        if (withContent)
        {
            var earlier = new RecordManifestCommit { RecordManifestCommitId = Guid.CreateVersion7(), OrganizationId = org, FormRecordId = record, CommittedOperationId = Guid.CreateVersion7(), CommittedContentRevision = 1, ManifestRootDigest = RandomNumberGenerator.GetBytes(32), ManifestLeafCount = 2 };
            var head = new RecordManifestCommit { RecordManifestCommitId = Guid.CreateVersion7(), OrganizationId = org, FormRecordId = record, CommittedOperationId = Guid.CreateVersion7(), CommittedContentRevision = 2, ManifestRootDigest = RandomNumberGenerator.GetBytes(32) };
            Store.Commits.Add(earlier);
            Store.Commits.Add(head);
            var position = 0;
            void Leaf(RecordManifestCommit commit, byte kind, Guid item, int? version = null) => Store.ManifestLeaves.Add(new RecordManifestLeaf
            {
                RecordManifestLeafId = Guid.CreateVersion7(), RecordManifestCommitId = commit.RecordManifestCommitId, ManifestLeafPosition = position++, ManifestItemKindCode = kind, ManifestItemId = item,
                AttachmentVersionNumber = version, ManifestItemKey = [], CanonicalPayloadDigest = new byte[32], RowSignature = new byte[32], ManifestLeafDigest = new byte[32],
            });
            Leaf(earlier, (byte)ManifestItemKind.RecordHeader, record);
            Leaf(head, (byte)ManifestItemKind.RecordHeader, record);
            foreach (var field in form == FormA ? new[] { FieldA1, FieldA2 } : [FieldB1])
            {
                var item = Guid.CreateVersion7();
                facts.Items.Add((item, field));
                Leaf(head, (byte)ManifestItemKind.FieldValue, item);
                Store.ItemIdentities.Add(new ContentItemIdentity { ContentItemIdentityId = Guid.CreateVersion7(), ManifestItemId = item, OrganizationId = org, FormRecordId = record, ManifestItemKindCode = (byte)ManifestItemKind.FieldValue, BoundFieldDefinitionId = field, FirstCommittedOperationId = head.CommittedOperationId });
            }

            if (withAttachment)
            {
                facts.AttachmentId = Guid.CreateVersion7();
                Leaf(earlier, (byte)ManifestItemKind.Attachment, facts.AttachmentId.Value, 1);
                Leaf(head, (byte)ManifestItemKind.Attachment, facts.AttachmentId.Value, 2);
                Store.ItemIdentities.Add(new ContentItemIdentity { ContentItemIdentityId = Guid.CreateVersion7(), ManifestItemId = facts.AttachmentId.Value, OrganizationId = org, FormRecordId = record, ManifestItemKindCode = (byte)ManifestItemKind.Attachment, BoundFieldDefinitionId = form == FormA ? FileA : FileB, FirstCommittedOperationId = earlier.CommittedOperationId });
            }

            head.ManifestLeafCount = Store.ManifestLeaves.Count(l => l.RecordManifestCommitId == head.RecordManifestCommitId);
            facts.Head = head;
            Store.Heads.Add(new RecordContentHead { RecordContentHeadId = Guid.CreateVersion7(), OrganizationId = org, FormRecordId = record, CommittedContentRevision = 2, CommittedOperationId = head.CommittedOperationId, CurrentRecordManifestCommitId = head.RecordManifestCommitId, CommittedManifestRoot = head.ManifestRootDigest, SignatureKeyVersion = 1 });
        }
        else
        {
            Store.Heads.Add(new RecordContentHead { RecordContentHeadId = Guid.CreateVersion7(), OrganizationId = org, FormRecordId = record, CommittedManifestRoot = new byte[32], SignatureKeyVersion = 1 });
        }

        if (parent is { } parentId)
        {
            Store.Edges.Add(new AuthorityRelationshipEdge { AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = org, ResourceTypeName = ResourceTypeNames.FormRecord, ResourceEntityId = record, RelationshipName = "parent", SubjectTypeName = ResourceTypeNames.FormRecord, SubjectEntityId = parentId });
        }

        if (org == Org)
        {
            Allow(ResourceTypeNames.FormRecord, record, "discover", Owner);
            Allow(ResourceTypeNames.FormRecord, record, "read", Owner);
        }

        Records[record] = facts;
        return facts;
    }

    public ExportScopeRequest FormScope(string mode, Guid? job = null, Guid? form = null, bool related = false, bool documents = true, string format = ExportFormatsNames.JsonArchive, Guid? user = null, IReadOnlyList<Guid>? fields = null) =>
        new(Org, SessionOf(user ?? Owner), mode, mode == ExportResolveModes.Preview ? null : job ?? Guid.CreateVersion7(), "AuthorizedProjection", format, "Form", form ?? FormA, null, related, documents, fields, "America/Toronto",
            mode == ExportResolveModes.Preview ? null : HumanCommandStepUpGate.SyntheticStepUpEvidence);

    public ExportScopeRequest ListScope(string mode, IReadOnlyList<Guid> records, Guid? job = null, bool related = false, Guid? user = null) =>
        new(Org, SessionOf(user ?? Owner), mode, mode == ExportResolveModes.Preview ? null : job ?? Guid.CreateVersion7(), "AuthorizedProjection", ExportFormatsNames.JsonArchive, "RecordList", null, records, related, true, null, "America/Toronto",
            mode == ExportResolveModes.Preview ? null : HumanCommandStepUpGate.SyntheticStepUpEvidence);

    /// <summary>A manifest that states exactly the Authority's facts for <paramref name="resolution"/> as <paramref name="user"/> may read them.</summary>
    public ExportManifestV1 Manifest(ExportScopeResolution resolution, Guid user, bool documents = true, bool completeProjection = true)
    {
        var records = resolution.Records.Select(r =>
        {
            var facts = Records[r.FormRecordId];
            var children = resolution.Records.Where(c => c.ParentFormRecordId == r.FormRecordId).Select(c => c.FormRecordId).ToList();
            var docs = documents && facts.AttachmentId is { } attachment ? new List<ExportManifestDocumentReferenceV1> { new(attachment, 2) } : [];
            return new ExportManifestRecordV1(r.FormRecordId, r.FormDefinitionId, Guid.CreateVersion7(), r.CommittedContentRevision, r.CommittedOperationId,
                completeProjection ? Convert.ToHexStringLower(facts.Head!.ManifestRootDigest) : null, completeProjection ? facts.Head!.ManifestLeafCount : null,
                facts.Items.Select(i => new ExportManifestItemV1("FieldValue", i.ItemId, i.FieldId, null)).ToList(), docs, children);
        }).ToList();
        var fieldIds = records.SelectMany(r => r.Items.Select(i => i.FieldDefinitionId))
            .Concat(records.Where(r => r.Documents.Count > 0).Select(r => r.FormDefinitionId == FormA ? FileA : FileB)).Distinct().ToList();
        var fields = Store.PublishedVersions.SelectMany(v => FieldSearchRules.ReadManifest(v).Select(f => (v.FormDefinitionId, f))).Where(x => fieldIds.Contains(x.f.FieldDefinitionId))
            .Select(x => new ExportManifestFieldV1(x.f.FieldDefinitionId, x.FormDefinitionId, x.f.FieldLabel, x.f.FieldDataType, x.f.FieldClassification)).ToList();
        var documentList = records.SelectMany(r => r.Documents.Select(d => new ExportManifestDocumentV1(d.FileAttachmentId, d.VersionNumber, r.FormRecordId, "application/pdf", 10, new string('a', 64)))).ToList();
        var entries = records.Select(r => new ExportManifestEntryV1($"records/{r.FormRecordId:D}.json", new string('b', 64), 100)).ToList();
        return new ExportManifestV1(1, resolution.ExportJobId!.Value, Org, "AuthorizedProjection", "JsonArchive", DateTimeOffset.UtcNow, user, resolution.ExportAuthorizationId!.Value, resolution.RecordSetDigestHex,
            State.AuthorizationRevision, new ExportManifestValueConventionsV1("Invariant", "America/Toronto"), new ExportManifestIdentityMappingV1("OrganizationLocalAuthority", true), fields, records, documentList, entries, false, null);
    }

    public BindExportPublicationRequest Bind(ExportManifestV1 manifest, Guid user, string? session = null, IReadOnlyList<ExportArtifactPart>? parts = null) =>
        new(Org, session ?? SessionOf(user), Convert.ToBase64String(ExportManifestJsonV1.Serialize(manifest)), parts ?? [new ExportArtifactPart(1, Guid.CreateVersion7(), new string('c', 64))]);

    public (long Authorization, long Projection, long Content, int Commands, int Outbox) Revisions() =>
        (State.AuthorizationRevision, State.ProjectionAppliedRevision, State.ContentIntegrityRevision, Store.Commands.Count, Store.Outbox.Count);

    public void Dispose()
    {
        SealGate.Dispose();
        SealVerifier.Dispose();
        SealKey.Dispose();
    }

    private PublishedFormVersion Version(Guid form, IEnumerable<PublishedFieldEntry> fields) => new()
    {
        PublishedFormVersionId = Guid.CreateVersion7(),
        OrganizationId = Org,
        FormDefinitionId = form,
        FormVersionNumber = 1,
        LayoutDigest = new byte[32],
        FieldManifestJson = FieldSearchRules.WriteManifest(fields),
    };

    internal sealed class RecordFacts(Guid formRecordId, Guid formDefinitionId, Guid? parent)
    {
        public Guid FormRecordId { get; } = formRecordId;
        public Guid FormDefinitionId { get; } = formDefinitionId;
        public Guid? Parent { get; } = parent;
        public List<(Guid ItemId, Guid FieldId)> Items { get; } = [];
        public Guid? AttachmentId { get; set; }
        public RecordManifestCommit? Head { get; set; }
    }

    /// <summary>SpiceDB stand-in: answers from <see cref="Allowed"/> and records every check (type, id, permission).</summary>
#pragma warning disable CA1852 // DispatchProxy needs an unsealed proxy type
    public class Spice : DispatchProxy
    {
        public HashSet<(string Type, string Id, string Permission, string User)> Allowed { get; } = [];

        public List<(string Type, string Id, string Permission)> Checks { get; } = [];

        public Func<Guid, MarkerObservation>? Markers { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(ISpiceDbProjection.ReadMarkerAsync):
                    return Task.FromResult(Markers!((Guid)args![0]!));
                case nameof(ISpiceDbProjection.CheckAsync):
                    return Task.FromResult(Outcome((SpiceDbCheck)args![0]!));
                case nameof(ISpiceDbProjection.CheckBulkAsync):
                    return Task.FromResult<IReadOnlyList<SpiceDbCheckOutcome>>(((IReadOnlyList<SpiceDbCheck>)args![0]!).Select(Outcome).ToList());
                case nameof(ISpiceDbProjection.LookupResourcesAsync):
                    var (type, permission, user) = ((string)args![0]!, (string)args[1]!, (string)args[3]!);
                    Checks.Add((type, "*lookup*", permission));
                    return Task.FromResult<IReadOnlyList<string>>(Allowed.Where(a => a.Type == type && a.Permission == permission && a.User == user).Select(a => a.Id).ToList());
                default:
                    throw new NotSupportedException("unexpected SpiceDB call " + targetMethod?.Name);
            }
        }

        private SpiceDbCheckOutcome Outcome(SpiceDbCheck check)
        {
            Checks.Add((check.ResourceType, check.ResourceId, check.Permission));
            return Allowed.Contains((check.ResourceType, check.ResourceId, check.Permission, check.SubjectId)) ? SpiceDbCheckOutcome.Allowed : SpiceDbCheckOutcome.Denied;
        }
    }
#pragma warning restore CA1852
}

internal static class ExportFormatsNames
{
    public const string JsonArchive = "JsonArchive";
    public const string Csv = "Csv";
}
