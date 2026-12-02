using System.Reflection;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Application.Features.Search.FieldSearch;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14b round 2: search-builder option availability (OD-C14b-5 A, only options of searchable fields), per-option availability in the
/// authorized record projections (for option fields inside the projection), and the catalogue recovery hosted in the Worker only.
/// </summary>
public sealed class C14bSearchProjectionAndHostingTests
{
    private static readonly RequestContext Context = new(Guid.CreateVersion7(), Guid.CreateVersion7(), "https://issuer.invalid", "subject", "Tester", "assertion", Guid.CreateVersion7());
    private static readonly Guid Form = Guid.CreateVersion7();

    private sealed class Reader(IReadOnlyDictionary<Guid, string>? statuses) : IFieldOptionAvailabilityReader
    {
        public List<Guid> Asked { get; } = [];

        public Task<IReadOnlyDictionary<Guid, string>?> StatusesAsync(RequestContext context, Guid formDefinitionId, IReadOnlyCollection<Guid> fieldOptionIds, CancellationToken cancellationToken)
        {
            Asked.AddRange(fieldOptionIds);
            return Task.FromResult(statuses);
        }
    }

    private static T Stub<T>()
        where T : class => DispatchProxy.Create<T, PhaseC7ScopeVerificationTests.Stub<T>>();

    private static FieldSearchHandler Handler(AuthorityFieldSearchCapabilities capabilities, IFieldOptionAvailabilityReader? reader)
    {
        var limits = new FieldSearchLimits();
        var authority = Stub<IAuthorizationAuthorityClient>();
        return new FieldSearchHandler(limits, new PhaseC7FieldSearchTests.ApprovingPolicy(_ => capabilities), new Application.Features.Search.Verification.TrustedScopeVerifier(authority, Stub<IAcceptedRecordItemsReader>(), limits, TimeProvider.System),
            new FieldSearchAdmission(limits), authority, Stub<IOpaqueCursorProtector>(), Stub<IRecordDisplayDirectory>(), TimeProvider.System, optionAvailability: reader);
    }

    [Fact]
    public async Task SearchCapabilitiesAnnotateOptionsOfSearchableFieldsAndCanLeaveOutTheNoLongerAvailableGroup()
    {
        Guid open = Guid.CreateVersion7(), closed = Guid.CreateVersion7(), retired = Guid.CreateVersion7();
        var field = new AuthoritySearchableField(Guid.CreateVersion7(), "Status", "Option", ["equals"], [new FieldSearchOptionSnapshot(open, "Open"), new FieldSearchOptionSnapshot(closed, "Closed"), new FieldSearchOptionSnapshot(retired, "Retired")], 1);
        var capabilities = new AuthorityFieldSearchCapabilities(Form, true, 0, 1, [field], null, Guid.CreateVersion7());
        var reader = new Reader(new Dictionary<Guid, string> { [open] = "Available", [closed] = "DisabledByOrganization", [retired] = "DeactivatedByDesigner" });

        var all = await Handler(capabilities, reader).CapabilitiesAsync(Context, Form, TestContext.Current.CancellationToken);
        Assert.Equal(["Available", "DisabledByOrganization", "DeactivatedByDesigner"], all.Fields.Single().Options.Select(o => o.AvailabilityStatus));
        Assert.True(all.IncludesUnavailableOptions);
        // Only the options of the fields the caller may search were asked about.
        Assert.Equal([open, closed, retired], reader.Asked);

        var availableOnly = await Handler(capabilities, reader).CapabilitiesAsync(Context, Form, TestContext.Current.CancellationToken, includeUnavailable: false);
        Assert.Equal([open], availableOnly.Fields.Single().Options.Select(o => o.FieldOptionId));
        Assert.False(availableOnly.IncludesUnavailableOptions);

        // An unverified catalogue: no status (never "Available") and every option is still listed for finding historical records.
        var unverified = await Handler(capabilities, new Reader(null)).CapabilitiesAsync(Context, Form, TestContext.Current.CancellationToken, includeUnavailable: false);
        Assert.All(unverified.Fields.Single().Options, o => Assert.Null(o.AvailabilityStatus));
        Assert.Equal(3, unverified.Fields.Single().Options.Count);
        Assert.True(unverified.IncludesUnavailableOptions);
    }

    [Fact]
    public void ProjectedOptionsCarryTheirCurrentAvailabilityAndCauseAndNothingWhenTheCatalogueIsUnverified()
    {
        var field = Guid.CreateVersion7();
        var open = new FieldOption { FieldOptionId = Guid.CreateVersion7(), FieldDefinitionId = field, OptionKey = "open", OptionDisplayText = "Open", IsActive = true };
        var closed = new FieldOption { FieldOptionId = Guid.CreateVersion7(), FieldDefinitionId = field, OptionKey = "closed", OptionDisplayText = "Closed", IsActive = true };
        var retired = new FieldOption { FieldOptionId = Guid.CreateVersion7(), FieldDefinitionId = field, OptionKey = "retired", OptionDisplayText = "Retired", IsActive = false };
        CatalogHeadObservation[] heads = [new(CatalogTypeKeys.FieldOption, 1, CatalogHeadVerification.Verified), new(CatalogTypeKeys.ListOption, 1, CatalogHeadVerification.Verified)];
        var org = OptionAvailability.ForOrganization([closed.FieldOptionId], [], [], [], [], [], heads);

        Assert.Equal(("Available", (string?)null), Pair(RecordAvailabilityProjection.Option(open, org)));
        Assert.Equal(("DisabledByOrganization", "DISABLED_BY_ORGANIZATION"), Pair(RecordAvailabilityProjection.Option(closed, org)));
        Assert.Equal(("DeactivatedByDesigner", "DESIGNER_DEACTIVATED"), Pair(RecordAvailabilityProjection.Option(retired, org)));

        var unverified = OptionAvailability.ForOrganization([closed.FieldOptionId], [], [], [], [], [], heads.Take(1));
        Assert.Equal((null, null), Pair(RecordAvailabilityProjection.Option(closed, unverified)));
        Assert.Equal((null, null), Pair(RecordAvailabilityProjection.Option(closed, OptionAvailability.DesignerOnly)));

        static (string?, string?) Pair(Contracts.Features.FieldOptionResponse r) => (r.AvailabilityStatus, r.UnavailableCause);
    }

    [Fact]
    public void CatalogueRecoveryRunsInTheWorkerOnlyAndTheApiHostsNone()
    {
        Assert.DoesNotContain(typeof(Api.Composition.BusinessProblemHandler).Assembly.GetTypes(), t => t.Name.Contains("CatalogueRecovery", StringComparison.Ordinal));
        var worker = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Worker", "Program.cs"));
        var api = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Api", "Program.cs"));
        Assert.Contains("AddHostedService<EnterpriseForms.Worker.Features.Organizations.CatalogueRecoveryWorker>()", worker, StringComparison.Ordinal);
        Assert.Contains("AddBusinessInfrastructure", worker, StringComparison.Ordinal); // the Authority workload client and the recovery service
        Assert.DoesNotContain("CatalogueRecovery", api, StringComparison.Ordinal);
    }
}
