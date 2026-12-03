using System.Reflection;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using EnterpriseForms.Application.Features.Search.FieldSearch;
using EnterpriseForms.Application.Features.Search.Verification;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Domain.Features.SecurityOperations;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C15: the Authority's batch verification answers <c>RECORD_CHALLENGE_REQUIRED</c> for a record protected by an access
/// challenge the caller has not unlocked in this session. The V1 trusted scope (VerifiedScan field search) excludes exactly that
/// record â€” no content, no match â€” and every other per-record failure still fails the whole scope; exports fail the record closed
/// as an access change, and no consumer records a false integrity incident for it.
/// </summary>
public sealed class C15BatchChallengeExclusionTests
{
    private static readonly RequestContext Context = new(Guid.CreateVersion7(), Guid.CreateVersion7(), "https://issuer.invalid", "subject", "Tester", "assertion", Guid.CreateVersion7());
    private static readonly Guid Form = Guid.CreateVersion7();

    private sealed class Records : IAcceptedRecordItemsReader
    {
        public Task<IReadOnlyList<StagedContentItem>> ReadObservedItemsAsync(Guid formRecordId, Guid committedOperationId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StagedContentItem>>([new StagedContentItem(ManifestItemKind.RecordHeader, formRecordId, Convert.ToBase64String(new byte[64]), Convert.ToBase64String(new byte[32]))]);

        public async Task<AcceptedRecordContent> ReadAcceptedContentAsync(Guid formRecordId, Guid committedOperationId, CancellationToken cancellationToken) =>
            new(await ReadObservedItemsAsync(formRecordId, committedOperationId, cancellationToken), new AcceptedRecordHeaderFacts(Form, "Submitted", Guid.Empty, null), []);
    }

    private static IAuthorizationAuthorityClient Authority(IReadOnlyList<CatalogueEntry> entries, Guid failing, string failureCode)
    {
        var snapshot = Guid.CreateVersion7();
        var proxy = DispatchProxy.Create<IAuthorizationAuthorityClient, PhaseC7ScopeVerificationTests.Stub<IAuthorizationAuthorityClient>>();
        ((PhaseC7ScopeVerificationTests.Stub<IAuthorizationAuthorityClient>)(object)proxy).Handler = (method, args) => method.Name switch
        {
            nameof(IAuthorizationAuthorityClient.IssueSearchCatalogueAsync) => Task.FromResult(new SearchCatalogue(snapshot, Context.OrganizationId, Form, 9, 9, 3, entries, DateTimeOffset.UtcNow.AddMinutes(5), Guid.Empty)),
            nameof(IAuthorizationAuthorityClient.VerifyRecordProjectionsAsync) => Task.FromResult(new VerifyRecordProjectionsResponse(
                ((VerifyRecordProjectionsRequest)args[1]!).Records.Select(r => r.FormRecordId == failing
                    ? new BatchVerificationResult(r.FormRecordId, false, failureCode, 0, null, false, [])
                    : new BatchVerificationResult(r.FormRecordId, true, null, 1, r.ExpectedCommittedOperationId, true, [new VerifiedProjectionItem(ManifestItemKind.RecordHeader, r.FormRecordId)])).ToList(), 9, Guid.Empty)),
            nameof(IAuthorizationAuthorityClient.ValidateSearchCatalogueAsync) => Task.FromResult(new CatalogueSnapshotValidation(snapshot, true, null, 9, 3, Guid.Empty)),
            _ => throw new NotSupportedException(method.Name),
        };
        return proxy;
    }

    private static List<CatalogueEntry> Entries(int count) =>
        Enumerable.Range(0, count).Select(_ => new CatalogueEntry(Guid.CreateVersion7(), 1, Guid.CreateVersion7(), false, false)).ToList();

    private static Task<VerifiedScope> VerifyAsync(IReadOnlyList<CatalogueEntry> entries, Guid failing, string failureCode) =>
        new TrustedScopeVerifier(Authority(entries, failing, failureCode), new Records(), new FieldSearchLimits(), TimeProvider.System).VerifyAsync(Context, Form, CancellationToken.None);

    [Fact]
    public async Task AChallengeLockedRecordIsExcludedFromTheVerifiedScopeAndNothingOfItsContentIsKept()
    {
        var entries = Entries(60);
        var locked = entries[55].FormRecordId;

        var scope = await VerifyAsync(entries, locked, RecordChallengeErrorCodes.Required);

        Assert.Equal(59, scope.Records.Count);
        Assert.DoesNotContain(scope.Records, r => r.FormRecordId == locked);
        Assert.Equal(1, scope.RecordsLockedByChallenge);
        // The catalogue count is the discoverable population the caller already sees; the locked record adds nothing else.
        Assert.Equal(60, scope.CatalogueEntryCount);
    }

    [Theory]
    [InlineData("ITEM_DIGEST_MISMATCH")]
    [InlineData("QUARANTINED")]
    [InlineData("KEY_UNAVAILABLE")]
    public async Task EveryOtherPerRecordFailureStillFailsTheWholeScope(string failureCode)
    {
        var entries = Entries(10);
        var refused = await Assert.ThrowsAsync<SearchException>(() => VerifyAsync(entries, entries[3].FormRecordId, failureCode));
        Assert.Equal(SearchErrorCodes.VerificationUnavailable, refused.ErrorCode);
    }

    [Fact]
    public void ExportsFailALockedRecordClosedAsAnAccessChangeAndNoConsumerRecordsAFalseIntegrityIncident()
    {
        Assert.Equal(ExportRecordFailures.AuthorizationChanged, VerifiedExportRecordSource.BatchNonIntegrityFailure(RecordChallengeErrorCodes.Required));
        Assert.Null(VerifiedExportRecordSource.BatchNonIntegrityFailure("ITEM_DIGEST_MISMATCH"));
        Assert.Null(SecurityIncidentClassifier.FromVerificationFailure(RecordChallengeErrorCodes.Required));
        Assert.Equal(SecurityIncidentTypes.ConfirmedIntegrityMismatch, SecurityIncidentClassifier.FromVerificationFailure("ITEM_DIGEST_MISMATCH"));
    }
}
