using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.CreateFormRecord;
using EnterpriseForms.Application.Features.FormRecords.Encryption;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.DryRun;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Application.Features.Imports.Sweeping;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Domain.Features.RelatedForms;
using EnterpriseForms.Infrastructure.Features.Documents;
using EnterpriseForms.Infrastructure.Features.Imports;
using EnterpriseForms.Integrity.Imports;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13 WP2/WP3 test world: the import handlers, dry run, execution and sweeper run unchanged over in-memory stand-ins for the business
/// store (clone-on-read, write-back on commit, revision concurrency), the WP1 Authority import port and security-command route (approved
/// set, digests, session binding, per-authorization idempotent registration, the content guard, evidence), the FormRecords and Documents
/// public ports (expected version, the guard, upload sessions with a scanning step), object storage and the scanner. The real import staging
/// cipher runs with the Development/Testing key provider. Every call into a writer, the command route and the ledger is recorded, so the
/// no-write dry run can be proven at the store level.
/// </summary>
internal sealed class C13ImportWorld
{
    public static readonly Guid Organization = Guid.CreateVersion7();
    public static readonly Guid OtherOrganization = Guid.CreateVersion7();
    public static readonly Guid Importer = Guid.CreateVersion7();
    public static readonly Guid Stranger = Guid.CreateVersion7();
    public static readonly Guid Team = Guid.CreateVersion7();
    public const string SessionA = "c2Vzc2lvbi1hLWRpZ2VzdC0wMDAwMDAwMDAwMDAwMDA=";
    public const string SessionB = "c2Vzc2lvbi1iLWRpZ2VzdC0wMDAwMDAwMDAwMDAwMDA=";

    public C13ImportWorld(ImportOptions? options = null)
    {
        Options = options ?? new ImportOptions();
        Clock = new C12ExportWorld.MovableClock(DateTimeOffset.UtcNow);
        Catalog = new FormCatalog();
        Store = new MemoryStore(this);
        Storage = new C12ExportWorld.MemoryStorage();
        Scanner = new FakeScanner();
        Incidents = new C12ExportWorld.RecordingIncidents();
        Keys = new LocalDevelopmentKeyProvider(Microsoft.Extensions.Options.Options.Create(new EncryptionOptions
        {
            KeyProvider = EncryptionOptions.LocalDevelopmentProviderName,
            LocalDevelopmentKekBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            LocalDevelopmentKeyReference = "local-dev-kek-v1",
        }));
        Cipher = new ImportStagingCipher(Keys);
        Authority = new FakeAuthority(this);
        Records = new FakeRecordWriter(this);
        Documents = new FakeDocumentWriter(this);
        var awaiter = new AuthorityCommandAwaiter(Authority.Client, Clock);
        Sources = new ImportSourceStore(Store, Cipher, Storage, Clock);
        var planner = new ImportPlanner(C12ExportWorld.Create<IFieldEncryptionService>((m, _) => throw new InvalidOperationException("the import dry run and planning make no key operation: " + m.Name)));
        var parser = new ImportSourceParser(Sources, Scanner, C12ExportWorld.Create<IExportAuthorizationAuthority>((m, _) => m.Name == nameof(IExportAuthorizationAuthority.GetSigningKeysAsync)
            ? Task.FromResult(SigningKeys ?? throw new InvalidOperationException("no signing keys"))
            : throw new NotSupportedException(m.Name)), Options);
        Planning = new ImportPlanningService(Store, parser, planner, Sources, Cipher, Options);
        Reconciler = new ImportEvidenceReconciler(Store, Authority, Sources, Clock);
        Jobs = new ImportJobHandlers(Store, Authority, new Sessions(this), Sources, Incidents, Clock, Options);
        DryRun = new ImportDryRunService(Store, Authority, Planning, Sources, Incidents, Clock);
        Execution = new ImportExecutionService(Store, Authority, awaiter, Planning, planner, Sources, Reconciler, Records, Documents, new MacKeyOutageCipher(this, Cipher), Incidents, Clock, Options);
        Sweeper = new ImportSweeperService(Store, Authority, Reconciler, Sources, Incidents, Clock, Options);
    }

    public ImportOptions Options { get; }

    public C12ExportWorld.MovableClock Clock { get; }

    public FormCatalog Catalog { get; }

    public MemoryStore Store { get; }

    public C12ExportWorld.MemoryStorage Storage { get; }

    public FakeScanner Scanner { get; }

    public C12ExportWorld.RecordingIncidents Incidents { get; }

    public IEncryptionKeyProvider Keys { get; }

    public ImportStagingCipher Cipher { get; }

    public FakeAuthority Authority { get; }

    public FakeRecordWriter Records { get; }

    public FakeDocumentWriter Documents { get; }

    public ImportSourceStore Sources { get; }

    public ImportPlanningService Planning { get; }

    public ImportEvidenceReconciler Reconciler { get; }

    public ImportJobHandlers Jobs { get; }

    public ImportDryRunService DryRun { get; }

    public ImportExecutionService Execution { get; }

    public ImportSweeperService Sweeper { get; }

    public AuthorityExportSigningKeys? SigningKeys { get; set; }

    public HashSet<string> InvalidSessions { get; } = [];

    /// <summary>While this returns true, the execution's duplicate-ledger MAC key can be neither wrapped nor unwrapped (a key service outage).</summary>
    public Func<bool>? MacKeyUnavailable { get; set; }

    /// <summary>
    /// How long a scope waits for the organization's import lock that another open scope holds before the store answers IMPORT_BUSY, as
    /// PostgreSQL's 20 s <c>lock_timeout</c> does (review M1: shortened for the tests).
    /// </summary>
    public TimeSpan OrganizationLockTimeout { get; set; } = TimeSpan.FromSeconds(2);

    public static RequestContext As(Guid user, string? session = SessionA, Guid? organization = null) =>
        new(organization ?? Organization, user, "https://issuer.invalid", "subject-" + user.ToString("N"), "Person", "assertion-" + user.ToString("N"), Guid.CreateVersion7()) { SessionDigestBase64 = session };

    public static readonly RequestContext ImporterContext = As(Importer);

    // ------------------------------------------------------------------ scenario helpers

    /// <summary>Creates a job, uploads <paramref name="source"/> in 4 MiB chunks and completes it.</summary>
    public async Task<ImportJobResponse> UploadAsync(byte[] source, RequestContext? context = null, Guid? form = null, string key = "import-key-0001")
    {
        context ??= ImporterContext;
        var job = await Jobs.CreateAsync(context, new CreateImportRequest(form ?? Catalog.Case), key, CancellationToken.None);
        var chunks = 0;
        for (var offset = 0; offset < source.Length; offset += ImportSourceStore.ChunkBytes)
        {
            chunks++;
            await Jobs.AcceptChunkAsync(context, job.ImportJobId, chunks, source.AsMemory(offset, Math.Min(ImportSourceStore.ChunkBytes, source.Length - offset)), CancellationToken.None);
        }

        return await Jobs.CompleteSourceAsync(context, job.ImportJobId, new CompleteImportSourceRequest(chunks, source.Length), CancellationToken.None);
    }

    public async Task<ImportJobResponse> MapAsync(Guid importJobId, UpdateImportMappingRequest mapping, RequestContext? context = null)
    {
        context ??= ImporterContext;
        var job = await Jobs.GetAsync(context, importJobId, CancellationToken.None);
        return await Jobs.UpdateMappingAsync(context, importJobId, mapping, job.ETag, CancellationToken.None);
    }

    public static UpdateImportMappingRequest CsvMapping(params (int Column, string Target, string? FieldKey)[] columns) =>
        new(columns.Select(c => new ImportColumnMapping(c.Column, c.Target, c.FieldKey)).ToList(), null, false, new ImportParsingPresets(), ImportOwnerSubjectKinds.User, null, false);

    public static UpdateImportMappingRequest KeyMapping(IReadOnlyList<string>? excluded = null, bool duplicates = false, string owner = ImportOwnerSubjectKinds.User, Guid? team = null, bool excludeNotInVersion = false) =>
        new(null, excluded, excludeNotInVersion, new ImportParsingPresets(), owner, team, duplicates);

    /// <summary>The standard CSV mapping of <see cref="Csv"/> sources: name, amount, due, status.</summary>
    public static UpdateImportMappingRequest StandardCsvMapping(bool duplicates = false) =>
        CsvMapping((0, ImportColumnTargets.Field, "name"), (1, ImportColumnTargets.Field, "amount"), (2, ImportColumnTargets.Field, "due"), (3, ImportColumnTargets.Field, "status"),
            (4, duplicates ? ImportColumnTargets.SourceRecordKey : ImportColumnTargets.DoNotImport, null)) with { DuplicateDetection = duplicates };

    public static byte[] Csv(params string[] lines) => Encoding.UTF8.GetBytes(string.Join("\r\n", lines) + "\r\n");

    public static byte[] StandardCsv(int rows, string prefix = "row") =>
        Csv([.. Enumerable.Repeat("name,amount,due,status,key", 1), .. Enumerable.Range(1, rows).Select(i => $"{prefix}-{i},{i}.50,2026-01-{(i % 28) + 1:00},open,K{i}")]);

    public async Task<ImportJobResponse> ApproveAsync(Guid importJobId, RequestContext? context = null, bool stepUp = true, string? acknowledgedPartialSourceManifestSha256Hex = null)
    {
        context ??= ImporterContext;
        var job = await Jobs.GetAsync(context, importJobId, CancellationToken.None);
        return await Execution.ApproveAsync(context, importJobId, new ApproveImportRequest(stepUp, acknowledgedPartialSourceManifestSha256Hex), job.ETag, CancellationToken.None);
    }

    /// <summary>Advances until terminal, letting the fake Worker process documents between steps (a failing step is rethrown).</summary>
    public async Task<ImportJobResponse> RunToEndAsync(Guid importJobId, RequestContext? context = null, int maximumSteps = 200)
    {
        context ??= ImporterContext;
        var response = await Jobs.GetAsync(context, importJobId, CancellationToken.None);
        for (var i = 0; i < maximumSteps && !ImportJobStates.IsTerminal(response.ImportJobState); i++)
        {
            Documents.ProcessPending();
            response = await Execution.AdvanceAsync(context, importJobId, new AdvanceImportRequest(), CancellationToken.None);
        }

        return response;
    }

    /// <summary>Upload, map, dry run, approve and run a CSV import of <paramref name="rows"/> standard rows.</summary>
    public async Task<ImportJobResponse> ImportCsvAsync(int rows, bool duplicates = false, string key = "import-key-0001")
    {
        var job = await UploadAsync(StandardCsv(rows), key: key);
        await MapAsync(job.ImportJobId, StandardCsvMapping(duplicates));
        await DryRun.RunAsync(ImporterContext, job.ImportJobId, CancellationToken.None);
        await ApproveAsync(job.ImportJobId);
        return await RunToEndAsync(job.ImportJobId);
    }

    public async Task<ImportJobResponse> DryRunAsync(byte[] source, UpdateImportMappingRequest mapping, string key = "import-key-0001")
    {
        var job = await UploadAsync(source, key: key);
        await MapAsync(job.ImportJobId, mapping);
        return await DryRun.RunAsync(ImporterContext, job.ImportJobId, CancellationToken.None);
    }

    /// <summary>Every byte of every stored object (plaintext must never appear in any of them).</summary>
    public IEnumerable<byte[]> StoredObjects() => Storage.Objects.Values;

    public static bool Contains(byte[] haystack, string needle) => haystack.AsSpan().IndexOf(Encoding.UTF8.GetBytes(needle)) >= 0;

    // ------------------------------------------------------------------ the form catalog

    internal sealed class FormCatalog
    {
        public Guid Case { get; } = Guid.CreateVersion7();

        public Guid CaseVersion { get; set; } = Guid.CreateVersion7();

        public Guid Party { get; } = Guid.CreateVersion7();

        public Guid PartyVersion { get; } = Guid.CreateVersion7();

        public Guid Unrelated { get; } = Guid.CreateVersion7();

        public Guid UnrelatedVersion { get; } = Guid.CreateVersion7();

        public Guid Relationship { get; } = Guid.CreateVersion7();

        public Guid Name { get; } = Guid.CreateVersion7();

        public Guid Amount { get; } = Guid.CreateVersion7();

        public Guid Due { get; } = Guid.CreateVersion7();

        public Guid Status { get; } = Guid.CreateVersion7();

        public Guid Open { get; } = Guid.CreateVersion7();

        public Guid Closed { get; } = Guid.CreateVersion7();

        public Guid Entries { get; } = Guid.CreateVersion7();

        public Guid Note { get; } = Guid.CreateVersion7();

        public Guid Files { get; } = Guid.CreateVersion7();

        public Guid Retired { get; } = Guid.CreateVersion7();

        public Guid PartyName { get; } = Guid.CreateVersion7();

        public Guid UnrelatedText { get; } = Guid.CreateVersion7();

        public List<FormDefinition> Definitions { get; } = [];

        public List<FormVersion> Versions { get; } = [];

        public List<FieldDefinition> Fields { get; } = [];

        public List<FieldOption> Options { get; } = [];

        public List<GroupDefinition> Groups { get; } = [];

        public List<FormRelationshipDefinition> Relationships { get; } = [];

        public FormCatalog()
        {
            Field(Case, Name, "name", "String");
            Field(Case, Amount, "amount", "Decimal");
            Field(Case, Due, "due", "Date");
            Field(Case, Status, "status", "Option");
            Field(Case, Note, "note", "String", Entries);
            Field(Case, Files, "files", "File");
            Field(Case, Retired, "retired", "String");
            Field(Party, PartyName, "partyName", "String");
            Field(Unrelated, UnrelatedText, "text", "String");
            Options.Add(new FieldOption { FieldOptionId = Open, FieldDefinitionId = Status, OptionKey = "open", OptionDisplayText = "Open", OptionSortOrder = 1, IsActive = true });
            Options.Add(new FieldOption { FieldOptionId = Closed, FieldDefinitionId = Status, OptionKey = "closed", OptionDisplayText = "Closed", OptionSortOrder = 2, IsActive = true });
            Groups.Add(new GroupDefinition { GroupDefinitionId = Entries, FormDefinitionId = Case, GroupKey = "entries", GroupDisplayName = "Entries", LifecycleStatus = "Active" });
            Relationships.Add(new FormRelationshipDefinition { FormRelationshipDefinitionId = Relationship, TenantId = Organization, ParentFormDefinitionId = Case, ChildFormDefinitionId = Party, RelationshipDefinitionKey = "parties", RelationshipDisplayName = "Parties", LifecycleStatus = "Active", MaximumChildCount = 250 });
            Publish(Case, CaseVersion, CaseLayout(required: true));
            Publish(Party, PartyVersion, new FormLayout(2, "Party", [new LayoutSection("main", "Main", 4, [Element(PartyName, "text")])]));
            Publish(Unrelated, UnrelatedVersion, new FormLayout(2, "Unrelated", [new LayoutSection("main", "Main", 4, [Element(UnrelatedText, "text")])]));
        }

        public FormLayout CaseLayout(bool required) => new(2, "Case",
        [
            new LayoutSection("main", "Main", 4,
            [
                Element(Name, "text", required),
                Element(Amount, "decimal"),
                Element(Due, "date"),
                Element(Status, "select") with { Options = [new LayoutOption(Open, "open", "Open", 1, true), new LayoutOption(Closed, "closed", "Closed", 2, true)] },
                new LayoutElement(LayoutElementKinds.DocumentCollection, Files, null, "fileUpload", "Files", null, new LayoutPlacement(4, false), Validation(false),
                    new LayoutUploadPolicy(true, 3, 10_000_000, ["application/pdf", "text/plain"]), null),
                new LayoutElement(LayoutElementKinds.RelatedFormList, null, Relationship, null, "Parties", null, new LayoutPlacement(4, false), Validation(false), null, []),
            ]),
            new LayoutSection("entries", "Entries", 4, [Element(Note, "text")], Repeat: new LayoutRepeat(Entries, 0, 5, true, true, true)),
        ]);

        /// <summary>Publishes a new current version of the case form (a republication).</summary>
        public Guid Republish(bool required = true)
        {
            CaseVersion = Guid.CreateVersion7();
            Publish(Case, CaseVersion, CaseLayout(required));
            return CaseVersion;
        }

        public void Deactivate(Guid optionId) => Options.Single(o => o.FieldOptionId == optionId).IsActive = false;

        private void Field(Guid form, Guid id, string key, string type, Guid? group = null) =>
            Fields.Add(new FieldDefinition { FieldDefinitionId = id, FormDefinitionId = form, FieldKey = key, FieldDisplayName = key, FieldDescription = string.Empty, FieldDataType = type, FieldClassification = "Internal",
                LifecycleStatus = "Available", FieldProtectionMode = "Standard", GroupDefinitionId = group, OptionSelectionMode = "Single" });

        private void Publish(Guid form, Guid version, FormLayout layout)
        {
            var definition = Definitions.SingleOrDefault(d => d.FormDefinitionId == form);
            if (definition is null)
            {
                definition = new FormDefinition { FormDefinitionId = form, TenantId = Organization, FormDefinitionName = "form", FormDefinitionDescription = string.Empty, LifecycleStatus = "Active", VersionBehavior = "Latest" };
                Definitions.Add(definition);
            }

            definition.CurrentFormVersionId = version;
            Versions.Add(new FormVersion { FormVersionId = version, FormDefinitionId = form, VersionNumber = Versions.Count(v => v.FormDefinitionId == form) + 1, LayoutSchemaVersion = 2, LayoutJson = FormLayoutCodec.Serialize(layout) });
        }

        private static LayoutValidation Validation(bool required) => new(required, null, null, null, null, null, null, null);

        private static LayoutElement Element(Guid field, string control, bool required = false) =>
            new(LayoutElementKinds.Field, field, null, control, "label", null, new LayoutPlacement(2, false), Validation(required), null, null);

        public string LayoutDigest(Guid form) => ImportCatalog.LayoutDigestHex(Versions.Single(v => v.FormVersionId == Definitions.Single(d => d.FormDefinitionId == form).CurrentFormVersionId).LayoutJson);
    }

    // ------------------------------------------------------------------ business store

    internal sealed class MemoryStore(C13ImportWorld world) : IBusinessStore
    {
        public List<ImportJob> Jobs { get; } = [];

        public List<ImportJobPart> Parts { get; } = [];

        public List<ImportJobRow> Rows { get; } = [];

        public List<ImportDuplicateKey> DuplicateKeys { get; } = [];

        public List<ImportDuplicateMacKey> MacKeys { get; } = [];

        public List<AuditEvent> Audit { get; } = [];

        public List<UserNotification> Notifications { get; } = [];

        /// <summary>Phase C16 (OD-AI-10): nomination hints a test provides, the bookkeeping rows and child links (written directly).</summary>
        public List<(Guid TenantId, Guid FormRecordId)> AbandonmentCandidates { get; } = [];

        public List<RecordRegistrationAbandonmentCheck> AbandonmentChecks { get; } = [];

        public List<EnterpriseForms.Domain.Features.RelatedForms.FormRecordRelationship> ChildLinks { get; } = [];

        /// <summary>Every IBusinessScope method name called (the no-write proof lists what the dry run touched).</summary>
        public List<string> Calls { get; } = [];

        /// <summary>
        /// Third AI review M-A: runs before the next matching scope call (method name, arguments), synchronously, to interleave another process
        /// at an exact point (a concurrent sweeper between the erasure's job load and its commit). Returning null skips it.
        /// </summary>
        public Func<string, object?[], Func<Task>?>? BeforeCall { get; set; }

        /// <summary>
        /// Third AI review M-B: at commit, for each changed tracked job, the store failure to raise instead of committing (a concurrency conflict,
        /// a guard refusal, a lost connection), as EF Core and Npgsql raise them; null commits.
        /// </summary>
        public Func<ImportJob, Exception?>? JobCommitFault { get; set; }

        /// <summary>
        /// Review M1: the organization import lock as PostgreSQL's <c>pg_advisory_xact_lock</c> behaves. It is held by one open scope (a
        /// transaction) and is reentrant within it; it is released when that scope commits or is disposed (rolled back); a second scope that
        /// asks while another scope holds it waits, first come first served, and gets IMPORT_BUSY after <see cref="OrganizationLockTimeout"/>.
        /// A waiter's continuation runs synchronously on release, so the tests stay deterministic.
        /// </summary>
        private readonly Dictionary<Guid, OrganizationLock> organizationLocks = [];

        private sealed class OrganizationLock
        {
            public object? Holder { get; set; }

            public List<(object Scope, TaskCompletionSource Granted)> Waiters { get; } = [];
        }

        /// <summary>How many times a scope had to wait for an organization lock another open scope held.</summary>
        public int OrganizationLockWaits { get; private set; }

        private Task AcquireOrganizationLock(Guid tenantId, object scope)
        {
            TaskCompletionSource granted;
            lock (organizationLocks)
            {
                if (!organizationLocks.TryGetValue(tenantId, out var held))
                {
                    organizationLocks[tenantId] = held = new OrganizationLock();
                }

                if (held.Holder is null || ReferenceEquals(held.Holder, scope))
                {
                    held.Holder = scope;
                    return Task.CompletedTask;
                }

                OrganizationLockWaits++;
                granted = new TaskCompletionSource();
                held.Waiters.Add((scope, granted));
            }

            var timeout = new CancellationTokenSource(world.OrganizationLockTimeout);
            timeout.Token.Register(() =>
            {
                lock (organizationLocks)
                {
                    if (organizationLocks[tenantId].Waiters.RemoveAll(w => ReferenceEquals(w.Granted, granted)) == 0)
                    {
                        return; // granted meanwhile
                    }
                }

                granted.TrySetException(new BusinessException("IMPORT_BUSY", 409, "another import step of this organization is in progress; try again"));
            });
            _ = granted.Task.ContinueWith(_ => timeout.Dispose(), TaskScheduler.Default);
            return granted.Task;
        }

        private void ReleaseOrganizationLocks(object scope)
        {
            var grants = new List<TaskCompletionSource>();
            lock (organizationLocks)
            {
                foreach (var held in organizationLocks.Values.Where(l => ReferenceEquals(l.Holder, scope)))
                {
                    if (held.Waiters.Count > 0)
                    {
                        var next = held.Waiters[0];
                        held.Waiters.RemoveAt(0);
                        held.Holder = next.Scope;
                        grants.Add(next.Granted);
                    }
                    else
                    {
                        held.Holder = null;
                    }
                }
            }

            foreach (var grant in grants)
            {
                grant.TrySetResult();
            }
        }

        public Task<IBusinessScope> BeginScopeAsync(CancellationToken cancellationToken) => Task.FromResult(NewScope());

        private static T Clone<T>(T value) where T : class => (T)typeof(T).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(value, null)!;

        private static readonly string[] LeaseColumns = [nameof(ImportJob.JobLeaseOwnerText), nameof(ImportJob.JobLeaseExpiresOn)];

        private IBusinessScope NewScope()
        {
            var scopeToken = new object();
            var trackedJobs = new List<(ImportJob Clone, long Revision)>();
            var trackedParts = new List<ImportJobPart>();
            var trackedRows = new List<ImportJobRow>();
            var addedJobs = new List<ImportJob>();
            var addedParts = new List<ImportJobPart>();
            var addedRows = new List<ImportJobRow>();
            var addedKeys = new List<ImportDuplicateKey>();
            var addedMacKeys = new List<ImportDuplicateMacKey>();
            var audit = new List<AuditEvent>();
            var notices = new List<UserNotification>();
            ImportJob Track(ImportJob job)
            {
                var clone = Clone(job);
                trackedJobs.Add((clone, job.ImportJobRevision));
                return clone;
            }

            T TrackOne<T>(T value, List<T> into) where T : class
            {
                var clone = Clone(value);
                into.Add(clone);
                return clone;
            }

            Task Commit()
            {
                lock (this)
                {
                    foreach (var (clone, revision) in trackedJobs)
                    {
                        var stored = Jobs.Single(j => j.ImportJobId == clone.ImportJobId);
                        var changed = !SameState(stored, clone);
                        if (changed && stored.ImportJobRevision != revision)
                        {
                            // As EF Core reports a concurrency-token mismatch (import_job_revision).
                            throw new Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException("concurrency conflict (import job revision)");
                        }

                        if (changed && world.Store.JobCommitFault?.Invoke(clone) is { } fault)
                        {
                            throw fault;
                        }

                        if (changed && clone.ImportJobRevision <= revision)
                        {
                            throw new InvalidOperationException("an import job update must increase the revision (the database trigger refuses it)");
                        }

                        if (changed)
                        {
                            Guard(stored, clone);
                            Copy(clone, stored);
                        }
                    }

                    foreach (var clone in trackedParts)
                    {
                        Copy(clone, Parts.Single(p => p.ImportJobPartId == clone.ImportJobPartId));
                    }

                    foreach (var clone in trackedRows)
                    {
                        var stored = Rows.Single(r => r.ImportJobRowId == clone.ImportJobRowId);
                        if (stored.RowOutcomeCode == ImportRowOutcomes.Committed && clone.RowOutcomeCode != ImportRowOutcomes.Committed)
                        {
                            throw new InvalidOperationException("a Committed row is final (the database trigger refuses it)");
                        }

                        if (stored.SourceKeyMacHex is not null && (clone.SourceKeyMacHex != stored.SourceKeyMacHex || clone.DuplicateMacKeyVersion != stored.DuplicateMacKeyVersion))
                        {
                            // The guard's one exception (review minor 5): clearing the MAC of a row whose final outcome is not a commit, once
                            // its job is terminal, erased and reconciled (the job's committed state, as the trigger reads it).
                            var owner = Jobs.Single(j => j.ImportJobId == stored.ImportJobId);
                            var clearing = clone.SourceKeyMacHex is null && clone.DuplicateMacKeyVersion is null && clone.RowOutcomeCode == stored.RowOutcomeCode
                                && ImportRowOutcomes.FinalNotCommitted.Contains(stored.RowOutcomeCode) && owner is { TerminalOn: not null, ArtifactsErasedOn: not null, LedgerReconciledOn: not null, OutcomeEvidenceReadOn: not null };
                            if (!clearing)
                            {
                                throw new InvalidOperationException("IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE");
                            }
                        }

                        Copy(clone, stored);
                    }

                    Jobs.AddRange(addedJobs.Select(Clone));
                    Parts.AddRange(addedParts.Select(Clone));
                    Rows.AddRange(addedRows.Select(Clone));
                    foreach (var key in addedKeys.Where(k => !DuplicateKeys.Any(x => x.TenantId == k.TenantId && x.TargetFormDefinitionId == k.TargetFormDefinitionId && x.DuplicateKeyKindName == k.DuplicateKeyKindName
                        && x.DuplicateMacKeyVersion == k.DuplicateMacKeyVersion && x.SourceKeyMacHex == k.SourceKeyMacHex)))
                    {
                        DuplicateKeys.Add(key);
                    }

                    MacKeys.AddRange(addedMacKeys);
                    Audit.AddRange(audit);
                    foreach (var n in notices.Where(n => !Notifications.Any(x => x.RecipientUserId == n.RecipientUserId && x.NotificationKindName == n.NotificationKindName && x.TargetImportJobId == n.TargetImportJobId)))
                    {
                        Notifications.Add(n);
                    }

                    trackedJobs.Clear();
                    trackedParts.Clear();
                    trackedRows.Clear();
                    addedJobs.Clear();
                    addedParts.Clear();
                    addedRows.Clear();
                    addedKeys.Clear();
                    addedMacKeys.Clear();
                    audit.Clear();
                    notices.Clear();
                }

                ReleaseOrganizationLocks(scopeToken); // the transaction ended
                return Task.CompletedTask;
            }

            object Dispose()
            {
                ReleaseOrganizationLocks(scopeToken); // rolled back
                return ValueTask.CompletedTask;
            }

            var catalog = world.Catalog;
            return C12ExportWorld.Create<IBusinessScope>((method, args) =>
            {
                lock (Calls)
                {
                    Calls.Add(method.Name);
                }

                if (BeforeCall?.Invoke(method.Name, args) is { } interleave)
                {
                    interleave().GetAwaiter().GetResult();
                }

                return method.Name switch
                {
                    nameof(IBusinessScope.EnsureTenantAndUserProjectionAsync) => Task.CompletedTask,
                    nameof(IBusinessScope.AcquireImportSubmissionLockAsync) => Task.CompletedTask,
                    nameof(IBusinessScope.AcquireImportOrganizationLockAsync) => AcquireOrganizationLock((Guid)args[0]!, scopeToken),
                    nameof(IBusinessScope.GetImportPacingHorizonAsync) => Task.FromResult(Jobs.Where(j => j.TenantId == (Guid)args[0]! && j.PacingReservedUntil > (DateTimeOffset)args[1]!).Max(j => j.PacingReservedUntil)),
                    nameof(IBusinessScope.CountOpenImportJobsAsync) => Task.FromResult(Jobs.Count(j => j.TenantId == (Guid)args[0]! && j.RequestedByUserId == (Guid)args[1]! && ImportJobStates.IsOpen(j.ImportJobState))),
                    nameof(IBusinessScope.FindImportJobByIdempotencyKeyDigestAsync) => Task.FromResult(Jobs.FirstOrDefault(j => j.TenantId == (Guid)args[0]! && j.RequestedByUserId == (Guid)args[1]! && j.IdempotencyKeyDigest == (string)args[2]!) is { } k ? Track(k) : null),
                    // Phase C16: the operator workflow reads a job of the organization whoever requested it, and the people directory.
                    nameof(IBusinessScope.FindImportJobOfTenantAsync) => Task.FromResult(Jobs.FirstOrDefault(j => j.TenantId == (Guid)args[0]! && j.ImportJobId == (Guid)args[1]!) is { } o ? Track(o) : null),
                    nameof(IBusinessScope.GetUsersAsync) => Task.FromResult(new List<EnterpriseForms.Domain.Features.Identity.User>()),
                    nameof(IBusinessScope.GetRegistrationAbandonmentCandidatesAsync) => Task.FromResult(AbandonmentCandidates.Where(c => !AbandonmentChecks.Any(k => k.TenantId == c.TenantId && k.FormRecordId == c.FormRecordId
                        && (k.AbandonmentOutcomeName != "NotEligible" || k.AbandonmentCheckedOn > (DateTimeOffset)args[1]!))).Take((int)args[2]!).ToList()),
                    nameof(IBusinessScope.FindRegistrationAbandonmentCheckAsync) => Task.FromResult(AbandonmentChecks.FirstOrDefault(k => k.TenantId == (Guid)args[0]! && k.FormRecordId == (Guid)args[1]!)),
                    nameof(IBusinessScope.AddRegistrationAbandonmentCheck) => Stage(AbandonmentChecks, (RecordRegistrationAbandonmentCheck)args[0]!),
                    nameof(IBusinessScope.GetPendingAbandonmentCleanupsAsync) => Task.FromResult(AbandonmentChecks.Where(k => RecordRegistrationAbandonmentCheck.IsTerminal(k.AbandonmentOutcomeName) && k.BusinessCleanupCompletedOn == null).Take((int)args[0]!).ToList()),
                    nameof(IBusinessScope.FindActiveChildLinkAsync) => Task.FromResult(ChildLinks.FirstOrDefault(l => l.ChildFormRecordId == (Guid)args[0]! && l.LinkLifecycleState == "Active")),
                    nameof(IBusinessScope.FindImportJobAsync) => Task.FromResult(Jobs.FirstOrDefault(j => j.TenantId == (Guid)args[0]! && j.RequestedByUserId == (Guid)args[1]! && j.ImportJobId == (Guid)args[2]!) is { } f ? Track(f) : null),
                    nameof(IBusinessScope.GetImportJobsOfRequesterAsync) => Task.FromResult(Jobs.Where(j => j.TenantId == (Guid)args[0]! && j.RequestedByUserId == (Guid)args[1]!)
                        .Where(j => args[2] is not DateTimeOffset before || j.CreatedOn < before || (j.CreatedOn == before && j.ImportJobId.CompareTo((Guid)args[3]!) < 0))
                        .OrderByDescending(j => j.CreatedOn).ThenByDescending(j => j.ImportJobId).Take((int)args[4]!).Select(Clone).ToList()),
                    nameof(IBusinessScope.AddImportJob) => Stage(addedJobs, (ImportJob)args[0]!),
                    nameof(IBusinessScope.AddImportJobPart) => Stage(addedParts, (ImportJobPart)args[0]!),
                    nameof(IBusinessScope.GetImportJobPartsAsync) => Task.FromResult(Parts.Where(p => p.ImportJobId == (Guid)args[0]!).OrderBy(p => p.PartContentKindName, StringComparer.Ordinal).ThenBy(p => p.PartSequenceNumber).ThenBy(p => p.PartCreatedOn)
                        .Select(p => TrackOne(p, trackedParts)).ToList()),
                    nameof(IBusinessScope.AddImportJobRows) => StageMany(addedRows, (IEnumerable<ImportJobRow>)args[0]!),
                    nameof(IBusinessScope.GetImportJobRowsAsync) => Task.FromResult(Rows.Where(r => r.ImportJobId == (Guid)args[0]!).OrderBy(r => r.ItemOrdinal).Select(r => TrackOne(r, trackedRows)).ToList()),
                    nameof(IBusinessScope.FindImportJobRowAsync) => Task.FromResult(Rows.SingleOrDefault(r => r.ImportJobId == (Guid)args[0]! && r.ItemPath == (string)args[1]!) is { } one ? TrackOne(one, trackedRows) : null),
                    nameof(IBusinessScope.TryAcquireImportJobLeaseAsync) => Task.FromResult(Lease((Guid)args[0]!, (string)args[1]!, (DateTimeOffset)args[2]!, (DateTimeOffset)args[3]!)),
                    nameof(IBusinessScope.RenewImportJobLeaseAsync) => Task.FromResult(Renew((Guid)args[0]!, (string)args[1]!, (DateTimeOffset)args[2]!, (DateTimeOffset)args[3]!)),
                    nameof(IBusinessScope.ReleaseImportJobLeaseAsync) => Release((Guid)args[0]!, (string)args[1]!),
                    // The real query (BusinessStore.GetImportJobsDueForSweepAsync): open jobs past expiry, and terminal jobs due for erasure (7 days
                    // after the end, or at once for an expired, abandoned job).
                    nameof(IBusinessScope.GetImportJobsDueForSweepAsync) => Task.FromResult(Jobs.Where(j => (!ImportJobStates.IsTerminal(j.ImportJobState) && j.ExpiresOn <= (DateTimeOffset)args[0]!)
                            || (ImportJobStates.IsTerminal(j.ImportJobState) && j.ArtifactsErasedOn == null && (j.TerminalOn <= (DateTimeOffset)args[1]! || j.StateReasonCode == ImportErrorCodes.Expired || j.LastErrorCode == ImportErrorCodes.Expired)))
                        .OrderBy(j => j.JobModifiedOn).ThenBy(j => j.ImportJobId) // C-221 (delta review m1): least recently modified first
                        .Take((int)args[2]!).Select(Track).ToList()),
                    // The real query (BusinessStore.GetImportJobsAwaitingEvidenceReconciliationAsync; owner decision 2026-11-29, item 4; WP-0 §3.14).
                    nameof(IBusinessScope.GetImportJobsAwaitingEvidenceReconciliationAsync) => Task.FromResult(Jobs.Where(j => ImportJobStates.IsTerminal(j.ImportJobState) && j.TerminalOn != null && j.AuthorityImportAuthorizationId != null
                            && j.EvidenceReconciliationStoppedOn == null && (j.OutcomeEvidenceReadOn == null || (j.DuplicateDetectionEnabled && j.LedgerReconciledOn == null)))
                        .OrderBy(j => j.EvidenceReconciliationAttemptedOn != null).ThenBy(j => j.EvidenceReconciliationAttemptedOn).ThenBy(j => j.TerminalOn).ThenBy(j => j.ImportJobId)
                        .Take((int)args[0]!).Select(Track).ToList()),
                    // The real queries (BusinessStore.GetOpenImportJobsWithExpiredLeaseAsync, FindImportRowsHoldingLedgerMacAsync; review M2, third AI review M-C).
                    nameof(IBusinessScope.GetOpenImportJobsWithExpiredLeaseAsync) => Task.FromResult(Jobs.Where(j => !ImportJobStates.IsTerminal(j.ImportJobState) && j.DuplicateDetectionEnabled
                            && j.AuthorityImportAuthorizationId != null && j.JobLeaseOwnerText != null && j.JobLeaseExpiresOn != null && j.JobLeaseExpiresOn <= (DateTimeOffset)args[0]!)
                        .OrderBy(j => j.JobLeaseExpiresOn).ThenBy(j => j.ImportJobId).Take((int)args[1]!).Select(Clone).ToList()),
                    nameof(IBusinessScope.FindImportRowsHoldingLedgerMacAsync) => Task.FromResult(Rows.Where(r => r.TenantId == (Guid)args[0]! && r.ItemFormDefinitionId == (Guid)args[1]! && r.ImportJobId != (Guid)args[3]!
                        && r.SourceKeyMacHex != null && r.DuplicateMacKeyVersion is { } version && ((IReadOnlyCollection<(int, string)>)args[2]!).Contains((version, r.SourceKeyMacHex))
                        && !ImportRowOutcomes.NeverCommitted.Contains(r.RowOutcomeCode) && !ImportErrorCodes.IsDuplicateYield(r.RowOutcomeCode, r.RowIssueCodesJson)
                        && Jobs.Single(j => j.ImportJobId == r.ImportJobId) is var owner
                        // C-221 (delta review m2): a row whose job names another tenant is a holder whatever its job's state (a stopped reconciliation).
                        && (owner.TenantId != (Guid)args[0]! || (owner.DuplicateDetectionEnabled && (!ImportJobStates.IsTerminal(owner.ImportJobState) || owner.LedgerReconciledOn == null))))
                        .Select(r => Jobs.Single(j => j.ImportJobId == r.ImportJobId) is var owner
                            ? new ImportLedgerMacHolder(r.ImportJobId, owner.ApprovedOn, owner.TenantId == (Guid)args[0]! && !ImportJobStates.IsTerminal(owner.ImportJobState), r.RowOutcomeCode, r.DuplicateMacKeyVersion!.Value, r.SourceKeyMacHex!,
                                owner.TenantId != (Guid)args[0]! || owner.EvidenceReconciliationStoppedOn is not null)
                            : null!).ToList()),
                    nameof(IBusinessScope.GetImportDuplicateMacKeysAsync) => Task.FromResult(MacKeys.Where(k => k.TenantId == (Guid)args[0]!).OrderBy(k => k.DuplicateMacKeyVersion).ToList()),
                    nameof(IBusinessScope.TryAddImportDuplicateMacKeyAsync) => Task.FromResult(AddMacKey(addedMacKeys, (ImportDuplicateMacKey)args[0]!)),
                    nameof(IBusinessScope.FindImportDuplicateKeysAsync) => Task.FromResult(DuplicateKeys.Where(k => k.TenantId == (Guid)args[0]! && k.TargetFormDefinitionId == (Guid)args[1]! && k.DuplicateKeyKindName == (string)args[2]!
                        && ((IReadOnlyCollection<(int, string)>)args[3]!).Contains((k.DuplicateMacKeyVersion, k.SourceKeyMacHex))).ToList()),
                    nameof(IBusinessScope.AddImportDuplicateKeyIfAbsentAsync) => StageTask(addedKeys, (ImportDuplicateKey)args[0]!),
                    nameof(IBusinessScope.AddAuditEvent) => Stage(audit, (AuditEvent)args[0]!),
                    nameof(IBusinessScope.InsertNotificationIfAbsentAsync) => StageTask(notices, (UserNotification)args[0]!),
                    nameof(IBusinessScope.FindFormDefinitionAsync) => Task.FromResult(catalog.Definitions.FirstOrDefault(d => d.TenantId == (Guid)args[0]! && d.FormDefinitionId == (Guid)args[1]!) is { } d ? Clone(d) : null),
                    nameof(IBusinessScope.FindFormVersionAsync) => Task.FromResult(catalog.Versions.FirstOrDefault(v => v.FormVersionId == (Guid)args[0]!)),
                    nameof(IBusinessScope.GetFieldDefinitionsAsync) => Task.FromResult(catalog.Fields.Where(f => f.FormDefinitionId == (Guid)args[0]!).ToList()),
                    nameof(IBusinessScope.GetFieldOptionsAsync) => Task.FromResult(catalog.Options.Where(o => catalog.Fields.Any(f => f.FieldDefinitionId == o.FieldDefinitionId && f.FormDefinitionId == (Guid)args[0]!)).Select(Clone).ToList()),
                    nameof(IBusinessScope.GetGroupDefinitionsAsync) => Task.FromResult(catalog.Groups.Where(g => g.FormDefinitionId == (Guid)args[0]!).ToList()),
                    nameof(IBusinessScope.GetRelationshipDefinitionsAsync) => Task.FromResult(catalog.Relationships.Where(r => r.TenantId == (Guid)args[0]! && (args[1] is not Guid parent || r.ParentFormDefinitionId == parent)).ToList()),
                    nameof(IBusinessScope.CommitAsync) => Commit(),
                    nameof(IAsyncDisposable.DisposeAsync) => Dispose(),
                    _ => throw new NotSupportedException("the import feature must not call " + method.Name),
                };
            });
        }

        /// <summary>The import_jobs guard trigger (identity immutable, authorization write-once, approval binding frozen, forward-only states).</summary>
        private static void Guard(ImportJob stored, ImportJob updated)
        {
            if (stored.TenantId != updated.TenantId || stored.RequestedByUserId != updated.RequestedByUserId || stored.TargetFormDefinitionId != updated.TargetFormDefinitionId || stored.IdempotencyKeyDigest != updated.IdempotencyKeyDigest)
            {
                throw new InvalidOperationException("IMPORT_JOB_IDENTITY_IMMUTABLE");
            }

            if (stored.AuthorityImportAuthorizationId is { } bound && updated.AuthorityImportAuthorizationId != bound)
            {
                throw new InvalidOperationException("IMPORT_JOB_AUTHORIZATION_IMMUTABLE");
            }

            if ((stored.LedgerReconciledOn is { } reconciled && updated.LedgerReconciledOn != reconciled) || (stored.OutcomeEvidenceReadOn is { } read && updated.OutcomeEvidenceReadOn != read)
                || (stored.TerminalOn is { } ended && updated.TerminalOn != ended) || (stored.ArtifactsErasedOn is { } erased && updated.ArtifactsErasedOn != erased)
                || (stored.EvidenceReconciliationStoppedOn is { } stopped && updated.EvidenceReconciliationStoppedOn != stopped))
            {
                throw new InvalidOperationException("IMPORT_JOB_TIMESTAMP_IMMUTABLE");
            }

            if (updated.OutcomeEvidenceReadOn is not null && (updated.TerminalOn is null || updated.AuthorityImportAuthorizationId is null))
            {
                throw new InvalidOperationException("ck_import_jobs_outcome_evidence");
            }

            if (updated.EvidenceReconciliationStoppedOn is not null && (updated.TerminalOn is null || updated.AuthorityImportAuthorizationId is null))
            {
                throw new InvalidOperationException("ck_import_jobs_evidence_attempts");
            }

            // The approved keyed item count and (fifth AI review F4-1) the approved (valid) item count are part of the approval binding.
            if (stored.AuthorityImportAuthorizationId is not null && (updated.ApprovedKeyedItemCount != stored.ApprovedKeyedItemCount || updated.ValidItemCount != stored.ValidItemCount))
            {
                throw new InvalidOperationException("IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE");
            }

            if (updated.EvidenceReconciliationAttemptCount < stored.EvidenceReconciliationAttemptCount
                || (stored.EvidenceReconciliationAttemptedOn is { } attempted && (updated.EvidenceReconciliationAttemptedOn is not { } next || next < attempted)))
            {
                throw new InvalidOperationException("IMPORT_JOB_EVIDENCE_ATTEMPTS_FORWARD_ONLY");
            }

            if (stored.ImportJobState != updated.ImportJobState && !ImportJobStates.CanTransition(stored.ImportJobState, updated.ImportJobState))
            {
                throw new InvalidOperationException("IMPORT_JOB_TRANSITION_REFUSED " + stored.ImportJobState + " -> " + updated.ImportJobState);
            }

            // A same-state update of a terminal job: only crypto-erase, the ledger and reconciliation markers, and (WP-0 §3.14) the one
            // evidence-driven count correction made together with outcome_evidence_read_on (committed and document versions never fall, not
            // started never rises, registered-only plus not started never rises, and the three never exceed the approved (valid) item count,
            // fourth AI review F4: Invalid and Excluded rows are never counted; third AI review minor 3 lets a data error the evidence shows
            // committed become committed); everything else is frozen (IMPORT_JOB_TERMINAL).
            if (stored.ImportJobState == updated.ImportJobState && ImportJobStates.IsTerminal(stored.ImportJobState))
            {
                var counts = (stored.CommittedItemCount, stored.RegisteredOnlyItemCount, stored.NotStartedItemCount, stored.CommittedDocumentVersionCount)
                    != (updated.CommittedItemCount, updated.RegisteredOnlyItemCount, updated.NotStartedItemCount, updated.CommittedDocumentVersionCount);
                var correction = stored.OutcomeEvidenceReadOn is null && updated.OutcomeEvidenceReadOn is not null
                    && updated.CommittedItemCount >= stored.CommittedItemCount && updated.NotStartedItemCount <= stored.NotStartedItemCount
                    && updated.CommittedDocumentVersionCount >= stored.CommittedDocumentVersionCount
                    && updated.RegisteredOnlyItemCount + updated.NotStartedItemCount <= stored.RegisteredOnlyItemCount + stored.NotStartedItemCount
                    && updated.CommittedItemCount + updated.RegisteredOnlyItemCount + updated.NotStartedItemCount <= updated.ValidItemCount;
                var others = typeof(ImportJob).GetProperties().Where(p => p.CanWrite && !TerminalMutableColumns.Contains(p.Name))
                    .Any(p => JsonSerializer.Serialize(p.GetValue(stored)) != JsonSerializer.Serialize(p.GetValue(updated)));
                var seed = (updated.SealedJobSeedBytes is not null && JsonSerializer.Serialize(updated.SealedJobSeedBytes) != JsonSerializer.Serialize(stored.SealedJobSeedBytes))
                    || (updated.JobSeedWrappedKeyBytes is not null && JsonSerializer.Serialize(updated.JobSeedWrappedKeyBytes) != JsonSerializer.Serialize(stored.JobSeedWrappedKeyBytes));
                if (others || seed || (counts && !correction))
                {
                    throw new InvalidOperationException("IMPORT_JOB_TERMINAL");
                }
            }
        }

        /// <summary>The columns a same-state update of a terminal job may change (the import_jobs guard's exclusion list).</summary>
        private static readonly string[] TerminalMutableColumns =
        [
            nameof(ImportJob.ImportJobRevision), nameof(ImportJob.JobModifiedOn), nameof(ImportJob.ArtifactsErasedOn), nameof(ImportJob.LedgerReconciledOn), nameof(ImportJob.EvidenceReconciliationAttemptCount),
            nameof(ImportJob.EvidenceReconciliationAttemptedOn), nameof(ImportJob.EvidenceReconciliationStoppedOn), nameof(ImportJob.OutcomeEvidenceReadOn), nameof(ImportJob.CommittedItemCount), nameof(ImportJob.RegisteredOnlyItemCount),
            nameof(ImportJob.NotStartedItemCount), nameof(ImportJob.CommittedDocumentVersionCount), nameof(ImportJob.SealedJobSeedBytes), nameof(ImportJob.JobSeedWrappedKeyBytes),
            nameof(ImportJob.JobLeaseOwnerText), nameof(ImportJob.JobLeaseExpiresOn),
        ];

        private static bool SameState(ImportJob a, ImportJob b) =>
            typeof(ImportJob).GetProperties().Where(p => p.CanWrite && !LeaseColumns.Contains(p.Name)).All(p => JsonSerializer.Serialize(p.GetValue(a)) == JsonSerializer.Serialize(p.GetValue(b)));

        private static void Copy<T>(T from, T to)
        {
            foreach (var property in typeof(T).GetProperties().Where(p => p.CanWrite && !(typeof(T) == typeof(ImportJob) && LeaseColumns.Contains(p.Name))))
            {
                property.SetValue(to, property.GetValue(from));
            }
        }

        private bool AddMacKey(List<ImportDuplicateMacKey> added, ImportDuplicateMacKey key)
        {
            if (MacKeys.Any(k => k.TenantId == key.TenantId && k.DuplicateMacKeyVersion == key.DuplicateMacKeyVersion) || added.Any(k => k.TenantId == key.TenantId && k.DuplicateMacKeyVersion == key.DuplicateMacKeyVersion))
            {
                return false;
            }

            added.Add(key);
            return true;
        }

        private bool Lease(Guid jobId, string owner, DateTimeOffset now, DateTimeOffset until)
        {
            lock (this)
            {
                var job = Jobs.Single(j => j.ImportJobId == jobId);
                if (job.JobLeaseOwnerText is not null && job.JobLeaseExpiresOn > now && job.JobLeaseOwnerText != owner)
                {
                    return false;
                }

                job.JobLeaseOwnerText = owner;
                job.JobLeaseExpiresOn = until;
                return true;
            }
        }

        private bool Renew(Guid jobId, string owner, DateTimeOffset now, DateTimeOffset until)
        {
            lock (this)
            {
                var job = Jobs.Single(j => j.ImportJobId == jobId);
                if (job.JobLeaseOwnerText != owner || job.JobLeaseExpiresOn is not { } expires || expires <= now)
                {
                    return false;
                }

                job.JobLeaseExpiresOn = until;
                return true;
            }
        }

        private Task Release(Guid jobId, string owner)
        {
            lock (this)
            {
                var job = Jobs.Single(j => j.ImportJobId == jobId);
                if (job.JobLeaseOwnerText == owner)
                {
                    job.JobLeaseOwnerText = null;
                    job.JobLeaseExpiresOn = null;
                }
            }

            return Task.CompletedTask;
        }

        private static object? Stage<T>(List<T> sink, T item)
        {
            sink.Add(item);
            return null;
        }

        private static object? StageMany<T>(List<T> sink, IEnumerable<T> items)
        {
            sink.AddRange(items);
            return null;
        }

        private static Task StageTask<T>(List<T> sink, T item)
        {
            sink.Add(item);
            return Task.CompletedTask;
        }
    }

    // ------------------------------------------------------------------ the Authority (import port + security-command route)

    internal sealed class FakeAuthority : IImportAuthorizationAuthority
    {
        private readonly C13ImportWorld world;
        private readonly Dictionary<string, SecurityCommandResult> commands = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> commandDigests = new(StringComparer.Ordinal);
        private long revision = 10;

        public FakeAuthority(C13ImportWorld world)
        {
            this.world = world;
            Client = C12ExportWorld.Create<IAuthorizationAuthorityClient>((method, args) => method.Name switch
            {
                nameof(IAuthorizationAuthorityClient.CheckPermissionAsync) => Task.FromResult(new PermissionDecision(true, null, revision, revision, null, Guid.CreateVersion7())),
                nameof(IAuthorizationAuthorityClient.SubmitSecurityCommandAsync) => Task.FromResult(Submit((DelegatedUserContext)args[0]!, (SecurityCommandRequest)args[1]!, (string)args[2]!)),
                _ => throw new NotSupportedException("the import feature must not call " + method.Name),
            });
        }

        public IAuthorizationAuthorityClient Client { get; }

        /// <summary>Users holding import_records and create_record on every form (all forms; tests remove users).</summary>
        public HashSet<Guid> Importers { get; } = [Importer, Stranger];

        public HashSet<Guid> TeamMembers { get; } = [Importer];

        public List<Authorization> Authorizations { get; } = [];

        /// <summary>Every RegisterImportedRecords command submitted (key and accepted item paths).</summary>
        public List<(string Key, int Attempt, IReadOnlyList<string> Paths, bool Accepted)> Registrations { get; } = [];

        public List<string> Calls { get; } = [];

        /// <summary>The number of item paths of every successful CheckImport.</summary>
        public List<int> CheckedPaths { get; } = [];

        /// <summary>Every GetImportEvidence request (by job only; AI review B1, PR #99 CodeQL).</summary>
        public List<AuthorityImportEvidenceRequest> EvidenceRequests { get; } = [];

        /// <summary>Runs inside the next successful ApproveImport, before it answers (a concurrent change of the business job).</summary>
        public Action? DuringNextApproval { get; set; }

        /// <summary>The next CheckImport (or the next Check of an item) answers this refusal once.</summary>
        public AuthorityClientException? FailNextCheck { get; set; }

        /// <summary>The next registration attempt is refused with this code (then succeeds).</summary>
        public string? RefuseNextRegistration { get; set; }

        public bool Unavailable { get; set; }

        /// <summary>Third AI review minor 4: while true, evidence pages name another authorization than the job's (a re-pointed binding).</summary>
        public bool EvidenceRepointed { get; set; }

        /// <summary>Third AI review minor 6: added to the approved item count that evidence pages report (an inconsistent answer).</summary>
        public int EvidenceApprovedCountSkew { get; set; }

        /// <summary>Fourth AI review F1: the next this many evidence pages answer an outage (503) once each.</summary>
        public int FailNextEvidence { get; set; }

        /// <summary>Fifth AI review F1-4: the next n RevokeImport calls answer 503 (an Authority outage at the revocation).</summary>
        public int FailNextRevoke { get; set; }

        /// <summary>Fifth AI review F1-4: runs once after the next successful RevokeImport, before it answers.</summary>
        public Action? AfterNextRevoke { get; set; }

        /// <summary>Sixth AI review m1: the next n RevokeImport calls commit the revocation and then lose the answer (a timeout: retryable 503).</summary>
        public int LoseNextRevokeAnswer { get; set; }

        /// <summary>Sixth AI review M1: every RevokeImport request, in order (by authorization id or by job).</summary>
        public List<AuthorityRevokeImportRequest> RevokeRequests { get; } = [];

        /// <summary>
        /// Seventh AI review F1: users whose Authority identity binding is disabled: every call made with their assertion answers 403
        /// ACTOR_NOT_BOUND (the real ActorResolver.BindAsync); the business workload is not affected.
        /// </summary>
        public HashSet<Guid> UnboundActors { get; } = [];

        /// <summary>Seventh AI review F1: the next RevokeImport calls answer these refusals, one each (for example an unbodied 403 or 404).</summary>
        public Queue<AuthorityClientException> NextRevokeRefusals { get; } = new();

        /// <summary>C-226 (C13 R10): every RevokeImport reason received, with whether the workload (not a user assertion) sent it.</summary>
        public List<(string Reason, bool Workload)> RevocationRequests { get; } = [];

        /// <summary>Eighth AI review 4: the next evidence calls answer these refusals, one each.</summary>
        public Queue<AuthorityClientException> NextEvidenceRefusals { get; } = new();

        /// <summary>Eighth AI review 2: an older Authority that does not send each item's approved document entry count.</summary>
        public bool OmitApprovedDocumentEntryCount { get; set; }

        /// <summary>Seventh AI review F2: runs before each evidence page is answered (a concurrent change between pages).</summary>
        public Action<AuthorityImportEvidenceRequest>? BeforeEvidencePage { get; set; }

        /// <summary>When set, the Authority holds another layout digest for the form than the business computes (a BusinessDb layout rewrite).</summary>
        public string? RegisteredLayoutDigestOverride { get; set; }

        /// <summary>
        /// BL-DOCSEC-01 DS-2a review M1: the exports this Authority published (export authorization id to the published manifest digest and
        /// withheld count). An archive source it does not list is treated as a complete publication of the presented digest (the earlier tests).
        /// </summary>
        public Dictionary<Guid, (string ManifestSha256Hex, int WithheldDocumentCount)> PublishedExports { get; } = [];

        internal sealed class Authorization
        {
            public Guid Id { get; init; }

            public Guid JobId { get; init; }

            /// <summary>Sixth AI review M1: the organization the authorization belongs to (the Authority answers 404 to any other).</summary>
            public Guid OrganizationId { get; init; } = Organization;

            public Guid UserId { get; init; }

            public string Session { get; set; } = string.Empty;

            public AuthorityApproveImportRequest Request { get; init; } = null!;

            public string ItemSetDigest { get; init; } = string.Empty;

            public List<Item> Items { get; } = [];

            public DateTimeOffset ExpiresOn { get; set; }

            public DateTimeOffset? RevokedOn { get; set; }

            public string? RevocationReason { get; set; }

            public int Rebinds { get; set; }

            public int SourceWithheldDocumentCount { get; set; }
        }

        internal sealed class Item
        {
            public int Ordinal { get; init; }

            public AuthorityImportApprovedItem Approved { get; init; } = null!;

            public Guid? RegisteredBy { get; set; }

            public bool FirstHeadUnderImport { get; set; }

            public long ContentRevision { get; set; }

            public bool HeadQuarantined { get; set; }

            /// <summary>
            /// The attachment leaves of the accepted head, as the real evidence reports them: one per attachment (the manifest item id is the
            /// file attachment id) with its current version number; a replacement updates the leaf, it never adds one.
            /// </summary>
            public List<AuthorityImportAttachmentVersion> Attachments { get; } = [];

            public int VersionOf(Guid fileAttachmentId) => Attachments.FirstOrDefault(a => a.AttachmentVersionItemId == fileAttachmentId)?.AttachmentVersionNumber ?? 0;

            /// <summary>Commits one version into the head: version 1 adds the attachment's leaf, a later version replaces it (exactly current + 1).</summary>
            public void CommitAttachmentVersion(Guid fileAttachmentId, int versionNumber)
            {
                var current = VersionOf(fileAttachmentId);
                if (versionNumber != current + 1)
                {
                    throw new BusinessException("DOCUMENT_VERSION_SUPERSEDED", 409, "another version of this document was accepted after this upload was processed; upload it again");
                }

                Attachments.RemoveAll(a => a.AttachmentVersionItemId == fileAttachmentId);
                Attachments.Add(new AuthorityImportAttachmentVersion(fileAttachmentId, versionNumber));
                ContentRevision++;
            }
        }

        private static Guid UserOf(DelegatedUserContext user) => Guid.ParseExact(user.SubjectIdentifier["subject-".Length..], "N");

        private static AuthorityClientException Refusal(string code, int status) => new(code, status, false, code);

        private void RequireBound(Guid? userId)
        {
            if (userId is { } id && UnboundActors.Contains(id))
            {
                throw Refusal("ACTOR_NOT_BOUND", 403);
            }
        }

        public Task<AuthorityImportPermissionAnswer> CheckPermissionAsync(DelegatedUserContext user, AuthorityCheckImportPermissionRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("CheckPermission");
            ThrowIfUnavailable();

            // The real CheckImportPermission: 1..50 distinct form ids.
            if (request.FormDefinitionIds is not { Count: > 0 and <= 50 } forms || forms.Any(f => f == Guid.Empty) || forms.Distinct().Count() != forms.Count)
            {
                throw Refusal("INVALID_COMMAND", 422);
            }
            return Importers.Contains(UserOf(user)) && user.OrganizationId == Organization
                ? Task.FromResult(new AuthorityImportPermissionAnswer(true, revision, Guid.CreateVersion7()))
                : throw Refusal(AuthorityImportErrorCodes.PermissionRequired, 403);
        }

        public Task<AuthorityImportAuthorization> ApproveAsync(DelegatedUserContext user, AuthorityApproveImportRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("Approve");
            ThrowIfUnavailable();
            var userId = UserOf(user);

            // The real ApproveImport order (ImportAuthorizationService.ApproveAsync): request shape, session, step-up, an existing approval of the
            // job (requester, identical inputs, live), forms (permission then version), owner, record ids unregistered and unreserved.
            var digest = RequireApprovalShape(request);
            RequireSession(request.SessionDigestBase64);
            if (request.StepUpEvidence is null)
            {
                throw Refusal("STEP_UP_REQUIRED", 403);
            }

            var existing = Authorizations.FirstOrDefault(a => a.JobId == request.ImportJobId);
            if (existing is not null)
            {
                if (existing.UserId != userId)
                {
                    throw Refusal(AuthorityImportErrorCodes.AuthorizationNotAvailable, 404);
                }

                if (ApprovalDigest(existing.Request, existing.ItemSetDigest) != ApprovalDigest(request, digest))
                {
                    throw Refusal(AuthorityImportErrorCodes.AuthorizationConflict, 409);
                }

                RequireLive(existing);
                return Task.FromResult(Result(existing, []));
            }

            if (DuringNextApproval is { } during)
            {
                DuringNextApproval = null;
                during();
            }

            if (!Importers.Contains(userId))
            {
                throw Refusal(AuthorityImportErrorCodes.PermissionRequired, 403);
            }

            var sourceWithheld = RequirePartialSourceAcknowledgement(request);
            RequireForms(request.FormVersions);
            RequireOwner(userId, request.OwnerSubjectKind, request.OwnerTeamId);
            if (request.Items.Any(i => Authorizations.Any(a => a.Items.Any(x => x.Approved.FormRecordId == i.FormRecordId))))
            {
                throw Refusal(AuthorityImportErrorCodes.RecordIdUnavailable, 409);
            }

            var authorization = new Authorization
            {
                Id = Guid.CreateVersion7(), JobId = request.ImportJobId, UserId = userId, Session = request.SessionDigestBase64, Request = request, ItemSetDigest = digest,
                ExpiresOn = world.Clock.GetUtcNow().AddHours(24), SourceWithheldDocumentCount = sourceWithheld,
            };
            authorization.Items.AddRange(request.Items.Select((i, n) => new Item { Ordinal = n, Approved = i }));
            Authorizations.Add(authorization);
            return Task.FromResult(Result(authorization, []));
        }

        /// <summary>
        /// The real ApproveImport (BL-DOCSEC-01 DS-2a review M1): the source must be this organization's published export with this manifest
        /// digest; a partial publication requires the acknowledgement of exactly that digest (a journaled 422 refusal otherwise); an
        /// acknowledgement of a complete publication is invalid.
        /// </summary>
        private int RequirePartialSourceAcknowledgement(AuthorityApproveImportRequest request)
        {
            if (request.SourceExportAuthorizationId is not { } source)
            {
                return request.AcknowledgedPartialSourceManifestSha256Hex is null ? 0 : throw Refusal(AuthorityImportErrorCodes.ApprovalInvalid, 422);
            }

            var (published, withheld) = PublishedExports.TryGetValue(source, out var known) ? known : (request.SourceManifestSha256Hex!, 0);
            if (published != request.SourceManifestSha256Hex)
            {
                throw Refusal(AuthorityImportErrorCodes.ApprovalInvalid, 422);
            }

            if (withheld > 0)
            {
                return request.AcknowledgedPartialSourceManifestSha256Hex == published ? withheld : throw Refusal(AuthorityImportErrorCodes.PartialSourceNotAcknowledged, 422);
            }

            return request.AcknowledgedPartialSourceManifestSha256Hex is null ? 0 : throw Refusal(AuthorityImportErrorCodes.ApprovalInvalid, 422);
        }

        public Task<AuthorityImportAuthorization> CheckAsync(DelegatedUserContext user, Guid importAuthorizationId, AuthorityCheckImportRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("Check");
            ThrowIfUnavailable();
            if (FailNextCheck is { } fail)
            {
                FailNextCheck = null;
                throw fail;
            }

            RequireBound(UserOf(user));

            // The real CheckImport: item paths (at most 100, structural, distinct), own authorization, live session, live authorization, the
            // bound session, then the current forms, permissions and owner.
            var paths = request.ItemPaths ?? [];
            if (paths.Count > 100 || paths.Any(p => !ImportApprovedItemSetV1.IsItemPath(p)) || paths.Distinct(StringComparer.Ordinal).Count() != paths.Count)
            {
                throw Refusal("INVALID_COMMAND", 422);
            }

            var authorization = Own(user, importAuthorizationId);
            RequireSession(request.SessionDigestBase64);
            RequireLive(authorization);
            if (authorization.Session != request.SessionDigestBase64)
            {
                throw Refusal(AuthorityImportErrorCodes.ResumeRequired, 409);
            }

            RequireCurrent(authorization);
            CheckedPaths.Add(paths.Count);
            return Task.FromResult(Result(authorization, paths));
        }

        public Task<AuthorityImportAuthorization> RebindAsync(DelegatedUserContext user, Guid importAuthorizationId, AuthorityRebindImportRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("Rebind");
            ThrowIfUnavailable();
            var authorization = Own(user, importAuthorizationId);
            RequireSession(request.SessionDigestBase64);
            if (request.StepUpEvidence is null)
            {
                throw Refusal("STEP_UP_REQUIRED", 403);
            }

            RequireLive(authorization);
            RequireCurrent(authorization);
            authorization.Session = request.SessionDigestBase64;
            if (authorization.Rebinds++ == 0)
            {
                authorization.ExpiresOn = authorization.ExpiresOn.AddHours(24);
            }

            return Task.FromResult(Result(authorization, []));
        }

        public Task<AuthorityImportRevocation> RevokeAsync(DelegatedUserContext user, AuthorityRevokeImportRequest request, CancellationToken cancellationToken) => Revoke(UserOf(user), request);

        public Task<AuthorityImportRevocation> RevokeAsWorkloadAsync(AuthorityRevokeImportRequest request, CancellationToken cancellationToken) => Revoke(null, request);

        private Task<AuthorityImportRevocation> Revoke(Guid? userId, AuthorityRevokeImportRequest request)
        {
            Calls.Add("Revoke");
            RevokeRequests.Add(request);
            if (NextRevokeRefusals.TryDequeue(out var refusal))
            {
                throw refusal;
            }

            RequireBound(userId);
            if (FailNextRevoke > 0)
            {
                FailNextRevoke--;
                throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "the Authority is unavailable");
            }

            if ((request.ImportAuthorizationId is null) == (request.ImportJobId is null) || !ReasonCode().IsMatch(request.ReasonCode ?? string.Empty))
            {
                throw Refusal("INVALID_COMMAND", 422);
            }

            // C-226 (C13 R10): the real RevokeImport's closed reason allowlist per revoker (the requester's user assertion, or the workload).
            RevocationRequests.Add((request.ReasonCode!, userId is null));
            if (userId is null ? request.ReasonCode is not ("EXPIRED" or "STOPPED") : request.ReasonCode is not ("CANCELLED" or "COMPLETED" or "APPROVAL_NOT_BOUND" or "STOPPED"))
            {
                throw Refusal("INVALID_COMMAND", 422);
            }

            // The real RevokeImport: by authorization id, or by job within the organization; another organization's is not found.
            var authorization = Authorizations.FirstOrDefault(a => a.Id == request.ImportAuthorizationId || (request.ImportJobId is { } job && a.JobId == job && a.OrganizationId == request.OrganizationId));
            if (authorization is null || authorization.OrganizationId != request.OrganizationId || (userId is { } id && authorization.UserId != id))
            {
                throw Refusal(AuthorityImportErrorCodes.AuthorizationNotAvailable, 404);
            }

            var already = authorization.RevokedOn is not null;
            authorization.RevokedOn ??= world.Clock.GetUtcNow();
            // C-226: EXPIRED only past the Authority-held expiry, APPROVAL_NOT_BOUND only while nothing is registered; otherwise STOPPED.
            authorization.RevocationReason ??= request.ReasonCode switch
            {
                "EXPIRED" => world.Clock.GetUtcNow() >= authorization.ExpiresOn ? "EXPIRED" : "STOPPED",
                "APPROVAL_NOT_BOUND" => authorization.Items.Any(i => i.RegisteredBy is not null) ? "STOPPED" : "APPROVAL_NOT_BOUND",
                _ => request.ReasonCode,
            };
            if (AfterNextRevoke is { } after)
            {
                AfterNextRevoke = null;
                after();
            }

            if (LoseNextRevokeAnswer > 0)
            {
                LoseNextRevokeAnswer--;
                throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "the Authority's answer was lost");
            }

            return Task.FromResult(new AuthorityImportRevocation(authorization.Id, authorization.JobId, authorization.RevokedOn.Value, authorization.RevocationReason!, already, Guid.CreateVersion7()));
        }

        public Task<AuthorityImportEvidence> GetEvidenceAsync(DelegatedUserContext user, AuthorityImportEvidenceRequest request, CancellationToken cancellationToken) => Evidence(UserOf(user), request);

        public Task<AuthorityImportEvidence> GetEvidenceAsWorkloadAsync(AuthorityImportEvidenceRequest request, CancellationToken cancellationToken) => Evidence(null, request);

        private Task<AuthorityImportEvidence> Evidence(Guid? userId, AuthorityImportEvidenceRequest request)
        {
            Calls.Add("Evidence");
            EvidenceRequests.Add(request);
            ThrowIfUnavailable();
            RequireBound(userId);
            if (NextEvidenceRefusals.TryDequeue(out var refused))
            {
                throw refused;
            }

            BeforeEvidencePage?.Invoke(request);
            if (FailNextEvidence > 0)
            {
                FailNextEvidence--;
                throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "the Authority is unavailable");
            }

            // The real GetImportEvidence: the job's single authorization and its requester first, then offset >= 0 and limit 1..250.
            var authorization = Authorizations.FirstOrDefault(a => a.JobId == request.ImportJobId && a.OrganizationId == request.OrganizationId) ?? throw Refusal(AuthorityImportErrorCodes.AuthorizationNotAvailable, 404);
            if (userId is { } id && authorization.UserId != id)
            {
                throw Refusal(AuthorityImportErrorCodes.AuthorizationNotAvailable, 404);
            }

            if (request.Offset < 0 || request.Limit is < 1 or > 250)
            {
                throw Refusal("INVALID_COMMAND", 422);
            }

            var page = authorization.Items.Skip(request.Offset).Take(request.Limit).Select(i => new AuthorityImportItemEvidence(i.Ordinal, i.Approved.RowNumber, i.Approved.ItemPath, i.Approved.FormRecordId,
                i.RegisteredBy is not null, i.RegisteredBy, i.ContentRevision, null, i.FirstHeadUnderImport, null, i.HeadQuarantined, i.Attachments.OrderBy(a => a.AttachmentVersionItemId).ToList(),
                OmitApprovedDocumentEntryCount ? null : i.Approved.DocumentEntries.Count)).ToList();
            var next = request.Offset + page.Count < authorization.Items.Count ? request.Offset + page.Count : (int?)null;
            return Task.FromResult(new AuthorityImportEvidence(EvidenceRepointed ? Guid.CreateVersion7() : authorization.Id, authorization.JobId, authorization.UserId, authorization.ExpiresOn, authorization.RevokedOn,
                authorization.RevocationReason, authorization.Items.Count + EvidenceApprovedCountSkew, authorization.Items.Count(i => i.RegisteredBy is not null), authorization.Items.Count(i => i.FirstHeadUnderImport), page, next,
                revision, 0, Guid.CreateVersion7(), authorization.SourceWithheldDocumentCount));
        }

        public Task<AuthorityRecordImporters> GetRecordImportersAsync(DelegatedUserContext user, RecordImportersQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>RegisterImportedRecords (the batch command): every item must equal its approved item; idempotent per authorization; one revision per batch.</summary>
        private SecurityCommandResult Submit(DelegatedUserContext user, SecurityCommandRequest request, string key)
        {
            Calls.Add("Submit:" + request.CommandKind);
            ThrowIfUnavailable();
            if (request.CommandKind != SecurityCommandKind.RegisterImportedRecords)
            {
                throw new NotSupportedException("the import feature submits RegisterImportedRecords only");
            }

            // The real SubmitSecurityCommand: an Idempotency-Key of 8..128 characters; a replay returns the stored result (a refusal is
            // replayed too) unless the request differs (409 IDEMPOTENCY_CONFLICT); a stale expected revision is a rejected command.
            if (key.Length is < 8 or > 128)
            {
                throw Refusal("INVALID_COMMAND", 422);
            }

            var requestDigest = request.CommandKind + "|" + request.ExpectedAuthorizationRevision + "|" + request.CommandPayload.GetRawText();
            if (commands.TryGetValue(key, out var replay))
            {
                return commandDigests[key] == requestDigest ? replay : throw Refusal("IDEMPOTENCY_CONFLICT", 409);
            }

            var payload = request.CommandPayload;
            var authorizationId = payload.GetProperty("import_authorization_id").GetGuid();
            var attempt = payload.GetProperty("attempt_number").GetInt32();
            var items = payload.GetProperty("items").EnumerateArray().ToList();
            var paths = items.Select(i => i.GetProperty("item_path").GetString() ?? string.Empty).ToList();
            SecurityCommandResult Rejected(string code)
            {
                var rejected = new SecurityCommandResult(Guid.CreateVersion7(), SecurityCommandStatus.Rejected, revision, revision, "Open", code, Guid.CreateVersion7());
                commands[key] = rejected;
                commandDigests[key] = requestDigest;
                Registrations.Add((key, attempt, paths, false));
                return rejected;
            }

            if (RefuseNextRegistration is { } refusal)
            {
                RefuseNextRegistration = null;
                return Rejected(refusal);
            }

            if (request.ExpectedAuthorizationRevision != revision)
            {
                return Rejected("STALE_AUTHORIZATION_REVISION");
            }

            // The real RegisterImportedRecords planner (CommandPlanner.RecordImporters): the batch shape (attempt 1..1000, 1..25 distinct
            // structural paths and record ids), the authorization (own, bound live session, live), every item approved, the batch forms'
            // versions, permissions and owner, then per item the approved digest, record, form, version, relationship, parent and owner team.
            if (attempt is < 1 or > 1000 || items.Count is < 1 or > 25 || paths.Any(p => !ImportApprovedItemSetV1.IsItemPath(p)) || paths.Distinct(StringComparer.Ordinal).Count() != paths.Count
                || items.Select(i => i.GetProperty("form_record_id").GetGuid()).Distinct().Count() != items.Count)
            {
                return Rejected(AuthorityImportErrorCodes.BatchInvalid);
            }

            var authorization = Authorizations.FirstOrDefault(a => a.Id == authorizationId);
            if (authorization is null || authorization.UserId != UserOf(user))
            {
                return Rejected(AuthorityImportErrorCodes.AuthorizationNotAvailable);
            }

            try
            {
                RequireSession(payload.GetProperty("session_digest_base64").GetString() ?? string.Empty);
                RequireLive(authorization);
                if (authorization.Session != payload.GetProperty("session_digest_base64").GetString())
                {
                    return Rejected(AuthorityImportErrorCodes.ResumeRequired);
                }

                var approvedItems = paths.Select(p => authorization.Items.FirstOrDefault(i => i.Approved.ItemPath == p)).ToList();
                if (approvedItems.Any(i => i is null))
                {
                    return Rejected(AuthorityImportErrorCodes.ItemNotApproved);
                }

                var batchForms = approvedItems.Select(i => i!.Approved.FormDefinitionId).ToHashSet();
                if (!Importers.Contains(authorization.UserId))
                {
                    return Rejected(AuthorityImportErrorCodes.PermissionRequired);
                }

                RequireForms(authorization.Request.FormVersions.Where(f => batchForms.Contains(f.FormDefinitionId)).ToList(), approving: false);
                RequireOwner(authorization.UserId, authorization.Request.OwnerSubjectKind, authorization.Request.OwnerTeamId);
            }
            catch (AuthorityClientException refused)
            {
                return Rejected(refused.ErrorCode);
            }

            var rootTeam = authorization.Request.OwnerSubjectKind == ImportOwnerSubjectKinds.Team ? authorization.Request.OwnerTeamId : null;
            var planned = new List<Item>();
            foreach (var presented in items)
            {
                var path = presented.GetProperty("item_path").GetString();
                var item = authorization.Items.Single(i => i.Approved.ItemPath == path);
                var parent = presented.GetProperty("parent_form_record_id");
                var relationship = presented.GetProperty("form_relationship_definition_id");
                var ownerTeam = presented.GetProperty("owner_team_id");
                var expectedParent = item.Approved.ParentItemPath is { } parentPath ? authorization.Items.Single(i => i.Approved.ItemPath == parentPath) : null;
                if (presented.GetProperty("item_candidate_digest_hex").GetString() != item.Approved.ItemCandidateDigestHex || presented.GetProperty("form_record_id").GetGuid() != item.Approved.FormRecordId
                    || presented.GetProperty("form_version_id").GetGuid() != item.Approved.FormVersionId || presented.GetProperty("form_definition_id").GetGuid() != item.Approved.FormDefinitionId
                    || OptionalGuid(relationship) != item.Approved.FormRelationshipDefinitionId || OptionalGuid(parent) != expectedParent?.Approved.FormRecordId
                    || OptionalGuid(ownerTeam) != (expectedParent is null ? rootTeam : null))
                {
                    return Rejected(AuthorityImportErrorCodes.ItemNotApproved);
                }

                if (expectedParent is not null && expectedParent.RegisteredBy is null)
                {
                    return Rejected(AuthorityImportErrorCodes.ParentNotRegistered);
                }

                planned.Add(item);
            }

            var result = new SecurityCommandResult(Guid.CreateVersion7(), SecurityCommandStatus.Effective, ++revision, revision, "Open", null, Guid.CreateVersion7());
            foreach (var item in planned)
            {
                item.RegisteredBy ??= result.CommandId; // already registered under the same authorization: idempotent success
            }

            commands[key] = result;
            commandDigests[key] = requestDigest;
            Registrations.Add((key, attempt, paths, true));
            return result;
        }

        private static Guid? OptionalGuid(JsonElement element) => element.ValueKind == JsonValueKind.Null ? null : element.GetGuid();

        /// <summary>The content guard (Prepare/Commit of a record registered under an import without a first head).</summary>
        public void CommitFirstHead(Guid actor, Guid formRecordId)
        {
            var (authorization, item) = Find(formRecordId);
            if (item.RegisteredBy is null || authorization.RevokedOn is not null || authorization.ExpiresOn <= world.Clock.GetUtcNow() || authorization.UserId != actor)
            {
                throw new AuthorityClientException(AuthorityImportErrorCodes.ContentNotAuthorized, 409, false, "the import authorization no longer admits this content");
            }

            if (item.ContentRevision == 0)
            {
                item.ContentRevision = 1;
                item.FirstHeadUnderImport = true;
            }
        }

        public (Authorization Authorization, Item Item) Find(Guid formRecordId)
        {
            foreach (var authorization in Authorizations)
            {
                if (authorization.Items.FirstOrDefault(i => i.Approved.FormRecordId == formRecordId) is { } item)
                {
                    return (authorization, item);
                }
            }

            throw new InvalidOperationException("record not registered under an import");
        }

        private Authorization Own(DelegatedUserContext user, Guid importAuthorizationId) =>
            Authorizations.FirstOrDefault(a => a.Id == importAuthorizationId && a.UserId == UserOf(user)) ?? throw Refusal(AuthorityImportErrorCodes.AuthorizationNotAvailable, 404);

        private void RequireLive(Authorization authorization)
        {
            if (authorization.RevokedOn is not null)
            {
                throw Refusal(AuthorityImportErrorCodes.AuthorizationRevoked, 409);
            }

            if (authorization.ExpiresOn <= world.Clock.GetUtcNow())
            {
                throw Refusal(AuthorityImportErrorCodes.Expired, 410);
            }
        }

        /// <summary>The real ImportRules.RequireSessionAsync: the presented session must be live (an ended session is 401 IMPORT_SESSION_INVALID).</summary>
        private void RequireSession(string sessionDigestBase64)
        {
            if (string.IsNullOrEmpty(sessionDigestBase64) || world.InvalidSessions.Contains(sessionDigestBase64))
            {
                throw Refusal(AuthorityImportErrorCodes.SessionInvalid, 401);
            }
        }

        /// <summary>The real RequireCurrentAsync (Check and Rebind): forms (permission, then version and layout digest), then the owner.</summary>
        private void RequireCurrent(Authorization authorization)
        {
            if (!Importers.Contains(authorization.UserId))
            {
                throw Refusal(AuthorityImportErrorCodes.PermissionRequired, 403);
            }

            RequireForms(authorization.Request.FormVersions, approving: false);
            RequireOwner(authorization.UserId, authorization.Request.OwnerSubjectKind, authorization.Request.OwnerTeamId);
        }

        /// <summary>The real ImportRules.RequireOwnerAsync: the importer, or an active team of which the importer is a member (403).</summary>
        private void RequireOwner(Guid userId, string ownerSubjectKind, Guid? ownerTeamId)
        {
            if (ownerSubjectKind == ImportOwnerSubjectKinds.User && ownerTeamId is null)
            {
                return;
            }

            if (ownerSubjectKind == ImportOwnerSubjectKinds.Team && ownerTeamId is { } team)
            {
                if (team != Team || !TeamMembers.Contains(userId))
                {
                    throw Refusal(AuthorityImportErrorCodes.OwnerNotAvailable, 403);
                }

                return;
            }

            throw Refusal(AuthorityImportErrorCodes.ApprovalInvalid, 422);
        }

        /// <summary>The real ApproveImport request normalization (422 IMPORT_APPROVAL_INVALID); returns the approved item set digest.</summary>
        private static string RequireApprovalShape(AuthorityApproveImportRequest request)
        {
            static AuthorityClientException Invalid() => Refusal(AuthorityImportErrorCodes.ApprovalInvalid, 422);
            if (request.ImportJobId == Guid.Empty || !ImportApprovedItemSetV1.IsDigestHex(request.DryRunDigestHex) || !ImportApprovedItemSetV1.IsDigestHex(request.PartsDigestHex)
                || !ImportApprovedItemSetV1.IsDigestHex(request.JobSeedDigestHex))
            {
                throw Invalid();
            }

            if (request.OwnerSubjectKind is not (ImportOwnerSubjectKinds.User or ImportOwnerSubjectKinds.Team) || (request.OwnerSubjectKind == ImportOwnerSubjectKinds.Team) != (request.OwnerTeamId is { } team && team != Guid.Empty))
            {
                throw Invalid();
            }

            var versions = request.FormVersions;
            if (versions is not { Count: > 0 } || versions.Any(v => v.FormDefinitionId == Guid.Empty || v.FormVersionId == Guid.Empty || !ImportApprovedItemSetV1.IsDigestHex(v.LayoutDigestHex))
                || versions.Select(v => v.FormDefinitionId).Distinct().Count() != versions.Count)
            {
                throw Invalid();
            }

            var items = request.Items;
            if (items is not { Count: > 0 } || items.Count > 2000)
            {
                throw Invalid();
            }

            var forms = versions.ToDictionary(v => v.FormDefinitionId);
            var byPath = new Dictionary<string, AuthorityImportApprovedItem>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (item.RowNumber < 1 || !ImportApprovedItemSetV1.IsItemPath(item.ItemPath) || (item.ParentItemPath is not null && !ImportApprovedItemSetV1.IsItemPath(item.ParentItemPath))
                    || item.FormRecordId == Guid.Empty || !ImportApprovedItemSetV1.IsDigestHex(item.ItemCandidateDigestHex) || !byPath.TryAdd(item.ItemPath, item)
                    || !forms.TryGetValue(item.FormDefinitionId, out var version) || version.FormVersionId != item.FormVersionId
                    || (item.ParentItemPath is null) != (item.FormRelationshipDefinitionId is null) || item.FormRelationshipDefinitionId == Guid.Empty)
                {
                    throw Invalid();
                }

                var previous = (Ordinal: -1, Version: 0);
                var fields = new Dictionary<int, Guid>();
                foreach (var entry in item.DocumentEntries)
                {
                    if (entry.AttachmentOrdinal < 0 || entry.DocumentVersionNumber < 1 || entry.FileFieldDefinitionId == Guid.Empty || !ImportApprovedItemSetV1.IsDigestHex(entry.ManifestSha256Hex)
                        || entry.DocumentSizeBytes < 1 || entry.DocumentSizeBytes > Application.Features.Documents.UploadSessions.UploadLimits.MaxSizeBytes
                        || entry.AttachmentOrdinal < previous.Ordinal || (entry.AttachmentOrdinal == previous.Ordinal && entry.DocumentVersionNumber <= previous.Version)
                        || (fields.TryGetValue(entry.AttachmentOrdinal, out var field) && field != entry.FileFieldDefinitionId))
                    {
                        throw Invalid();
                    }

                    fields[entry.AttachmentOrdinal] = entry.FileFieldDefinitionId;
                    previous = (entry.AttachmentOrdinal, entry.DocumentVersionNumber);
                }

                if (fields.Count > 100)
                {
                    throw Invalid();
                }
            }

            if (items.Select(i => i.FormRecordId).Distinct().Count() != items.Count || versions.Any(v => items.All(i => i.FormDefinitionId != v.FormDefinitionId)) || items.Sum(i => i.DocumentEntries.Count) > 10_000)
            {
                throw Invalid();
            }

            foreach (var item in items)
            {
                var depth = 0;
                var current = item;
                var seen = new HashSet<string>(StringComparer.Ordinal) { item.ItemPath };
                while (current.ParentItemPath is { } parent)
                {
                    if (!byPath.TryGetValue(parent, out var parentItem) || !seen.Add(parent) || ++depth > 8)
                    {
                        throw Invalid();
                    }

                    current = parentItem;
                }
            }

            return ImportApprovedItemSetV1.Digest(items.Select((i, n) => new ImportApprovedItemLineV1(n, i.RowNumber, i.ItemPath, i.ParentItemPath, i.FormDefinitionId, i.FormVersionId, i.FormRecordId,
                i.FormRelationshipDefinitionId, i.ItemCandidateDigestHex, i.DocumentEntries.Select(d => new ImportApprovedDocumentLineV1(d.AttachmentOrdinal, d.DocumentVersionNumber, d.FileFieldDefinitionId, d.ManifestSha256Hex, d.DocumentSizeBytes)).ToList())));
        }

        /// <summary>The inputs an identical approval replay must repeat (the real ApprovalRequestDigest; session and step-up excluded).</summary>
        private static string ApprovalDigest(AuthorityApproveImportRequest r, string itemSetDigest) =>
            string.Join('|', r.OrganizationId, r.ImportJobId, r.DryRunDigestHex, r.PartsDigestHex, r.JobSeedDigestHex, r.OwnerSubjectKind, r.OwnerTeamId,
                string.Join(',', r.FormVersions.OrderBy(f => f.FormDefinitionId).Select(f => f.FormDefinitionId + ":" + f.FormVersionId + ":" + f.LayoutDigestHex)), itemSetDigest,
                r.SourceExportAuthorizationId, r.SourceManifestSha256Hex, r.AcknowledgedPartialSourceManifestSha256Hex);

        private static readonly System.Text.RegularExpressions.Regex ReasonCodePattern = new("^[A-Z][A-Z0-9_]{0,63}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static System.Text.RegularExpressions.Regex ReasonCode() => ReasonCodePattern;

        private void RequireForms(IReadOnlyList<AuthorityImportFormVersion> forms, bool approving = true)
        {
            foreach (var form in forms)
            {
                var definition = world.Catalog.Definitions.Single(d => d.FormDefinitionId == form.FormDefinitionId);
                var digest = RegisteredLayoutDigestOverride ?? world.Catalog.LayoutDigest(form.FormDefinitionId);
                if (definition.CurrentFormVersionId != form.FormVersionId || digest != form.LayoutDigestHex)
                {
                    throw approving ? Refusal(AuthorityImportErrorCodes.FormVersionChanged, 409) : Refusal(AuthorityImportErrorCodes.FormVersionChanged, 409);
                }
            }
        }

        private void ThrowIfUnavailable()
        {
            if (Unavailable)
            {
                throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "the Authority is unavailable");
            }
        }

        private AuthorityImportAuthorization Result(Authorization a, IReadOnlyList<string> paths) =>
            new(a.Id, a.JobId, a.Request.DryRunDigestHex, a.Request.PartsDigestHex, a.Request.JobSeedDigestHex, a.ItemSetDigest, a.Request.OwnerSubjectKind, a.Request.OwnerTeamId, a.Request.FormVersions,
                a.Items.Count, a.Items.Sum(i => i.Approved.DocumentEntries.Count), world.Clock.GetUtcNow(), a.ExpiresOn, a.Rebinds, revision,
                a.Items.Where(i => paths.Contains(i.Approved.ItemPath)).Select(i => new AuthorityImportAuthorizedItem(i.Ordinal, i.Approved.RowNumber, i.Approved.ItemPath, i.Approved.ParentItemPath, i.Approved.FormDefinitionId,
                    i.Approved.FormVersionId, i.Approved.FormRecordId, i.Approved.ParentItemPath is { } p ? a.Items.Single(x => x.Approved.ItemPath == p).Approved.FormRecordId : null, i.Approved.FormRelationshipDefinitionId,
                    i.Approved.ItemCandidateDigestHex, i.Approved.DocumentEntries, i.RegisteredBy is not null)).ToList(), Guid.CreateVersion7(),
                a.SourceWithheldDocumentCount, a.SourceWithheldDocumentCount > 0 ? a.Request.AcknowledgedPartialSourceManifestSha256Hex : null);
    }

    // ------------------------------------------------------------------ FormRecords and Documents public ports

    internal sealed class FakeRecordWriter(C13ImportWorld world) : IImportRecordWriter
    {
        public List<ImportedRecordCreation> Created { get; } = [];

        public List<string> Attempts { get; } = [];

        /// <summary>Thrown once by the next creation, after the guard and before the head is recorded (a crash between registration and content commit).</summary>
        public Exception? CrashNext { get; set; }

        /// <summary>Thrown once after the content head is recorded (a crash after the content commit, before the business notices).</summary>
        public Exception? CrashAfterNext { get; set; }

        /// <summary>The create path's own refusal of a creation (for example RECORD_NOT_EDITABLE for a child of a parent submitted meanwhile).</summary>
        public Func<ImportedRecordCreation, BusinessException?>? Refuse { get; set; }

        /// <summary>Runs once at the start of the next creation (another tab acting meanwhile); a returned exception is the create path's answer.</summary>
        public Func<ImportedRecordCreation, Exception?>? DuringNext { get; set; }

        public Task<FormRecordResponse> CreateAsync(RequestContext context, ImportedRecordCreation creation, CancellationToken cancellationToken)
        {
            Attempts.Add(creation.IdempotencyKey);
            if (DuringNext is { } during)
            {
                DuringNext = null;
                if (during(creation) is { } answer)
                {
                    throw answer;
                }
            }

            if (Refuse?.Invoke(creation) is { } refusal)
            {
                throw refusal;
            }

            var current = world.Catalog.Definitions.Single(d => d.FormDefinitionId == creation.FormDefinitionId).CurrentFormVersionId;
            if (current != creation.ExpectedFormVersionId)
            {
                throw new BusinessException(AuthorityImportErrorCodes.FormVersionChanged, 409, "the form was published again");
            }

            if (creation.Values.TryGetValue("status", out var status) && world.Catalog.Options.Single(o => o.OptionKey == status).IsActive == false)
            {
                throw new BusinessException("ORGANIZATION_OPTION_DISABLED", 422, "option no longer available");
            }

            var recordId = EnterpriseForms.Application.Features.FormDefinitions.CreateFormDefinition.CreateFormDefinitionHandler.DeterministicId(creation.IdempotencyKey, "record");
            if (CrashNext is { } crash)
            {
                CrashNext = null;
                throw crash;
            }

            world.Authority.CommitFirstHead(context.LocalUserId, recordId);
            if (!Created.Any(c => c.IdempotencyKey == creation.IdempotencyKey))
            {
                Created.Add(creation);
            }

            if (CrashAfterNext is { } after)
            {
                CrashAfterNext = null;
                throw after;
            }

            return Task.FromResult(new FormRecordResponse(recordId, context.OrganizationId, creation.FormDefinitionId, "Draft", 1, Guid.CreateVersion7(), 1, true, [], "Committed(Live)", []));
        }
    }

    internal sealed class FakeDocumentWriter(C13ImportWorld world) : IImportDocumentWriter
    {
        public sealed class Session
        {
            public Guid Id { get; init; }

            public string Key { get; init; } = string.Empty;

            public BeginUploadRequest Request { get; init; } = null!;

            public string State { get; set; } = UploadSessionStates.Open;

            public Dictionary<int, byte[]> Chunks { get; } = [];

            /// <summary>The produced attachment (null until the Worker processed it; the replaced one for a later version).</summary>
            public Guid? AttachmentId { get; set; }

            public int? VersionNumber { get; set; }

            public DateTimeOffset ExpiresOn { get; set; }

            public int Commits { get; set; }
        }

        public List<Session> Sessions { get; } = [];

        /// <summary>Every Begin call (a replay included).</summary>
        public int BeginCalls { get; private set; }

        /// <summary>Every lookup by idempotency key.</summary>
        public int FindCalls { get; private set; }

        /// <summary>The next Begin that would open a new session throws this (a business refusal, as the real BeginAsync checks).</summary>
        public BusinessException? RefuseNextBegin { get; set; }

        /// <summary>A refusal of a chunk, Complete or Commit (by operation name: "Chunk", "Complete", "Commit"), as the real handlers can refuse.</summary>
        public Func<string, BusinessException?>? RefuseOperation { get; set; }

        /// <summary>The chunk size the upload sessions report (null: the pipeline's 4 MiB); a rewritten upload_sessions row (second AI review B5).</summary>
        public int? ReportedChunkBytes { get; set; }

        /// <summary>The Worker leaves the next processed session in this state instead of Processed (Failed: a permanent processing failure).</summary>
        public string? NextProcessingOutcome { get; set; }

        /// <summary>A document whose bytes contain this marker is rejected by the fake scanner (EICAR stand-in).</summary>
        public const string MalwareMarker = "EICAR-STANDARD-ANTIVIRUS-TEST-FILE";

        public Task<UploadSessionResponse?> FindAsync(RequestContext context, string idempotencyKey, CancellationToken cancellationToken)
        {
            FindCalls++;
            var existing = Sessions.FirstOrDefault(s => s.Key == idempotencyKey);
            return Task.FromResult(existing is null ? null : Response(existing));
        }

        /// <summary>BL-DOCSEC-01 DS-1: the server-side content binding of every Begin (the import's verified manifest digest, and the import authorization for version 1).</summary>
        public List<ServerDocumentContentBinding> Bindings { get; } = [];

        public Task<UploadSessionResponse> BeginAsync(RequestContext context, BeginUploadRequest request, string idempotencyKey, ServerDocumentContentBinding binding, CancellationToken cancellationToken)
        {
            BeginCalls++;
            Bindings.Add(binding);
            var existing = Sessions.FirstOrDefault(s => s.Key == idempotencyKey);
            if (existing is null)
            {
                if (RefuseNextBegin is { } refusal)
                {
                    RefuseNextBegin = null;
                    throw refusal;
                }

                // The existing BeginAsync checks: Edit on a committed record (the importer's own), the attachment to replace in the verified
                // accepted head, the field's policy (type, size, count).
                var (_, item) = world.Authority.Find(request.FormRecordId);
                if (!item.FirstHeadUnderImport)
                {
                    throw new BusinessException("NOT_FOUND", 404, "record not found");
                }

                if (request.ReplacesFileAttachmentId is { } replaces && item.VersionOf(replaces) == 0)
                {
                    throw new BusinessException("NOT_FOUND", 404, "attachment to replace is not part of the accepted record content");
                }

                if (request.ReplacesFileAttachmentId is null && item.Attachments.Count >= 3)
                {
                    throw new BusinessException("FILE_COUNT_EXCEEDED", 422, "this field accepts at most 3 documents");
                }

                existing = new Session { Id = Guid.CreateVersion7(), Key = idempotencyKey, Request = request, ExpiresOn = world.Clock.GetUtcNow().AddHours(24) };
                Sessions.Add(existing);
            }

            return Task.FromResult(Response(existing));
        }

        public Task AcceptChunkAsync(RequestContext context, Guid uploadSessionId, int chunkIndex, Stream content, long length, CancellationToken cancellationToken)
        {
            if (RefuseOperation?.Invoke("Chunk") is { } chunkRefusal)
            {
                throw chunkRefusal;
            }

            var session = Sessions.Single(s => s.Id == uploadSessionId);
            if (session.State != UploadSessionStates.Open || chunkIndex < 0 || (long)chunkIndex * ChunkBytes >= session.Request.SizeBytes)
            {
                throw new BusinessException("UPLOAD_CHUNK_INVALID", 409, "the chunk is outside the session");
            }

            using var buffer = new MemoryStream();
            content.CopyTo(buffer);
            if (buffer.Length != length || buffer.Length != Math.Min(ChunkBytes, session.Request.SizeBytes - ((long)chunkIndex * ChunkBytes)))
            {
                throw new BusinessException("UPLOAD_CHUNK_INVALID", 422, "the chunk length is wrong");
            }

            session.Chunks[chunkIndex] = buffer.ToArray();
            MaximumChunkBytes = Math.Max(MaximumChunkBytes, buffer.Length);
            return Task.CompletedTask;
        }

        public const int ChunkBytes = 4 * 1024 * 1024;

        /// <summary>The largest chunk ever received (bounded by the chunk size).</summary>
        public long MaximumChunkBytes { get; private set; }

        public Task<UploadSessionResponse> CompleteAsync(RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken)
        {
            if (RefuseOperation?.Invoke("Complete") is { } completeRefusal)
            {
                throw completeRefusal;
            }

            var session = Sessions.Single(s => s.Id == uploadSessionId);
            if (session.State == UploadSessionStates.Open)
            {
                if (session.Chunks.Count != (int)Math.Ceiling(session.Request.SizeBytes / (double)ChunkBytes))
                {
                    throw new BusinessException("UPLOAD_INCOMPLETE", 409, "not every chunk has been received");
                }

                session.State = UploadSessionStates.Processing;
            }

            return Task.FromResult(Response(session));
        }

        public Task<UploadSessionResponse> GetAsync(RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken) => Task.FromResult(Response(Sessions.Single(s => s.Id == uploadSessionId)));

        /// <summary>The real user-context commit: the processed version must be exactly the next version of the verified accepted one.</summary>
        public Task<UploadSessionResponse> CommitAsync(RequestContext context, Guid uploadSessionId, string idempotencyKey, CancellationToken cancellationToken)
        {
            if (RefuseOperation?.Invoke("Commit") is { } commitRefusal)
            {
                throw commitRefusal;
            }

            var session = Sessions.Single(s => s.Id == uploadSessionId);
            if (session.State == UploadSessionStates.Committed)
            {
                return Task.FromResult(Response(session));
            }

            if (session.State != UploadSessionStates.Processed || session.AttachmentId is not { } attachment || session.VersionNumber is not { } version)
            {
                throw new BusinessException("UPLOAD_NOT_PROCESSED", 409, "document is still being processed (scan/encryption) or was rejected");
            }

            var (_, item) = world.Authority.Find(session.Request.FormRecordId);
            item.CommitAttachmentVersion(attachment, version);
            session.State = UploadSessionStates.Committed;
            session.Commits++;
            return Task.FromResult(Response(session));
        }

        /// <summary>
        /// The Worker: scans and encrypts every completed session (malware or a scanner outage as configured). Like the real worker, a new
        /// document gets a fresh random attachment id and version 1; a replacement gets the replaced attachment and its accepted version + 1.
        /// </summary>
        public void ProcessPending()
        {
            if (world.Scanner.Unavailable)
            {
                return;
            }

            foreach (var session in Sessions.Where(s => s.State == UploadSessionStates.Processing))
            {
                if (NextProcessingOutcome is { } outcome)
                {
                    NextProcessingOutcome = null;
                    session.State = outcome;
                    continue;
                }

                var bytes = session.Chunks.OrderBy(c => c.Key).SelectMany(c => c.Value).ToArray();
                if (Contains(bytes, MalwareMarker))
                {
                    session.State = UploadSessionStates.Rejected;
                    continue;
                }

                var (_, item) = world.Authority.Find(session.Request.FormRecordId);
                session.AttachmentId = session.Request.ReplacesFileAttachmentId ?? Guid.CreateVersion7();
                session.VersionNumber = session.Request.ReplacesFileAttachmentId is { } replaces ? item.VersionOf(replaces) + 1 : 1;
                session.State = UploadSessionStates.Processed;
            }
        }

        public static byte[] Bytes(Session session) => session.Chunks.OrderBy(c => c.Key).SelectMany(c => c.Value).ToArray();

        private UploadSessionResponse Response(Session s) =>
            new(s.Id, s.Request.FormRecordId, s.Request.FieldDefinitionId, s.Request.OriginalFileName, s.Request.SizeBytes, ReportedChunkBytes ?? ChunkBytes, (int)Math.Ceiling(s.Request.SizeBytes / (double)ChunkBytes),
                s.Chunks.Keys.Order().ToList(), s.Chunks.Values.Sum(c => (long)c.Length), s.State, null, s.State, s.ExpiresOn,
                s.State is UploadSessionStates.Committed or UploadSessionStates.Processed ? s.AttachmentId : null, s.State is UploadSessionStates.Committed or UploadSessionStates.Processed ? s.VersionNumber : null, null);
    }

    /// <summary>The execution's staging cipher with a switchable outage of the duplicate-ledger MAC key operations (second AI review B2).</summary>
    private sealed class MacKeyOutageCipher(C13ImportWorld world, IImportStagingCipher inner) : IImportStagingCipher
    {
        public Task<ImportSealedObject> SealAsync(ImportObjectIdentity identity, ReadOnlyMemory<byte> plaintext, CancellationToken cancellationToken) => inner.SealAsync(identity, plaintext, cancellationToken);

        public Task<byte[]> OpenAsync(ImportObjectIdentity identity, ReadOnlyMemory<byte> ciphertext, string encryptionKeyReference, byte[] wrappedDataKey, CancellationToken cancellationToken) =>
            inner.OpenAsync(identity, ciphertext, encryptionKeyReference, wrappedDataKey, cancellationToken);

        public Task<ImportWrappedMacKey> WrapDuplicateMacKeyAsync(Guid organizationId, byte[] macKey, CancellationToken cancellationToken) =>
            world.MacKeyUnavailable?.Invoke() == true ? throw new EncryptionUnavailableException("the key service is unavailable") : inner.WrapDuplicateMacKeyAsync(organizationId, macKey, cancellationToken);

        public Task<byte[]> UnwrapDuplicateMacKeyAsync(Guid organizationId, string keyReference, byte[] wrappedKeyBytes, CancellationToken cancellationToken) =>
            world.MacKeyUnavailable?.Invoke() == true ? throw new EncryptionUnavailableException("the key service is unavailable") : inner.UnwrapDuplicateMacKeyAsync(organizationId, keyReference, wrappedKeyBytes, cancellationToken);
    }

    internal sealed class FakeScanner : IFileMalwareScanner
    {
        public bool Unavailable { get; set; }

        public int Scans { get; private set; }

        public string ScannerName => "Fake";

        public Task<ScanResult> ScanAsync(Stream content, long length, CancellationToken cancellationToken)
        {
            if (Unavailable)
            {
                throw new ScannerUnavailableException("scanner down");
            }

            Scans++;
            using var buffer = new MemoryStream();
            content.CopyTo(buffer);
            return Task.FromResult(Contains(buffer.ToArray(), FakeDocumentWriter.MalwareMarker) ? new ScanResult(ScanVerdicts.Infected, "Fake", "EICAR", null) : new ScanResult(ScanVerdicts.Clean, "Fake", null, null));
        }

        public Task<(bool Ready, string Detail)> ProbeAsync(CancellationToken cancellationToken) => Task.FromResult((!Unavailable, "fake"));
    }

    private sealed class Sessions(C13ImportWorld world) : IBrowserSessionStateAuthority
    {
        public Task<BrowserSessionState> CreateSessionAsync(DelegatedUserContext user, string sessionDigestBase64, DateTimeOffset absoluteExpiresOn, string? replacedSessionDigestBase64, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<BrowserSessionState> ValidateSessionAsync(DelegatedUserContext user, string sessionDigestBase64, CancellationToken cancellationToken) =>
            Task.FromResult(new BrowserSessionState(!world.InvalidSessions.Contains(sessionDigestBase64), null, null, Guid.CreateVersion7()));

        public Task<BrowserSessionState> RevokeSessionAsync(DelegatedUserContext user, string sessionDigestBase64, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
