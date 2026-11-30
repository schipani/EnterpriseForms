using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Notifications;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Domain.Features.Notifications;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13 (C-218, Dev/Test): the importer's saved mapping is returned on the job read so PG-076 can reopen the mapping step, as structure
/// only (no value, no header text, JSON exclusions only counted); another user's or organization's job stays one 404. Import notifications
/// carry their import job id so PG-009 can open PG-076 for that job.
/// </summary>
public sealed class C13ImportSavedMappingTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task TheRequesterReadsTheSavedCsvMappingWithoutHeadersAndOthersGetNotFound()
    {
        var world = new C13ImportWorld();
        var job = await world.UploadAsync(C13ImportWorld.Csv("Full Legal Name,Total Owed,Due By,Case Status,Legacy Key", "a,1,2026-01-01,open,K1"));
        Assert.Null((await world.Jobs.GetAsync(C13ImportWorld.ImporterContext, job.ImportJobId, Ct)).SavedMapping);

        var mapping = C13ImportWorld.StandardCsvMapping(duplicates: true) with { Presets = new ImportParsingPresets("dd/MM/yyyy", "fr-CA", "America/Toronto") };
        await world.MapAsync(job.ImportJobId, mapping);

        var read = await world.Jobs.GetAsync(C13ImportWorld.ImporterContext, job.ImportJobId, Ct);
        var saved = Assert.IsType<ImportSavedMappingResponse>(read.SavedMapping);
        Assert.Equal(mapping.Columns!.OrderBy(c => c.ColumnIndex).ToList(), saved.Columns!.ToList());
        Assert.Equal(new ImportParsingPresets("dd/MM/yyyy", "fr-CA", "America/Toronto"), saved.Presets);
        Assert.Equal((ImportOwnerSubjectKinds.User, (Guid?)null, true, false, 0), (saved.OwnerSubjectKind, saved.OwnerTeamId, saved.DuplicateDetection, saved.ExcludeFieldsNotInTargetVersion, saved.ExcludedSourceKeyCount));
        Assert.Empty(saved.ExcludedFieldIds);

        // Structure only: no header text and no cell value travels back.
        var wire = JsonSerializer.Serialize(read, Web);
        foreach (var sourceText in new[] { "Full Legal Name", "Total Owed", "Due By", "Case Status", "Legacy Key", "K1" })
        {
            Assert.DoesNotContain(sourceText, wire, StringComparison.Ordinal);
        }

        // The job list carries no mapping; another user and another organization still get the same 404.
        var page = await world.Jobs.ListAsync(C13ImportWorld.ImporterContext, null, Ct);
        Assert.Null(Assert.Single(page.Jobs).SavedMapping);
        foreach (var other in new[] { C13ImportWorld.As(C13ImportWorld.Stranger), C13ImportWorld.As(C13ImportWorld.Importer, organization: C13ImportWorld.OtherOrganization) })
        {
            Assert.Equal(ImportErrorCodes.NotFound, (await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.GetAsync(other, job.ImportJobId, Ct))).ErrorCode);
            Assert.Empty((await world.Jobs.ListAsync(other, null, Ct)).Jobs);
        }
    }

    [Fact]
    public async Task ExcludedJsonSourceKeysAreOnlyCountedNeverReturned()
    {
        var world = new C13ImportWorld();
        var json = Encoding.UTF8.GetBytes("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"name\":\"a\",\"secret-column\":\"SENTINEL-VALUE\",\"other-secret\":\"x\"}}]}");
        var job = await world.UploadAsync(json);
        await world.MapAsync(job.ImportJobId, C13ImportWorld.KeyMapping(excluded: ["secret-column", "other-secret"], duplicates: true));

        var read = await world.Jobs.GetAsync(C13ImportWorld.ImporterContext, job.ImportJobId, Ct);
        var saved = Assert.IsType<ImportSavedMappingResponse>(read.SavedMapping);
        Assert.Null(saved.Columns);
        Assert.Equal(2, saved.ExcludedSourceKeyCount);
        Assert.True(saved.DuplicateDetection);
        var wire = JsonSerializer.Serialize(read, Web);
        Assert.DoesNotContain("secret", wire, StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL", wire, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnreadableStoredMappingIsNotReturned()
    {
        var world = new C13ImportWorld();
        var job = await world.UploadAsync(C13ImportWorld.StandardCsv(1));
        await world.MapAsync(job.ImportJobId, C13ImportWorld.StandardCsvMapping());
        world.Store.Jobs.Single().MappingConfigurationJson = "{\"unexpected\":true}";
        var read = await world.Jobs.GetAsync(C13ImportWorld.ImporterContext, job.ImportJobId, Ct);
        Assert.Null(read.SavedMapping);
        Assert.True(read.MappingConfigured);
    }

    [Fact]
    public async Task ImportNotificationsCarryTheirImportJobIdToTheirRecipientOnly()
    {
        var world = new C13ImportWorld();
        var done = await world.ImportCsvAsync(2);
        var notice = Assert.Single(world.Store.Notifications, n => n.NotificationKindName == NotificationKinds.ImportCompleted);
        Assert.Equal(done.ImportJobId, notice.TargetImportJobId);

        var store = new ListingStore(world.Store.Notifications);
        var shares = C12ExportWorld.Create<IShareDetailsAuthority>((method, _) => throw new NotSupportedException("an import notification has no record target: " + method.Name));
        var handlers = new NotificationHandlers(store, shares, TimeProvider.System);

        var mine = await handlers.ListAsync(C13ImportWorld.ImporterContext, null, Ct);
        var item = Assert.Single(mine.Items, i => i.NotificationKindName == NotificationKinds.ImportCompleted);
        Assert.Equal((true, (Guid?)done.ImportJobId, (Guid?)null, (Guid?)null, (Guid?)null), (item.TargetAvailable, item.ImportJobId, item.ExportJobId, item.FormRecordId, item.UploadSessionId));
        Assert.Empty((await handlers.ListAsync(C13ImportWorld.As(C13ImportWorld.Stranger), null, Ct)).Items);
    }

    /// <summary>The notification listing reads only; every row belongs to the organization of the test world.</summary>
    private sealed class ListingStore(List<UserNotification> notifications) : IBusinessStore
    {
        public Task<IBusinessScope> BeginScopeAsync(CancellationToken cancellationToken) => Task.FromResult(C12ExportWorld.Create<IBusinessScope>((method, args) => method.Name switch
        {
            nameof(IBusinessScope.GetNotificationsAsync) => Task.FromResult(notifications.Where(n => n.TenantId == (Guid)args[0]! && n.RecipientUserId == (Guid)args[1]! && n.NotificationDismissedOn == null)
                .OrderByDescending(n => n.NotificationCreatedOn).Skip((int)args[3]!).Take((int)args[4]!).ToList()),
            nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
            _ => throw new NotSupportedException(method.Name),
        }));
    }
}
