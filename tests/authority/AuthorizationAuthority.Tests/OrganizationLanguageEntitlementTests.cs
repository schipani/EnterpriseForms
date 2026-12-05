using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.OrganizationCatalogs;
using AuthorizationAuthority.Application.Features.PlatformOperators;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Infrastructure.Archive;
using EnterpriseForms.Integrity.Catalogs;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-LANG-01 (C-245, docs/architecture/BL_LANG_01_LANGUAGE_ENTITLEMENTS.md): the Authority-held language pack entitlement over the in-memory
/// store — the platform plane's set/get (permitted set, awaiting rule, default and <c>en</c> protection, revision CAS, no-op, operator and
/// offboarding fence), the organization's enable command (permission, cross-organization actor, not-permitted, idempotence, CAS), the heads
/// read, and the refusal of a default language that is not effective at Prepare and again at Commit.
/// </summary>
public sealed class OrganizationLanguageEntitlementTests
{
    private const string OperatorIssuer = "https://platform-operators.test.invalid/";
    private const string Justification = "Contract allows English, French and German (OPS-245)";

    private static readonly string[] Supported = ["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"];

    private readonly ImportWorld world = new();
    private readonly PlatformOperator operatorRow;

    public OrganizationLanguageEntitlementTests()
    {
        operatorRow = new PlatformOperator
        {
            PlatformOperatorId = Guid.CreateVersion7(),
            OperatorIssuerUri = OperatorIssuer,
            OperatorSubjectIdentifier = "operator-" + Guid.NewGuid().ToString("N"),
            OperatorDisplayName = "Alice Operator",
            OperatorEvidenceKindName = PlatformOperatorEvidenceKinds.SyntheticDevelopmentJws,
            SyntheticApprovalKeyIdentifier = "key-" + Guid.NewGuid().ToString("N")[..12],
            OperatorProvisionedOn = world.Clock.GetUtcNow(),
            OperatorStatusChangedOn = world.Clock.GetUtcNow(),
        };
        world.Store.PlatformOperators.Add(operatorRow);
    }

    private static CancellationToken Ct => ImportWorld.Ct;

    private AuthorizationAuthority.Domain.Features.Organizations.OrganizationAuthorizationState State => world.Store.Organizations.Single(o => o.OrganizationId == world.Org);

    private VerifiedActor Operator => new(OperatorIssuer, operatorRow.OperatorSubjectIdentifier, "platform-console");

    private OrganizationCatalogService Catalogs => new(world.Store, world.Clock, OrganizationCatalogOptions.ForEnvironment("Testing"));

    private OrganizationLanguageEntitlementService Service => new(world.Store, PlatformOperatorPolicy.Create(new PlatformOperatorOptions { Mode = PlatformOperatorPolicy.SyntheticMode }, "Testing"),
        new PlatformJournal(world.Store, new InMemorySecurityEventArchive(), new RecordingAlerts(), world.Clock), world.Clock);

    private static OrganizationCatalogBody Defaults(string language = "en") =>
        new(OrganizationCatalogTypeKeys.OrganizationDefaults, OrganizationDefaults: new CatalogOrganizationDefaultsRow("CA", null, "America/Toronto", language, "iso-24h", "en-ca"));

    private Task<OrganizationCatalogHeads> BootstrapAsync(string defaultLanguage = "en") =>
        Catalogs.BootstrapAsync(new BootstrapOrganizationCatalogueHeadsRequest(world.Org, Defaults(defaultLanguage)), Guid.CreateVersion7(), Ct);

    private Task<OrganizationLanguageEntitlementView> SetAsync(string[] permitted, long expected, string justification = Justification) =>
        Service.SetAsync(Operator, world.Org, new SetOrganizationLanguageEntitlementRequest(permitted, expected, justification), Guid.CreateVersion7(), Ct);

    private Task<OrganizationLanguageEntitlementView> GetAsync() => Service.GetAsync(Operator, world.Org, Guid.CreateVersion7(), Ct);

    private Task<OrganizationLanguageEntitlement> EnableAsync(Guid user, long expected, params string[] languages) =>
        Service.EnableAsync(ImportWorld.Actor(user), new EnableOrganizationLanguagesRequest(world.Org, languages, expected), Guid.CreateVersion7(), Ct);

    private static async Task<string> RefusedAsync(Func<Task> action) => (await Assert.ThrowsAsync<AuthorityException>(action)).ErrorCode;

    private int Journaled(string kind) => world.Store.Journal.Count(j => j.JournalEventKind == kind);

    // ---- the pinned supported set ----

    [Fact]
    public void TheSupportedSetIsTheTenLanguagesOfTheReferenceCatalogueInDisplayOrder()
    {
        Assert.Equal(Supported, OrganizationLanguageEntitlementRules.SupportedLanguageCodes);
        Assert.Equal(["en", "fr", "de"], OrganizationLanguageEntitlementRules.Ordered(["de", "fr", "en"]));
    }

    // ---- platform plane: get ----

    [Fact]
    public async Task WithoutARowTheOrganizationIsUnrestrictedAndTheHeadsCarryNoEntitlement()
    {
        await BootstrapAsync();
        var view = await GetAsync();
        Assert.False(view.IsRestricted);
        Assert.Equal(0, view.EntitlementRevision);
        Assert.Equal(Supported, view.PermittedLanguageCodes);
        Assert.Empty(view.AwaitingEnablementLanguageCodes);
        Assert.Equal(Supported, view.SupportedLanguageCodes);
        Assert.Equal("en", view.DefaultLanguageCode);
        Assert.Null(view.ModifiedOn);
        Assert.Null((await Catalogs.GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(world.Org), Guid.CreateVersion7(), Ct)).LanguageEntitlement);
        Assert.Equal(0, Journaled(OrganizationLanguageEntitlementService.ChangedEvent)); // a read is not audited
    }

    [Fact]
    public async Task ReadingNeedsAnActiveOperatorAndAKnownOrganization()
    {
        operatorRow.OperatorStatusName = PlatformOperatorStates.Suspended;
        Assert.Equal(AuthorityErrorCodes.PlatformOperatorNotActive, await RefusedAsync(() => GetAsync()));
        operatorRow.OperatorStatusName = PlatformOperatorStates.Active;
        var unknown = await Assert.ThrowsAsync<AuthorityException>(() => Service.GetAsync(Operator, Guid.CreateVersion7(), Guid.CreateVersion7(), Ct));
        Assert.Equal(404, unknown.HttpStatusCode);
        var stranger = await Assert.ThrowsAsync<AuthorityException>(() => Service.GetAsync(ImportWorld.Actor(world.OrganizationOwner), world.Org, Guid.CreateVersion7(), Ct));
        Assert.Equal(AuthorityErrorCodes.PlatformOperatorNotActive, stranger.ErrorCode); // an organization owner is no operator
    }

    // ---- platform plane: set ----

    [Fact]
    public async Task SettingFromNoRowCreatesRevisionOneWithNothingAwaitingAndAuditsBeforeReturning()
    {
        await BootstrapAsync();
        var view = await SetAsync(["de", "fr", "en"], 0);
        Assert.True(view.IsRestricted);
        Assert.Equal(1, view.EntitlementRevision);
        Assert.Equal(["en", "fr", "de"], view.PermittedLanguageCodes); // catalogue order
        Assert.Empty(view.AwaitingEnablementLanguageCodes); // the previous permitted set of a row-less organization is all ten
        var row = world.Store.LanguageEntitlements.Single();
        Assert.Equal(world.Org, row.OrganizationId);
        Assert.Equal(operatorRow.PlatformOperatorId, row.ModifiedByPlatformOperatorId);
        Assert.Null(row.ModifiedByAuthorityUserId);

        var entry = world.Store.Journal.Single(j => j.JournalEventKind == OrganizationLanguageEntitlementService.ChangedEvent);
        var body = JsonDocument.Parse(entry.JournalEventBodyJson).RootElement.GetProperty("body");
        Assert.Equal(operatorRow.PlatformOperatorId, body.GetProperty("platform_operator_id").GetGuid());
        Assert.Equal(["en", "fr", "de"], body.GetProperty("permitted_language_codes").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(1, body.GetProperty("entitlement_revision").GetInt64());
        Assert.DoesNotContain(Justification, entry.JournalEventBodyJson, StringComparison.Ordinal); // only its digest and length are kept

        var heads = await Catalogs.GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(world.Org), Guid.CreateVersion7(), Ct);
        Assert.Equal(new OrganizationLanguageEntitlement(["en", "fr", "de"], [], 1), heads.LanguageEntitlement, new EntitlementComparer());
    }

    [Fact]
    public async Task NewlyPermittedLanguagesAwaitEnablementWithdrawnOnesLeaveAndRePermittingAwaitsAgain()
    {
        await BootstrapAsync();
        await SetAsync(["en"], 0);
        var widened = await SetAsync(["en", "fr", "de", "es"], 1);
        Assert.Equal(["fr", "es", "de"], widened.AwaitingEnablementLanguageCodes); // permitting never enables
        Assert.Equal(2, widened.EntitlementRevision);

        var accepted = await EnableAsync(world.OrganizationOwner, 2, "fr");
        Assert.Equal(["es", "de"], accepted.AwaitingEnablementLanguageCodes);
        Assert.Equal(3, accepted.EntitlementRevision);

        var narrowed = await SetAsync(["en", "fr", "es"], 3);
        Assert.Equal(["es"], narrowed.AwaitingEnablementLanguageCodes); // de left the permitted set and so the awaiting set; fr stays accepted
        Assert.Equal(["en", "fr", "es"], narrowed.PermittedLanguageCodes);

        var again = await SetAsync(["en", "fr", "es", "de"], 4);
        Assert.Equal(["es", "de"], again.AwaitingEnablementLanguageCodes); // de was withdrawn, so permitting it again awaits again
        Assert.Equal(4, Journaled(OrganizationLanguageEntitlementService.ChangedEvent));
    }

    [Fact]
    public async Task TheSetMustBeANonEmptyDuplicateFreeSubsetOfTheTenWithEnglish()
    {
        await BootstrapAsync();
        foreach (var invalid in new[] { Array.Empty<string>(), ["fr"], ["en", "xx"], ["en", "en"], ["EN", "fr"], ["en", "zh"] })
        {
            Assert.Equal(OrganizationLanguageEntitlementErrorCodes.PermittedSetInvalid, await RefusedAsync(() => SetAsync(invalid, 0)));
        }

        Assert.Empty(world.Store.LanguageEntitlements);
        Assert.Equal(0, Journaled(OrganizationLanguageEntitlementService.ChangedEvent));
    }

    [Fact]
    public async Task TheDefaultLanguageCanNeverBeWithdrawn()
    {
        await BootstrapAsync("fr");
        Assert.Equal(OrganizationLanguageEntitlementErrorCodes.DefaultLanguageWithdrawn, await RefusedAsync(() => SetAsync(["en", "de"], 0)));
        Assert.Equal("fr", (await GetAsync()).DefaultLanguageCode);
        var allowed = await SetAsync(["en", "fr"], 0);
        Assert.Equal(["en", "fr"], allowed.PermittedLanguageCodes);
        Assert.Empty(allowed.AwaitingEnablementLanguageCodes);
    }

    [Fact]
    public async Task WithoutCatalogueHeadsTheSetCannotBeNarrowedBecauseTheDefaultIsUnverifiable()
    {
        Assert.Equal(OrganizationCatalogErrorCodes.HeadMissing, await RefusedAsync(() => SetAsync(["en", "it"], 0)));
        Assert.Empty(world.Store.LanguageEntitlements);
        Assert.Equal(0, Journaled(OrganizationLanguageEntitlementService.ChangedEvent));
    }

    [Fact]
    public async Task AStaleRevisionIsRefusedWithoutAChangeOrAnAuditEvent()
    {
        await BootstrapAsync();
        Assert.Equal(OrganizationLanguageEntitlementErrorCodes.RevisionStale, await RefusedAsync(() => SetAsync(["en", "fr"], 7)));
        await SetAsync(["en", "fr"], 0);
        Assert.Equal(OrganizationLanguageEntitlementErrorCodes.RevisionStale, await RefusedAsync(() => SetAsync(["en", "fr", "de"], 0)));
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => SetAsync(["en", "fr", "de"], 5));
        Assert.Equal(409, refused.HttpStatusCode);
        Assert.Equal(1, world.Store.LanguageEntitlements.Single().EntitlementRevision);
        Assert.Equal(1, Journaled(OrganizationLanguageEntitlementService.ChangedEvent));
    }

    [Fact]
    public async Task ResettingTheSamePermittedSetChangesNothing()
    {
        await BootstrapAsync();
        var first = await SetAsync(["en", "fr"], 0);
        var again = await SetAsync(["fr", "en"], 1);
        Assert.Equal(first.EntitlementRevision, again.EntitlementRevision);
        Assert.Equal(1, Journaled(OrganizationLanguageEntitlementService.ChangedEvent));
        var unrestricted = await SetAsync(Supported, 1);
        Assert.Equal(2, unrestricted.EntitlementRevision); // widening back to all ten is a change; the languages await enablement
        Assert.Equal(Supported.Skip(2).Order(StringComparer.Ordinal), unrestricted.AwaitingEnablementLanguageCodes.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AJustificationAnOperatorAndTheOffboardingFenceAreRequired()
    {
        await BootstrapAsync();
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, await RefusedAsync(() => SetAsync(["en", "fr"], 0, "short")));
        operatorRow.OperatorStatusName = PlatformOperatorStates.Suspended;
        Assert.Equal(AuthorityErrorCodes.PlatformOperatorNotActive, await RefusedAsync(() => SetAsync(["en", "fr"], 0)));
        operatorRow.OperatorStatusName = PlatformOperatorStates.Active;
        State.OrganizationWriteFenceEnabled = true;
        var fenced = await Assert.ThrowsAsync<AuthorityException>(() => SetAsync(["en", "fr"], 0));
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, fenced.ErrorCode);
        Assert.Equal(423, fenced.HttpStatusCode);
        State.OrganizationWriteFenceEnabled = false;
        Assert.Empty(world.Store.LanguageEntitlements);
        var unknown = await Assert.ThrowsAsync<AuthorityException>(() => Service.SetAsync(Operator, Guid.CreateVersion7(), new SetOrganizationLanguageEntitlementRequest(["en"], 0, Justification), Guid.CreateVersion7(), Ct));
        Assert.Equal(404, unknown.HttpStatusCode);
    }

    // ---- organization: enable ----

    [Fact]
    public async Task AnOrganizationWithoutARowHasNothingAwaitingSoEnablingIsASuccessfulNoOp()
    {
        await BootstrapAsync();
        var result = await EnableAsync(world.OrganizationOwner, 0, "fr", "de");
        Assert.Equal(0, result.EntitlementRevision);
        Assert.Equal(Supported, result.PermittedLanguageCodes);
        Assert.Empty(result.AwaitingEnablementLanguageCodes);
        Assert.Empty(world.Store.LanguageEntitlements);
        Assert.Equal(0, Journaled(OrganizationLanguageEntitlementService.EnabledEvent));
    }

    [Fact]
    public async Task OnlyTheLocalizationManagerEnablesAndOnlyPermittedLanguages()
    {
        await BootstrapAsync();
        await SetAsync(["en"], 0);
        await SetAsync(["en", "fr", "de"], 1);

        Assert.Equal(AuthorityErrorCodes.ActorNotBound, await RefusedAsync(() => EnableAsync(Guid.CreateVersion7(), 2, "fr")));
        Assert.Equal(OrganizationCatalogErrorCodes.PermissionRequired, await RefusedAsync(() => EnableAsync(world.Designer, 2, "fr")));
        Assert.Equal(OrganizationCatalogErrorCodes.PermissionRequired, await RefusedAsync(() => EnableAsync(world.Importer, 2, "fr")));
        Assert.Equal(OrganizationLanguageEntitlementErrorCodes.NotPermitted, await RefusedAsync(() => EnableAsync(world.OrganizationOwner, 2, "es")));
        Assert.Equal(OrganizationLanguageEntitlementErrorCodes.NotPermitted, await RefusedAsync(() => EnableAsync(world.OrganizationOwner, 2, "fr", "ru"))); // nothing is enabled partially
        Assert.Equal(["fr", "de"], world.Store.LanguageEntitlements.Single().AwaitingEnablementLanguageCodes);
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, await RefusedAsync(() => EnableAsync(world.OrganizationOwner, 2)));
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, await RefusedAsync(() => EnableAsync(world.OrganizationOwner, 2, "fr", "fr")));
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, await RefusedAsync(() => EnableAsync(world.OrganizationOwner, 2, "xx")));
        Assert.Equal(0, Journaled(OrganizationLanguageEntitlementService.EnabledEvent));
    }

    [Fact]
    public async Task ADifferentOrganizationsOwnerCannotEnableAnotherOrganizationsLanguages()
    {
        await BootstrapAsync();
        await SetAsync(["en"], 0);
        await SetAsync(["en", "fr"], 1);
        var foreignOwner = Guid.CreateVersion7();
        world.AddUser(world.OtherOrg, foreignOwner);
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => Service.EnableAsync(ImportWorld.Actor(foreignOwner),
            new EnableOrganizationLanguagesRequest(world.Org, ["fr"], 2), Guid.CreateVersion7(), Ct));
        Assert.Equal(AuthorityErrorCodes.ActorNotBound, refused.ErrorCode);
        Assert.Equal(["fr"], world.Store.LanguageEntitlements.Single().AwaitingEnablementLanguageCodes);
    }

    [Fact]
    public async Task EnablingClearsOnlyTheNamedLanguagesIsAuditedAndIsIdempotentWithAStaleRevisionOnlyOnARealChange()
    {
        await BootstrapAsync();
        await SetAsync(["en"], 0);
        await SetAsync(["en", "fr", "de"], 1);

        var first = await EnableAsync(world.OrganizationOwner, 2, "de");
        Assert.Equal(["fr"], first.AwaitingEnablementLanguageCodes);
        Assert.Equal(3, first.EntitlementRevision);
        var row = world.Store.LanguageEntitlements.Single();
        Assert.Equal(world.OrganizationOwner, row.ModifiedByAuthorityUserId);
        Assert.Null(row.ModifiedByPlatformOperatorId);
        var body = JsonDocument.Parse(world.Store.Journal.Single(j => j.JournalEventKind == OrganizationLanguageEntitlementService.EnabledEvent).JournalEventBodyJson).RootElement.GetProperty("body");
        Assert.Equal(["de"], body.GetProperty("enabled_language_codes").EnumerateArray().Select(e => e.GetString()).ToArray());

        var replay = await EnableAsync(world.OrganizationOwner, 2, "de"); // already accepted: success, whatever revision the caller holds
        Assert.Equal(3, replay.EntitlementRevision);
        Assert.Equal(1, Journaled(OrganizationLanguageEntitlementService.EnabledEvent));

        Assert.Equal(OrganizationLanguageEntitlementErrorCodes.RevisionStale, await RefusedAsync(() => EnableAsync(world.OrganizationOwner, 2, "fr")));
        var last = await EnableAsync(world.OrganizationOwner, 3, "fr", "de");
        Assert.Empty(last.AwaitingEnablementLanguageCodes);
        Assert.Equal(4, last.EntitlementRevision);
        Assert.Equal(["en", "fr", "de"], last.PermittedLanguageCodes);
    }

    [Fact]
    public async Task EnablingIsRefusedWhileTheOrganizationIsOffboarding()
    {
        await BootstrapAsync();
        await SetAsync(["en"], 0);
        await SetAsync(["en", "fr"], 1);
        State.OrganizationWriteFenceEnabled = true;
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await RefusedAsync(() => EnableAsync(world.OrganizationOwner, 2, "fr")));
        Assert.Equal(["fr"], world.Store.LanguageEntitlements.Single().AwaitingEnablementLanguageCodes);
    }

    [Fact]
    public async Task EnablingIsRefusedWhileTheOrganizationIsQuarantined()
    {
        await BootstrapAsync();
        await SetAsync(["en"], 0);
        await SetAsync(["en", "fr"], 1);
        State.IntegrityQuarantineEnabled = true;
        Assert.Equal(AuthorityErrorCodes.IntegrityQuarantine, await RefusedAsync(() => EnableAsync(world.OrganizationOwner, 2, "fr")));
        Assert.Equal(["fr"], world.Store.LanguageEntitlements.Single().AwaitingEnablementLanguageCodes);
    }

    // ---- the default language must be effective ----

    private Task<OrganizationCatalogCommandView> PrepareDefaultsAsync(string language, long expectedRevision = 1) =>
        Catalogs.PrepareAsync(ImportWorld.Actor(world.OrganizationOwner), new PrepareOrganizationCatalogCommandRequest(world.Org, Guid.CreateVersion7(), OrganizationCatalogCommandKinds.OrganizationSettingsUpdate,
            [new CatalogPolicyFenceEntry(OrganizationCatalogTypeKeys.OrganizationDefaults, expectedRevision)], [Defaults(language)]), "key-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), Ct);

    [Fact]
    public async Task ADefaultLanguageThatIsNotPermittedOrAwaitingEnablementIsRefusedAtPrepare()
    {
        await BootstrapAsync();
        await SetAsync(["en"], 0);
        await SetAsync(["en", "fr"], 1); // fr is permitted but awaiting; de is not permitted
        Assert.Equal(OrganizationLanguageEntitlementErrorCodes.NotPermitted, await RefusedAsync(() => PrepareDefaultsAsync("fr")));
        Assert.Equal(OrganizationLanguageEntitlementErrorCodes.NotPermitted, await RefusedAsync(() => PrepareDefaultsAsync("de")));
        Assert.DoesNotContain(world.Store.CatalogCommands, c => c.CommandKindName == OrganizationCatalogCommandKinds.OrganizationSettingsUpdate);

        await EnableAsync(world.OrganizationOwner, 2, "fr");
        var prepared = await PrepareDefaultsAsync("fr");
        Assert.Equal(OrganizationCatalogCommandStates.Prepared, prepared.CommandStateName);
    }

    [Fact]
    public async Task AnOrganizationWithoutARowMayStillChooseAnySupportedDefaultLanguage()
    {
        await BootstrapAsync();
        Assert.Equal(OrganizationCatalogCommandStates.Prepared, (await PrepareDefaultsAsync("zh-Hans")).CommandStateName);
    }

    [Fact]
    public async Task AWithdrawalBetweenPrepareAndCommitAbandonsTheCommandAtCommit()
    {
        await BootstrapAsync();
        await SetAsync(["en"], 0);
        await SetAsync(["en", "fr"], 1);
        await EnableAsync(world.OrganizationOwner, 2, "fr");
        var prepared = await PrepareDefaultsAsync("fr");
        await SetAsync(["en"], 3); // the platform withdraws fr while the command waits (the default is still en, so this is allowed)

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => Catalogs.CommitAsync(ImportWorld.Actor(world.OrganizationOwner), world.Org, prepared.OrganizationCatalogCommandId, Guid.CreateVersion7(), Ct));
        Assert.Equal(OrganizationLanguageEntitlementErrorCodes.NotPermitted, refused.ErrorCode);
        Assert.Equal(OrganizationCatalogCommandStates.Abandoned, world.Store.CatalogCommands.Single(c => c.OrganizationCatalogCommandId == prepared.OrganizationCatalogCommandId).CommandStateName);
    }

    private sealed class EntitlementComparer : IEqualityComparer<OrganizationLanguageEntitlement?>
    {
        public bool Equals(OrganizationLanguageEntitlement? x, OrganizationLanguageEntitlement? y) =>
            x is not null && y is not null && x.EntitlementRevision == y.EntitlementRevision && x.PermittedLanguageCodes.SequenceEqual(y.PermittedLanguageCodes) && x.AwaitingEnablementLanguageCodes.SequenceEqual(y.AwaitingEnablementLanguageCodes);

        public int GetHashCode(OrganizationLanguageEntitlement? obj) => obj?.EntitlementRevision.GetHashCode() ?? 0;
    }
}
