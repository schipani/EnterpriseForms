using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Documents.Documents;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports;
using EnterpriseForms.Application.Features.Exports.Download;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.Exports.Sweeping;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Infrastructure.Features.Documents;
using EnterpriseForms.Infrastructure.Features.Exports;
using EnterpriseForms.Integrity.Exports;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C12 WP2/WP3 test world: the export handlers, generation, download and sweeper run unchanged over in-memory stand-ins for the
/// business store (clone-on-read, write-back on commit, revision concurrency), the WP1 Authority port (scope, session binding, bind once,
/// ES256 signing, single-use download authorizations, revoke), object storage and the verified record source; the real export part
/// cipher runs with the Development/Testing key provider.
/// </summary>
internal sealed class C12ExportWorld
{
    public static readonly Guid Organization = Guid.CreateVersion7();
    public static readonly Guid OtherOrganization = Guid.CreateVersion7();
    public static readonly Guid Owner = Guid.CreateVersion7();
    public static readonly Guid Stranger = Guid.CreateVersion7();
    public static readonly Guid Form = Guid.CreateVersion7();
    public static readonly Guid FormVersion = Guid.CreateVersion7();
    public static readonly Guid TextField = Guid.CreateVersion7();
    public static readonly Guid NumberField = Guid.CreateVersion7();
    public static readonly Guid OptionField = Guid.CreateVersion7();
    public static readonly Guid FileField = Guid.CreateVersion7();
    public static readonly Guid Option = Guid.CreateVersion7();
    public const string SessionA = "c2Vzc2lvbi1hLWRpZ2VzdC0wMDAwMDAwMDAwMDAwMDA=";
    public const string SessionB = "c2Vzc2lvbi1iLWRpZ2VzdC0wMDAwMDAwMDAwMDAwMDA=";

    public C12ExportWorld(int records = 2, bool documents = false, string format = ExportFormats.JsonArchive, ExportOptions? options = null, Func<C12ExportWorld, IExportRecordSource>? recordSource = null)
    {
        Options = options ?? new ExportOptions();
        Clock = new MovableClock(DateTimeOffset.UtcNow);
        Store = new MemoryStore(this);
        Storage = new MemoryStorage();
        Authority = new FakeExportAuthority(this);
        Source = new FakeRecordSource();
        Incidents = new RecordingIncidents();
        var keys = new LocalDevelopmentKeyProvider(Microsoft.Extensions.Options.Options.Create(new EncryptionOptions
        {
            KeyProvider = EncryptionOptions.LocalDevelopmentProviderName,
            LocalDevelopmentKekBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            LocalDevelopmentKeyReference = "local-dev-kek-v1",
        }));
        Keys = keys;
        Cipher = new ExportArtifactCipher(keys);
        Format = format;
        for (var i = 0; i < records; i++)
        {
            Source.Add(Guid.CreateVersion7(), documents);
        }

        // C12 review finding 2: a world can run the real verified record source (over its own content fakes) instead of the stand-in.
        RecordSource = recordSource?.Invoke(this) ?? Source;
        Jobs = new ExportJobHandlers(Store, Authority, RecordSource, Clock, Options);
        Generation = new ExportGenerationService(Store, Authority, RecordSource, Cipher, Storage, Incidents, Clock, Options);
        Downloads = new ExportDownloadHandlers(Store, Authority, RecordSource, Cipher, Storage, new Sessions(this), Incidents, Clock, Options, new DocumentStreamOptions());
        Sweeper = new ExportSweeperService(Store, Authority, Storage, Clock, Options);
    }

    public ExportOptions Options { get; }

    public MovableClock Clock { get; }

    public MemoryStore Store { get; }

    public MemoryStorage Storage { get; }

    public FakeExportAuthority Authority { get; }

    public FakeRecordSource Source { get; }

    /// <summary>The record source the handlers use (the stand-in <see cref="Source"/> unless the world was built with another).</summary>
    public IExportRecordSource RecordSource { get; }

    /// <summary>The Authority-resolved records (record, form, operation, revision, parent); by default the stand-in source's records.</summary>
    public Func<IReadOnlyList<AuthorityExportResolvedRecord>>? ResolvedRecords { get; set; }

    public RecordingIncidents Incidents { get; }

    public IEncryptionKeyProvider Keys { get; }

    public IExportArtifactCipher Cipher { get; }

    public string Format { get; }

    public ExportJobHandlers Jobs { get; }

    public ExportGenerationService Generation { get; }

    public ExportDownloadHandlers Downloads { get; }

    public ExportSweeperService Sweeper { get; }

    public HashSet<string> InvalidSessions { get; } = [];

    public static RequestContext As(Guid user, string? session = SessionA, Guid? organization = null) =>
        new(organization ?? Organization, user, "https://issuer.invalid", "subject-" + user.ToString("N"), "Person", "assertion-" + user.ToString("N"), Guid.CreateVersion7()) { SessionDigestBase64 = session };

    public Contracts.Features.CreateExportRequest Request(bool documents = false, IReadOnlyList<Guid>? fields = null, bool stepUp = true) =>
        new(ExportIntents.AuthorizedProjection, Format, ExportScopeKinds.Form, Form, null, documents, false, fields, "America/Toronto", stepUp);

    /// <summary>Submits and advances until the job reaches a terminal or Ready state (each step's failure is rethrown).</summary>
    public async Task<Contracts.Features.ExportJobResponse> RunToEndAsync(RequestContext context, Guid exportJobId, int maximumSteps = 200)
    {
        Contracts.Features.ExportJobResponse response = await Jobs.GetAsync(context, exportJobId, CancellationToken.None);
        for (var i = 0; i < maximumSteps && response.ExportJobState is ExportJobStates.Admitted or ExportJobStates.Generating or ExportJobStates.Publishing; i++)
        {
            response = await Generation.AdvanceAsync(context, exportJobId, new Contracts.Features.AdvanceExportRequest(), CancellationToken.None);
        }

        return response;
    }

    public async Task<Contracts.Features.ExportJobResponse> SubmitAsync(RequestContext? context = null, bool documents = false, string key = "export-key-0001")
    {
        return await Jobs.SubmitAsync(context ?? As(Owner), Request(documents), key, CancellationToken.None);
    }

    public async Task<byte[]> DownloadAsync(RequestContext context, Guid exportJobId)
    {
        var authorization = await Downloads.AuthorizeAsync(context, exportJobId, new Contracts.Features.CreateExportDownloadAuthorizationRequest(true), CancellationToken.None);
        var content = await Downloads.DownloadAsync(context, exportJobId, authorization.DownloadAuthorizationId, CancellationToken.None);
        using var sink = new MemoryStream();
        await content.WriteTo(sink, CancellationToken.None);
        Assert.Equal(content.Length, sink.Length);
        return sink.ToArray();
    }

    // ------------------------------------------------------------------ business store

    internal sealed class MemoryStore(C12ExportWorld world) : IBusinessStore
    {
        public List<ExportJob> Jobs { get; } = [];

        public List<ExportJobRecord> Records { get; } = [];

        public List<ExportJobPart> Parts { get; } = [];

        public List<AuditEvent> Audit { get; } = [];

        public List<UserNotification> Notifications { get; } = [];

        /// <summary>When set, the next commit containing a part commit (step commit) throws before writing (crash between upload and commit).</summary>
        public bool FailNextStepCommit { get; set; }

        /// <summary>Invoked before each commit is applied (models a concurrent change between a step's start and its commit).</summary>
        public Action? BeforeCommit { get; set; }

        public Task<IBusinessScope> BeginScopeAsync(CancellationToken cancellationToken) => Task.FromResult(NewScope());

        private static T Clone<T>(T value) where T : class => (T)typeof(T).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(value, null)!;

        private IBusinessScope NewScope()
        {
            var trackedJobs = new List<(ExportJob Clone, long Revision)>();
            var trackedRecords = new List<ExportJobRecord>();
            var trackedParts = new List<ExportJobPart>();
            var addedJobs = new List<ExportJob>();
            var addedRecords = new List<ExportJobRecord>();
            var addedParts = new List<ExportJobPart>();
            var audit = new List<AuditEvent>();
            var notices = new List<UserNotification>();
            ExportJob Track(ExportJob job)
            {
                var clone = Clone(job);
                trackedJobs.Add((clone, job.JobRevisionNumber));
                return clone;
            }

            T TrackPart<T>(T value, List<T> into) where T : class
            {
                var clone = Clone(value);
                into.Add(clone);
                return clone;
            }

            Task Commit()
            {
                lock (this)
                {
                    BeforeCommit?.Invoke();
                    if (FailNextStepCommit && trackedParts.Any(p => p.PartCommittedOn is not null && Parts.Single(x => x.ExportJobPartId == p.ExportJobPartId).PartCommittedOn is null))
                    {
                        FailNextStepCommit = false;
                        throw new IOException("simulated crash between upload and commit");
                    }

                    foreach (var (clone, revision) in trackedJobs)
                    {
                        var stored = Jobs.Single(j => j.ExportJobId == clone.ExportJobId);
                        if (stored.JobRevisionNumber != revision && clone.JobRevisionNumber != revision)
                        {
                            throw new InvalidOperationException("concurrency conflict (job revision)");
                        }

                        if (clone.JobRevisionNumber != revision || !SameState(stored, clone))
                        {
                            Copy(clone, stored);
                        }
                    }

                    foreach (var clone in trackedRecords)
                    {
                        Copy(clone, Records.Single(r => r.ExportJobRecordId == clone.ExportJobRecordId));
                    }

                    foreach (var clone in trackedParts)
                    {
                        Copy(clone, Parts.Single(p => p.ExportJobPartId == clone.ExportJobPartId));
                    }

                    Jobs.AddRange(addedJobs.Select(Clone));
                    Records.AddRange(addedRecords.Select(Clone));
                    Parts.AddRange(addedParts.Select(Clone));
                    Audit.AddRange(audit);
                    foreach (var n in notices.Where(n => !Notifications.Any(x => x.RecipientUserId == n.RecipientUserId && x.NotificationKindName == n.NotificationKindName && x.TargetExportJobId == n.TargetExportJobId)))
                    {
                        Notifications.Add(n);
                    }

                    trackedJobs.Clear();
                    trackedRecords.Clear();
                    trackedParts.Clear();
                    addedJobs.Clear();
                    addedRecords.Clear();
                    addedParts.Clear();
                    audit.Clear();
                    notices.Clear();
                }

                return Task.CompletedTask;
            }

            var now = world.Clock.GetUtcNow();
            return C12ExportWorld.Create<IBusinessScope>((method, args) => method.Name switch
            {
                nameof(IBusinessScope.EnsureTenantAndUserProjectionAsync) => Task.CompletedTask,
                nameof(IBusinessScope.AcquireExportSubmissionLockAsync) => Task.CompletedTask,
                nameof(IBusinessScope.CountOpenExportJobsAsync) => Task.FromResult(Jobs.Count(j => j.TenantId == (Guid)args[0]! && j.RequestedByUserId == (Guid)args[1]! && ExportJobStates.IsOpen(j.ExportJobState)
                    && (j.AuthorityExportAuthorizationId != null || j.CreatedOn >= (DateTimeOffset)args[2]!))),
                nameof(IBusinessScope.FindExportJobByIdempotencyKeyAsync) => Task.FromResult(Jobs.FirstOrDefault(j => j.TenantId == (Guid)args[0]! && j.RequestedByUserId == (Guid)args[1]! && j.IdempotencyKeyText == (string)args[2]!) is { } k ? Track(k) : null),
                nameof(IBusinessScope.FindExportJobAsync) => Task.FromResult(Jobs.FirstOrDefault(j => j.TenantId == (Guid)args[0]! && j.RequestedByUserId == (Guid)args[1]! && j.ExportJobId == (Guid)args[2]!) is { } f ? Track(f) : null),
                nameof(IBusinessScope.GetExportJobsOfRequesterAsync) => Task.FromResult(Jobs.Where(j => j.TenantId == (Guid)args[0]! && j.RequestedByUserId == (Guid)args[1]! && j.AuthorityExportAuthorizationId != null)
                    .Where(j => args[2] is not DateTimeOffset before || j.CreatedOn < before || (j.CreatedOn == before && j.ExportJobId.CompareTo((Guid)args[3]!) < 0))
                    .OrderByDescending(j => j.CreatedOn).ThenByDescending(j => j.ExportJobId).Take((int)args[4]!).Select(Clone).ToList()),
                nameof(IBusinessScope.AddExportJob) => Stage(addedJobs, (ExportJob)args[0]!),
                nameof(IBusinessScope.AddExportJobRecords) => StageMany(addedRecords, (IEnumerable<ExportJobRecord>)args[0]!),
                nameof(IBusinessScope.GetExportJobRecordsAsync) => Task.FromResult(Records.Where(r => r.ExportJobId == (Guid)args[0]!).OrderBy(r => r.RecordSequenceNumber).Select(r => TrackPart(r, trackedRecords)).ToList()),
                nameof(IBusinessScope.AddExportJobPart) => Stage(addedParts, (ExportJobPart)args[0]!),
                nameof(IBusinessScope.GetExportJobPartsAsync) => Task.FromResult(Parts.Where(p => p.ExportJobId == (Guid)args[0]!).OrderBy(p => p.PartSequenceNumber).ThenBy(p => p.PartCreatedOn).Select(p => TrackPart(p, trackedParts)).ToList()),
                nameof(IBusinessScope.TryAcquireExportJobLeaseAsync) => Task.FromResult(Lease((Guid)args[0]!, (string)args[1]!, (DateTimeOffset)args[2]!, (DateTimeOffset)args[3]!)),
                nameof(IBusinessScope.ReleaseExportJobLeaseAsync) => Release((Guid)args[0]!, (string)args[1]!),
                nameof(IBusinessScope.RenewExportJobLeaseAsync) => Task.FromResult(Renew((Guid)args[0]!, (string)args[1]!, (DateTimeOffset)args[2]!, (DateTimeOffset)args[3]!)),
                nameof(IBusinessScope.GetExportJobsDueForSweepAsync) => Task.FromResult(Jobs.Where(j => (j.ExportJobState == ExportJobStates.Ready && j.ExpiresOn <= (DateTimeOffset)args[0]!)
                        || (ExportJobStates.IsOpen(j.ExportJobState) && j.GenerationDeadlineOn <= (DateTimeOffset)args[0]!)
                        || (j.ExportJobState == ExportJobStates.Admitted && j.AuthorityExportAuthorizationId == null && j.CreatedOn <= (DateTimeOffset)args[1]!))
                    .Take((int)args[2]!).Select(Track).ToList()),
                nameof(IBusinessScope.GetExportPartsDueForPurgeAsync) => Task.FromResult(Parts.Where(p => p.PartPurgedOn == null && ((p.PartCommittedOn == null && p.PartCreatedOn <= (DateTimeOffset)args[1]!)
                        || Jobs.Any(j => j.ExportJobId == p.ExportJobId && (j.ExportJobState is ExportJobStates.Cancelled or ExportJobStates.Invalidated or ExportJobStates.Expired
                            || (j.ExportJobState == ExportJobStates.Failed && (j.GenerationDeadlineOn <= (DateTimeOffset)args[0]! || j.LastErrorCode == null || !((IReadOnlyCollection<string>)args[2]!).Contains(j.LastErrorCode)))))))
                    .Take((int)args[3]!).Select(p => TrackPart(p, trackedParts)).ToList()),
                nameof(IBusinessScope.AddAuditEvent) => Stage(audit, (AuditEvent)args[0]!),
                nameof(IBusinessScope.InsertNotificationIfAbsentAsync) => StageTask(notices, (UserNotification)args[0]!),
                nameof(IBusinessScope.FindFormVersionAsync) => Task.FromResult<Domain.Features.FormDefinitions.FormVersion?>((Guid)args[0]! == FormVersion ? world.Source.Version : null),
                nameof(IBusinessScope.FindFormDefinitionAsync) => Task.FromResult<FormDefinition?>(new FormDefinition { FormDefinitionId = Form, TenantId = Organization, FormDefinitionName = "Inspection", CurrentFormVersionId = FormVersion }),
                nameof(IBusinessScope.GetFieldDefinitionsAsync) => Task.FromResult(world.Source.Fields.ToList()),
                // Governance owner claims (BL-DOCSEC-01 DS-2a WP-D generation tests): no business record projection in this world.
                nameof(IBusinessScope.GetFormRecordsAsync) => Task.FromResult(new List<Domain.Features.FormRecords.FormRecord>()),
                nameof(IBusinessScope.CommitAsync) => Commit(),
                nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
                _ => throw new NotSupportedException(method.Name),
            });
        }

        // The lease columns are written only by the lease statements (as in the real store, whose entity updates never include them).
        private static readonly string[] LeaseColumns = [nameof(ExportJob.JobLeaseOwnerText), nameof(ExportJob.JobLeaseExpiresOn)];

        private static bool SameState(ExportJob a, ExportJob b) =>
            typeof(ExportJob).GetProperties().Where(p => p.CanWrite && !LeaseColumns.Contains(p.Name)).All(p => JsonSerializer.Serialize(p.GetValue(a)) == JsonSerializer.Serialize(p.GetValue(b)));

        private static void Copy<T>(T from, T to)
        {
            foreach (var property in typeof(T).GetProperties().Where(p => p.CanWrite && !(typeof(T) == typeof(ExportJob) && LeaseColumns.Contains(p.Name))))
            {
                property.SetValue(to, property.GetValue(from));
            }
        }

        private bool Lease(Guid jobId, string owner, DateTimeOffset now, DateTimeOffset until)
        {
            lock (this)
            {
                var job = Jobs.Single(j => j.ExportJobId == jobId);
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
                var job = Jobs.Single(j => j.ExportJobId == jobId);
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
                var job = Jobs.Single(j => j.ExportJobId == jobId);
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

    // ------------------------------------------------------------------ storage

    internal sealed class MemoryStorage : IFileStorageProvider
    {
        public Dictionary<(StorageArea Area, string Key), byte[]> Objects { get; } = [];

        public bool Unavailable { get; set; }

        /// <summary>Invoked after each upload (models work that runs while a step is between its upload and its commit).</summary>
        public Func<StorageArea, string, Task>? AfterUpload { get; set; }

        public string ProviderName => "Memory";

        public Task StageChunkAsync(string objectKey, int chunkIndex, Stream content, long length, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task CommitStagedChunksAsync(string objectKey, int chunkCount, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(StorageArea area, string objectKey, CancellationToken cancellationToken) =>
            Unavailable ? throw new IOException("storage unavailable")
            : Objects.TryGetValue((area, objectKey), out var bytes) ? Task.FromResult<Stream>(new MemoryStream(bytes, writable: false))
            : area == StorageArea.Staging && !objectKey.StartsWith("imports/", StringComparison.Ordinal) ? throw new IOException("blob not found") : throw new StoredObjectMissingException(area); // DOC-MO1 (and C13 imports/): as the real provider

        public async Task UploadAsync(StorageArea area, string objectKey, Stream content, string contentType, CancellationToken cancellationToken)
        {
            if (Unavailable)
            {
                throw new IOException("storage unavailable");
            }

            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            lock (Objects)
            {
                Objects[(area, objectKey)] = buffer.ToArray();
            }

            if (AfterUpload is { } hook)
            {
                await hook(area, objectKey);
            }
        }

        public Task DeleteAsync(StorageArea area, string objectKey, CancellationToken cancellationToken)
        {
            if (Unavailable)
            {
                throw new IOException("storage unavailable");
            }

            Objects.Remove((area, objectKey));
            return Task.CompletedTask;
        }

        public Task<(bool Ready, string Detail)> ProbeAsync(CancellationToken cancellationToken) => Task.FromResult((true, "memory"));
    }

    // ------------------------------------------------------------------ Authority (WP1 port semantics)

    internal sealed class FakeExportAuthority(C12ExportWorld world) : IExportAuthorizationAuthority
    {
        public sealed class Authorization
        {
            public Guid AuthorizationId { get; init; }

            public Guid JobId { get; init; }

            public Guid UserId { get; init; }

            public Guid OrganizationId { get; init; }

            public string Session { get; set; } = string.Empty;

            public string RecordSetDigest { get; init; } = string.Empty;

            public string Format { get; init; } = string.Empty;

            public bool Revoked { get; set; }

            public string? RevokeReason { get; set; }

            public AuthorityExportPublication? Publication { get; set; }

            public string? BindDigest { get; set; }

            public DateTimeOffset Deadline { get; init; }

            public DateTimeOffset? ScopeExpiresOn { get; set; }
        }

        private readonly ECDsa seal = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public List<Authorization> Authorizations { get; } = [];

        public Dictionary<Guid, (Guid AuthorizationId, string Session, DateTimeOffset ExpiresOn, DateTimeOffset? ConsumedOn)> Downloads { get; } = [];

        public List<string> Calls { get; } = [];

        public List<byte[]> BoundManifests { get; } = [];

        public long Revision { get; set; } = 7;

        public string? ResolveRefusal { get; set; }

        public Func<string, AuthorityClientException?>? CheckFailure { get; set; }

        /// <summary>The bind stores the publication, then the response is lost (once).</summary>
        public bool LoseNextBindResponse { get; set; }

        public bool PublishOtherJobStatement { get; set; }

        /// <summary>Awaited before a bind is decided (holds a concurrent final step at its bind).</summary>
        public Func<Task>? BeforeBind { get; set; }

        /// <summary>When false the stand-in reports scopeExpiresOn without refusing past it (isolates the business recheck, finding 8).</summary>
        public bool EnforceScopeExpiry { get; set; } = true;

        public string KeyName { get; set; } = "export-manifest-seal-v1";

        public byte[] Spki => seal.ExportSubjectPublicKeyInfo();

        public Task<AuthorityExportScopeResolution> ResolveAsync(DelegatedUserContext user, AuthorityExportScopeRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("Resolve:" + request.Mode);
            if (ResolveRefusal is { } code)
            {
                throw new AuthorityClientException(code, ExportErrorCodes.StatusOf(code), false, "refused");
            }

            if (request.Mode != AuthorityExportResolveModes.Preview && request.StepUpEvidence is null)
            {
                throw new AuthorityClientException("STEP_UP_REQUIRED", 403, false, "step-up required");
            }

            var userId = UserOf(user);
            var records = world.ResolvedRecords?.Invoke().ToList() ?? world.Source.Records.Values.Select(r => new AuthorityExportResolvedRecord(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId, r.ContentRevision, null)).ToList();
            var digest = ExportManifestSealV1.RecordSetDigest(records.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId)));
            var fields = world.Source.Fields.Select(f => new AuthorityExportFieldClassification(Form, f.FieldDefinitionId, f.FieldDataType, f.FieldClassification, f.FieldProtectionMode)).ToList();
            Guid? authorizationId = null;
            DateTimeOffset? deadline = null;
            if (request.Mode == AuthorityExportResolveModes.Submit)
            {
                var existing = Authorizations.FirstOrDefault(a => a.JobId == request.ExportJobId);
                if (existing is null)
                {
                    existing = new Authorization
                    {
                        AuthorizationId = Guid.CreateVersion7(), JobId = request.ExportJobId!.Value, UserId = userId, OrganizationId = request.OrganizationId, Session = request.SessionDigestBase64,
                        RecordSetDigest = digest, Format = request.ExportFormat, Deadline = world.Clock.GetUtcNow().AddHours(24),
                    };
                    Authorizations.Add(existing);
                }

                authorizationId = existing.AuthorizationId;
                deadline = existing.Deadline;
            }
            else if (request.Mode == AuthorityExportResolveModes.Resume)
            {
                var existing = Authorizations.FirstOrDefault(a => a.JobId == request.ExportJobId && a.UserId == userId) ?? throw new AuthorityClientException(AuthorityExportErrorCodes.AuthorizationNotAvailable, 404, false);
                if (existing.Revoked)
                {
                    throw new AuthorityClientException(AuthorityExportErrorCodes.AuthorizationRevoked, 409, false);
                }

                if (existing.RecordSetDigest != digest)
                {
                    existing.Revoked = true;
                    throw new AuthorityClientException(AuthorityExportErrorCodes.ScopeChanged, 409, false);
                }

                existing.Session = request.SessionDigestBase64;
                authorizationId = existing.AuthorizationId;
                deadline = existing.Deadline;
            }

            return Task.FromResult(new AuthorityExportScopeResolution(request.Mode, authorizationId, request.ExportJobId, records, [Form], fields, new string('a', 64), digest, null, deadline, Revision, Guid.CreateVersion7()));
        }

        public Task<AuthorityExportCheckResult> CheckAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityExportCheckRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("Check:" + request.Purpose);
            if (CheckFailure?.Invoke(request.Purpose) is { } failure)
            {
                throw failure;
            }

            var a = Own(user, exportAuthorizationId, request.OrganizationId);
            if (a.Revoked)
            {
                throw new AuthorityClientException(AuthorityExportErrorCodes.AuthorizationRevoked, 409, false);
            }

            if (request.Purpose == AuthorityExportCheckPurposes.Download)
            {
                if (!Downloads.TryGetValue(request.ExportDownloadAuthorizationId!.Value, out var d) || d.AuthorizationId != a.AuthorizationId || d.ConsumedOn is null || d.Session != request.SessionDigestBase64)
                {
                    throw new AuthorityClientException(AuthorityExportErrorCodes.DownloadAuthorizationInvalid, 403, false);
                }
            }
            else if (request.Purpose == AuthorityExportCheckPurposes.PublishedRead)
            {
                // Finding 10: the requester's published read from any live session, until the artifact expiry.
                if (a.Publication is null || world.Clock.GetUtcNow() >= a.Publication.ArtifactExpiresOn)
                {
                    throw new AuthorityClientException(a.Publication is null ? AuthorityExportErrorCodes.NotReady : AuthorityExportErrorCodes.Expired, a.Publication is null ? 409 : 410, false);
                }
            }
            else if (a.Session != request.SessionDigestBase64)
            {
                throw new AuthorityClientException(AuthorityExportErrorCodes.ResumeRequired, 409, false);
            }

            if (EnforceScopeExpiry && request.Purpose != AuthorityExportCheckPurposes.PublishedRead && a.ScopeExpiresOn is { } scope && world.Clock.GetUtcNow() >= scope)
            {
                throw new AuthorityClientException(AuthorityExportErrorCodes.Expired, 410, false);
            }

            return Task.FromResult(new AuthorityExportCheckResult(a.AuthorizationId, a.JobId, a.RecordSetDigest, a.ScopeExpiresOn, a.Deadline, a.Publication?.ArtifactExpiresOn, Revision, a.Publication, Guid.CreateVersion7()));
        }

        public async Task<AuthorityExportPublication> BindPublicationAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityBindExportPublicationRequest request, CancellationToken cancellationToken)
        {
            if (BeforeBind is { } gate)
            {
                await gate();
            }

            return Bind(user, exportAuthorizationId, request);
        }

        private AuthorityExportPublication Bind(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityBindExportPublicationRequest request)
        {
            lock (this)
            {
                return BindLocked(user, exportAuthorizationId, request);
            }
        }

        private AuthorityExportPublication BindLocked(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityBindExportPublicationRequest request)
        {
            Calls.Add("Bind");
            var a = Own(user, exportAuthorizationId, request.OrganizationId);
            if (a.Revoked)
            {
                throw new AuthorityClientException(AuthorityExportErrorCodes.AuthorizationRevoked, 409, false);
            }

            var manifestBytes = Convert.FromBase64String(request.ManifestBase64);
            BoundManifests.Add(manifestBytes);
            var manifest = ExportManifestJsonV1.Parse(manifestBytes);
            var manifestSha = Convert.ToHexStringLower(SHA256.HashData(manifestBytes));
            var parts = ExportManifestSealV1.PartsDigest(request.Parts.Select(p => new ExportArtifactPartV1(p.PartSequence, p.PartAttemptId, p.CiphertextSha256Hex)));
            var bindDigest = manifestSha + parts + request.ContentSha256Hex;
            if (a.Publication is not null)
            {
                if (a.BindDigest == bindDigest)
                {
                    return a.Publication;
                }

                a.Revoked = true;
                throw new AuthorityClientException(AuthorityExportErrorCodes.PublicationConflict, 409, false);
            }

            if (manifest.RecordSetDigest != a.RecordSetDigest || manifest.ExportJobId != a.JobId || manifest.ExportAuthorizationId != a.AuthorizationId)
            {
                a.Revoked = true;
                throw new AuthorityClientException(AuthorityExportErrorCodes.ManifestRejected, 422, false);
            }

            var now = world.Clock.GetUtcNow();
            var published = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMillisecond), TimeSpan.Zero);
            var statement = new ExportManifestStatementV1(a.OrganizationId, PublishOtherJobStatement ? Guid.CreateVersion7() : a.JobId, a.AuthorizationId, a.UserId, a.RecordSetDigest, manifestSha, request.ContentSha256Hex, parts,
                ExportIntents.AuthorizedProjection, a.Format, published, KeyName, 1);
            var bytes = ExportManifestSealV1.Serialize(statement);
            var signature = seal.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            a.Publication = new AuthorityExportPublication(manifestSha, a.RecordSetDigest, parts, request.ContentSha256Hex, request.Parts, Convert.ToBase64String(bytes), Convert.ToBase64String(signature), "ES256", KeyName, 1, published, published.AddHours(24),
                manifest.WithheldDocuments?.Count ?? 0);
            a.BindDigest = bindDigest;
            if (LoseNextBindResponse)
            {
                LoseNextBindResponse = false;
                throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "response lost");
            }

            return a.Publication;
        }

        public Task<AuthorityExportDownloadAuthorizationIssued> IssueDownloadAuthorizationAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityIssueExportDownloadRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("Issue");
            var a = Own(user, exportAuthorizationId, request.OrganizationId);
            if (request.StepUpEvidence is null)
            {
                throw new AuthorityClientException("STEP_UP_REQUIRED", 403, false);
            }

            if (a.Revoked || a.Publication is null)
            {
                throw new AuthorityClientException(a.Revoked ? AuthorityExportErrorCodes.AuthorizationRevoked : AuthorityExportErrorCodes.NotReady, 409, false);
            }

            var id = Guid.CreateVersion7();
            Downloads[id] = (a.AuthorizationId, request.SessionDigestBase64, world.Clock.GetUtcNow().AddMinutes(5), null);
            return Task.FromResult(new AuthorityExportDownloadAuthorizationIssued(id, a.AuthorizationId, world.Clock.GetUtcNow().AddMinutes(5), Guid.CreateVersion7()));
        }

        public Task<AuthorityExportDownloadAdmission> ConsumeDownloadAuthorizationAsync(DelegatedUserContext user, Guid exportAuthorizationId, Guid exportDownloadAuthorizationId, AuthorityConsumeExportDownloadRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("Consume");
            var a = Own(user, exportAuthorizationId, request.OrganizationId);
            if (a.Revoked || !Downloads.TryGetValue(exportDownloadAuthorizationId, out var d) || d.AuthorizationId != a.AuthorizationId || d.ConsumedOn is not null || d.Session != request.SessionDigestBase64
                || world.Clock.GetUtcNow() >= d.ExpiresOn)
            {
                throw new AuthorityClientException(AuthorityExportErrorCodes.DownloadAuthorizationInvalid, 403, false);
            }

            Downloads[exportDownloadAuthorizationId] = d with { ConsumedOn = world.Clock.GetUtcNow() };
            return Task.FromResult(new AuthorityExportDownloadAdmission(exportDownloadAuthorizationId, a.AuthorizationId, a.JobId, world.Clock.GetUtcNow(), a.ScopeExpiresOn, Revision, a.Publication!, Guid.CreateVersion7()));
        }

        public Task<AuthorityExportRevocation> RevokeAsync(DelegatedUserContext user, AuthorityRevokeExportRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("Revoke");
            var a = Authorizations.First(x => x.AuthorizationId == request.ExportAuthorizationId || x.JobId == request.ExportJobId);
            if (a.UserId != UserOf(user))
            {
                throw new AuthorityClientException(AuthorityExportErrorCodes.AuthorizationNotAvailable, 404, false);
            }

            var already = a.Revoked;
            a.Revoked = true;
            a.RevokeReason ??= request.ReasonCode;
            return Task.FromResult(new AuthorityExportRevocation(a.AuthorizationId, a.JobId, world.Clock.GetUtcNow(), request.ReasonCode, already, Guid.CreateVersion7()));
        }

        public Task<AuthorityExportRevocation> RevokeAsWorkloadAsync(AuthorityRevokeExportRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("RevokeWorkload:" + request.ReasonCode);
            var a = Authorizations.FirstOrDefault(x => x.AuthorizationId == request.ExportAuthorizationId || x.JobId == request.ExportJobId)
                    ?? throw new AuthorityClientException(AuthorityExportErrorCodes.AuthorizationNotAvailable, 404, false);
            var already = a.Revoked;
            a.Revoked = true;
            a.RevokeReason ??= request.ReasonCode;
            return Task.FromResult(new AuthorityExportRevocation(a.AuthorizationId, a.JobId, world.Clock.GetUtcNow(), request.ReasonCode, already, Guid.CreateVersion7()));
        }

        /// <summary>BL-DOCSEC-01 DS-2a WP-D: the retained-version inventory per record (default: none retained, no history).</summary>
        public Func<AuthorityExportRetainedVersionInventoryRequest, AuthorityExportRetainedVersionInventory>? RetainedInventory { get; set; }

        public Task<AuthorityExportRetainedVersionInventory> GetRetainedVersionInventoryAsync(DelegatedUserContext user, Guid exportAuthorizationId, AuthorityExportRetainedVersionInventoryRequest request, CancellationToken cancellationToken)
        {
            Calls.Add("RetainedInventory");
            var a = Own(user, exportAuthorizationId, request.OrganizationId);
            if (a.Revoked)
            {
                throw new AuthorityClientException(AuthorityExportErrorCodes.AuthorizationRevoked, 409, false);
            }

            return Task.FromResult(RetainedInventory?.Invoke(request)
                ?? new AuthorityExportRetainedVersionInventory(request.FormRecordId, request.CommittedOperationId, world.Source.Records.TryGetValue(request.FormRecordId, out var known) ? known.ContentRevision : 1, [], [], Guid.CreateVersion7()));
        }

        public Task<AuthorityExportSigningKeys> GetSigningKeysAsync(CancellationToken cancellationToken)
        {
            var spki = seal.ExportSubjectPublicKeyInfo();
            return Task.FromResult(new AuthorityExportSigningKeys("ES256", ExportManifestSealV1.Domain, true,
                [new AuthorityExportSigningKey("export-manifest-seal-v1", 1, Convert.ToBase64String(spki), Convert.ToHexStringLower(SHA256.HashData(spki)), null, null, true)]));
        }

        private static Guid UserOf(DelegatedUserContext user) => Guid.ParseExact(user.SubjectIdentifier["subject-".Length..], "N");

        private Authorization Own(DelegatedUserContext user, Guid authorizationId, Guid organizationId)
        {
            var a = Authorizations.FirstOrDefault(x => x.AuthorizationId == authorizationId);
            return a is null || a.UserId != UserOf(user) || a.OrganizationId != organizationId || user.OrganizationId != organizationId
                ? throw new AuthorityClientException(AuthorityExportErrorCodes.AuthorizationNotAvailable, 404, false)
                : a;
        }
    }

    // ------------------------------------------------------------------ verified record source

    internal sealed class FakeRecordSource : IExportRecordSource
    {
        public Dictionary<Guid, ExportRecordContent> Records { get; } = [];

        public Dictionary<(Guid Attachment, int Version), byte[]> Documents { get; } = [];

        public List<FieldDefinition> Fields { get; } =
        [
            new() { FieldDefinitionId = TextField, FormDefinitionId = Form, FieldKey = "notes", FieldDisplayName = "Notes", FieldDataType = "String", FieldClassification = "Confidential", FieldProtectionMode = "ApplicationEncrypted" },
            new() { FieldDefinitionId = NumberField, FormDefinitionId = Form, FieldKey = "count", FieldDisplayName = "Count", FieldDataType = "Decimal", FieldClassification = "Internal" },
            new() { FieldDefinitionId = OptionField, FormDefinitionId = Form, FieldKey = "status", FieldDisplayName = "Status", FieldDataType = "Option", FieldClassification = "Internal" },
            new() { FieldDefinitionId = FileField, FormDefinitionId = Form, FieldKey = "files", FieldDisplayName = "Files", FieldDataType = "File", FieldClassification = "Confidential" },
        ];

        public Domain.Features.FormDefinitions.FormVersion Version { get; } = new()
        {
            FormVersionId = FormVersion,
            FormDefinitionId = Form,
            VersionNumber = 1,
            LayoutJson = """{"layoutSchemaVersion":2,"title":"Inspection","sections":[{"sectionKey":"main","title":"Main","gridColumns":4,"elements":[]}]}""",
        };

        /// <summary>Hook run before each record read (failure injection, concurrent changes).</summary>
        public Action<Guid>? BeforeRead { get; set; }

        /// <summary>Failure per record returned by publication and download re-verification.</summary>
        public Dictionary<Guid, string> VerifyFailures { get; } = [];

        public int VerifyCalls { get; private set; }

        /// <summary>Thrown by the next re-verification (a transient Authority outage after the download authorization was consumed).</summary>
        public Exception? VerifyThrows { get; set; }

        public string NotesText { get; set; } = "=HYPERLINK(\"https://attacker.invalid\")";

        public void Add(Guid recordId, bool documents)
        {
            var item = Guid.CreateVersion7();
            var values = new List<ExportValue>
            {
                new("FieldValue", item, TextField, null, "String", NotesText, null, null),
                new("FieldValue", Guid.CreateVersion7(), NumberField, null, "Decimal", "-12.50", null, null),
                new("FieldValue", Guid.CreateVersion7(), OptionField, null, "Option", "open", Option, "@Open"),
            };
            var docs = new List<ExportDocumentVersion>();
            if (documents)
            {
                var attachment = Guid.CreateVersion7();
                var bytes = RandomNumberGenerator.GetBytes(3000);
                Documents[(attachment, 1)] = bytes;
                docs.Add(new ExportDocumentVersion(attachment, 1, FileField, "../../etc/passwd:report.pdf", "application/pdf", bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)), false,
                    new ExportDocumentHandle(recordId, attachment, 1, "unused", new VerifiedDocumentEnvelope(2, "AES-256-GCM", 2, "ref", [], [], 0, null, null, null))));
            }

            Records[recordId] = new ExportRecordContent(recordId, Form, FormVersion, 3, Guid.CreateVersion7(), true, new string('b', 64), 4, "Submitted", null, values, docs,
                new Dictionary<Guid, string> { [TextField] = "Notes", [NumberField] = "Count", [OptionField] = "Status", [FileField] = "Files" });
        }

        /// <summary>Every record read request (BL-DOCSEC-01 DS-2a WP-D: the required retained versions it carried).</summary>
        public List<ExportRecordRequest> Requests { get; } = [];

        public Task<ExportRecordContent> ReadAsync(RequestContext context, ExportRecordRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            BeforeRead?.Invoke(request.FormRecordId);
            var content = Records[request.FormRecordId];
            if (content.CommittedOperationId != request.ExpectedCommittedOperationId)
            {
                throw new ExportRecordException(ExportRecordFailures.ContentChanged, "HEAD_CHANGED", request.FormRecordId);
            }

            var values = content.Values.Where(v => request.SelectedFieldDefinitionIds is null || request.SelectedFieldDefinitionIds.Contains(v.FieldDefinitionId)).ToList();
            return Task.FromResult(content with { Values = values, Documents = request.DocumentsIncluded ? content.Documents : [] });
        }

        /// <summary>BL-DOCSEC-01 DS-1: every export release decision asked of the source (the Authority's stand-in below).</summary>
        public BlDocSec01DocumentSecurityFake DocumentSecurity { get; } = new();

        public List<ExportDocumentReleaseRequest> ReleaseRequests { get; } = [];

        public async Task<DocumentContentReleaseDecision> AuthorizeDocumentReleaseAsync(RequestContext context, ExportDocumentReleaseRequest request, CancellationToken cancellationToken)
        {
            ReleaseRequests.Add(request);
            try
            {
                return await DocumentSecurity.DecideAsync(context, request.FormRecordId, request.FileAttachmentId, request.ReleasePurpose, cancellationToken,
                    attachmentVersionNumber: request.RetainedVersion ? request.VersionNumber : null, exportAuthorizationId: request.ExportAuthorizationId,
                    recordedDocumentSecurityLevel: request.RecordedDocumentSecurityLevel, recordedRegistrationRevision: request.RecordedRegistrationRevision);
            }
            catch (BusinessException ex)
            {
                // As the verified source: an undecided release is transient, a refused permission an access change.
                throw new ExportRecordException(ex.HttpStatusCode >= 500 ? ExportRecordFailures.Transient : ExportRecordFailures.AuthorizationChanged, ex.ErrorCode, request.FormRecordId, ex);
            }
        }

        /// <summary>Every document version the source decrypted (streamed).</summary>
        public List<(Guid FileAttachmentId, int VersionNumber)> Opened { get; } = [];

        /// <summary>WP-D review minor 5: the earlier revisions the source reads for record history (unset: not available, as the interface default).</summary>
        public Func<Guid, long, int, IReadOnlyList<ExportHistoricRevision>>? History { get; set; }

        public Task<IReadOnlyList<ExportHistoricRevision>> ReadHistoryAsync(RequestContext context, Guid formRecordId, long exportedRevision, int maximum, CancellationToken cancellationToken) =>
            History is { } history ? Task.FromResult(history(formRecordId, exportedRevision, maximum)) : throw new NotSupportedException("record history is not available from this source");

        /// <summary>BL-DOCSEC-01 DS-2a WP-D review M2: every withheld version whose stored ciphertext was checked, and an injected failure.</summary>
        public List<(Guid Attachment, int Version)> WithheldContentChecks { get; } = [];

        public Func<ExportDocumentHandle, Exception?>? WithheldContentFailure { get; set; }

        public Task VerifyWithheldContentAsync(RequestContext context, ExportDocumentHandle document, CancellationToken cancellationToken)
        {
            WithheldContentChecks.Add((document.FileAttachmentId, document.VersionNumber));
            return WithheldContentFailure?.Invoke(document) is { } failure ? Task.FromException(failure) : Task.CompletedTask;
        }

        public async Task OpenDocumentAsync(RequestContext context, ExportDocumentHandle document, DocumentContentReleaseDecision release, Stream sink, CancellationToken cancellationToken)
        {
            if (!release.Released)
            {
                throw new ExportRecordException(ExportRecordFailures.AuthorizationChanged, release.RefusalReasonCode ?? "REFUSED", document.FormRecordId);
            }

            Opened.Add((document.FileAttachmentId, document.VersionNumber));

            var bytes = Documents[(document.FileAttachmentId, document.VersionNumber)];
            // Arbitrary write sizes, as a segmented decryptor produces them.
            for (var offset = 0; offset < bytes.Length; offset += 1000)
            {
                await sink.WriteAsync(bytes.AsMemory(offset, Math.Min(1000, bytes.Length - offset)), cancellationToken);
            }
        }

        public Task<IReadOnlyDictionary<Guid, string>> VerifyAsync(RequestContext context, IReadOnlyList<ExportRecordExpectation> records, CancellationToken cancellationToken)
        {
            VerifyCalls++;
            if (VerifyThrows is { } thrown)
            {
                VerifyThrows = null;
                throw thrown;
            }

            var result = new Dictionary<Guid, string>();
            foreach (var record in records)
            {
                if (VerifyFailures.TryGetValue(record.FormRecordId, out var failure))
                {
                    result[record.FormRecordId] = failure;
                }
                else if (!Records.TryGetValue(record.FormRecordId, out var content) || content.CommittedOperationId != record.CommittedOperationId)
                {
                    result[record.FormRecordId] = ExportRecordFailures.ContentChanged;
                }
            }

            return Task.FromResult<IReadOnlyDictionary<Guid, string>>(result);
        }

        public Task<ExportPreviewFacts> PreviewAsync(RequestContext context, IReadOnlyList<(Guid FormRecordId, Guid CommittedOperationId)> records, bool documentsIncluded, IReadOnlySet<Guid>? selectedFieldDefinitionIds, CancellationToken cancellationToken) =>
            Task.FromResult(new ExportPreviewFacts(new Dictionary<Guid, int> { [TextField] = records.Count, [NumberField] = records.Count }, documentsIncluded ? Documents.Count : 0, Documents.Values.Sum(d => (long)d.Length)));
    }

    internal sealed class RecordingIncidents : ISecurityIncidentRecorder
    {
        public List<SecurityIncidentObservation> Observations { get; } = [];

        public Task RecordAsync(SecurityIncidentObservation observation, CancellationToken cancellationToken)
        {
            Observations.Add(observation);
            return Task.CompletedTask;
        }
    }

    private sealed class Sessions(C12ExportWorld world) : IBrowserSessionStateAuthority
    {
        public Task<BrowserSessionState> CreateSessionAsync(DelegatedUserContext user, string sessionDigestBase64, DateTimeOffset absoluteExpiresOn, string? replacedSessionDigestBase64, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<BrowserSessionState> ValidateSessionAsync(DelegatedUserContext user, string sessionDigestBase64, CancellationToken cancellationToken) =>
            Task.FromResult(new BrowserSessionState(!world.InvalidSessions.Contains(sessionDigestBase64), null, null, Guid.CreateVersion7()));

        public Task<BrowserSessionState> RevokeSessionAsync(DelegatedUserContext user, string sessionDigestBase64, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    internal sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        private long ticks;

        public void Advance(TimeSpan by)
        {
            now += by;
            ticks += by.Ticks;
        }

        public override DateTimeOffset GetUtcNow() => now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => ticks;
    }

    internal static T Create<T>(Func<MethodInfo, object?[], object?> handler)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, Forwarder<T>>();
        ((Forwarder<T>)(object)proxy).Handler = handler;
        return proxy;
    }
}
