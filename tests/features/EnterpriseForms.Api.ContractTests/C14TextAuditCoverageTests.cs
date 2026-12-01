using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Audit.Explorer;
using EnterpriseForms.Application.Features.FormRecords.History;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 (AC-C14-03, design §3.3): every audit action of the redaction catalog, every metadata key it shows or withholds, and every
/// audit and history presentation code is listed with an English meaning in <c>docs/architecture/c14-handoff/be-text-codes.md</c>,
/// from which L-I18N writes the client catalogs (the server returns codes and keys; its English labels are deprecated fallbacks).
/// A key labelled differently by different actions is listed per action as well, so the client can label it by action.
/// </summary>
public sealed class C14TextAuditCoverageTests
{
    private const string TextList = "be-text-codes.md";
    private const string ActionsSection = "## Audit actions";
    private const string KeysSection = "## Audit metadata keys";
    private const string PresentationSection = "## Audit and history presentation codes";

    /// <summary>Every (code, kind) the audit explorer, the command timeline and record history return for the client to render.</summary>
    public static IReadOnlyList<(string Code, string Kind, string English)> PresentationCodes { get; } =
    [
        .. AuditEventCatalog.PolicyCodes.Select(p => (p.Value, "withheldPolicy", p.Key)),
        (AuditEventCatalog.CatalogDescriptionSource, "descriptionSource", "The description is the action's catalog sentence"),
        (AuditEventCatalog.StoredEvidenceDescriptionSource, "descriptionSource", "Original stored description (evidence, shown unaltered, in its source language)"),
        (AuditExplorerHandlers.OrderingStatementCode, "statement", AuditExplorerHandlers.OrderingStatement),
        (AuditExplorerHandlers.EvidenceStatementCode, "statement", AuditExplorerHandlers.EvidenceStatement),
        (AuditExplorerHandlers.AccessStatementCode, "statement", AuditExplorerHandlers.AccessStatement),
        (SecurityCommandTimelineHandler.OrderingStatementCode, "statement", SecurityCommandTimelineHandler.OrderingStatement),
        (SecurityCommandTimelineHandler.EvidenceStatementCode, "statement", SecurityCommandTimelineHandler.EvidenceStatement),
        (SecurityCommandTimelineHandler.AccessStatementCode, "statement", SecurityCommandTimelineHandler.AccessStatement),
        (Application.Features.Audit.Overview.SecurityOverviewHandler.ListStatementCode, "statement", "Unresolved commands only, oldest first, at most {listLimit}; kind, state, revision and times only (rejected and effective commands are in the security-command timeline)"),
        (Application.Features.Audit.Overview.SecurityOverviewHandler.ArchiveStatementCode, "statement", "Delivery state of the Authority journal streams to the configured archive; outside production the archive is not immutable and Anchored means only that a local archive receipt was recorded"),
        (Application.Features.Audit.Overview.SecurityOverviewHandler.CoverageStatementCode, "statement", "Every current field protection decision with its latest Authority attestation (point in time; current versions only)"),
        (Application.Features.Audit.Overview.SecurityOverviewHandler.StalenessStatementCode, "statement", "Staleness is an organization-wide comparison, not a sign that this form changed or a new verification"),
        (Application.Features.Audit.Overview.SecurityOverviewHandler.FormNameStatementCode, "statement", Application.Features.Audit.Overview.SecurityOverviewHandler.FormNameStatement),
        (Application.Features.SecurityOperations.Incidents.SecurityIncidentHandlers.CoverageStatementCode, "statement", Application.Features.SecurityOperations.Incidents.SecurityIncidentHandlers.CoverageStatement),
        (Application.Features.SecurityOperations.Incidents.SecurityIncidentHandlers.EvidenceStatementCode, "statement", Application.Features.SecurityOperations.Incidents.SecurityIncidentHandlers.EvidenceStatement),
        (Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.SourceCode, "memberDirectory", Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.Source),
        (Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.FallbackSourceCode, "memberDirectory", Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.FallbackSource),
        (Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.CompleteCoverageCode, "memberDirectory", Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.CompleteCoverage),
        (Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.FallbackCoverageCode, "memberDirectory", Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.FallbackCoverage),
        (Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.RolesUnavailableCode, "memberDirectory", "The Authorization Authority roster is unavailable; no role or membership state is shown and no change can be made"),
        (AuditExplorerHandlers.DirectoryActorName, "auditActorName", "The actor's directory display name (user content, shown as given)"),
        (AuditExplorerHandlers.FormerMemberActorName, "auditActorName", "Former member"),
        (Application.Features.Dashboard.DashboardSectionHandlers.RecordScopeStatementCode, "statement", Application.Features.Dashboard.DashboardSectionHandlers.RecordScopeStatement),
        (Application.Features.Teams.ManageTeam.TeamDirectoryHandlers.SourceCode, "teamDirectory", Application.Features.Teams.ManageTeam.TeamDirectoryHandlers.Source),
        (Application.Features.Organizations.OrganizationOverviewHandler.ProjectionSourceCode, "organizationOverview", Application.Features.Organizations.OrganizationOverviewHandler.ProjectionSource),
        (Application.Features.Organizations.OrganizationOverviewHandler.ProjectionUnreadableCode, "organizationOverview", "The business projection could not be read"),
        (Application.Features.Organizations.OrganizationOverviewHandler.RosterUnavailableCode, "organizationOverview", "The Authorization Authority roster is unavailable"),
        (Application.Features.Organizations.OrganizationOverviewHandler.ProjectionAndRosterUnavailableCode, "organizationOverview", "The business projection could not be read; the Authorization Authority roster is unavailable"),
        (Application.Features.Organizations.OrganizationOverviewHandler.AuthenticationStatusCode, "organizationOverview", "Sign-in is delegated to the organization's identity provider; no application password exists. FIDO2-only enforcement is not configured and cannot be enabled until PB-08 is delivered."),
        (Application.Features.Search.FieldSearch.FieldSearchHandler.ScopeVerifiedCode, "searchScope", "Complete: all {scopeRecordCount} records of this form that you can find were verified at one Authority snapshot"),
        (Application.Features.Search.FieldSearch.FieldSearchHandler.ScopeVerifiedIndexFallbackCode, "searchScope", "As FIELD_SEARCH_SCOPE_VERIFIED; the search index could not answer, so every record in scope was verified"),
        (Application.Features.Search.FieldSearch.FieldSearchHandler.ScopeIndexedCode, "searchScope", "Complete: all {scopeRecordCount} records of this form that you can find were searched at one Authority snapshot"),
        ("FORM_ACCESS_AUTHORITY_STATE", "formAccess", "Authorization Authority (independent desired state, projection applied)"),
        (RecordHistoryHandler.ActorNameKinds.Directory, "historyActorName", "The user's directory display name (user content, shown as given)"),
        (RecordHistoryHandler.ActorNameKinds.UnknownUser, "historyActorName", "Unknown user"),
        (RecordHistoryHandler.ActorNameKinds.ProtectionMigrationSystem, "historyActorName", "System (field protection update)"),
    ];

    [Fact]
    public void EveryCatalogedAuditActionIsListedWithAnEnglishMeaning()
    {
        var listed = Rows(ActionsSection).Where(r => r.Count >= 4 && r[2].Length > 0).Select(r => r[0]).ToHashSet(StringComparer.Ordinal);
        var missing = AuditEventCatalog.Entries.Keys.Where(a => !listed.Contains(a)).Order(StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} audit action(s) missing from {ActionsSection}:\n" + string.Join("\n", ExpectedActionRows().Where(r => missing.Any(m => r.StartsWith("| `" + m + "`", StringComparison.Ordinal)))));
        Assert.Contains(Domain.Features.Audit.AuditActions.FormTranslationsPublished, listed);
        Assert.Contains(Domain.Features.Audit.AuditActions.FormDefinitionTranslationsUpdated, listed);
    }

    [Fact]
    public void EveryMetadataKeyIsListedAndKeysWithSeveralLabelsArePerAction()
    {
        var rows = Rows(KeysSection);
        var listed = rows.Where(r => r.Count >= 5 && r[3].Length > 0).Select(r => (Key: r[0], Action: r[1] is "—" or "" ? null : r[1])).ToHashSet();
        var missing = ExpectedKeyRows().Where(e => !listed.Contains((e.Key, e.Action))).ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} metadata key row(s) missing from {KeysSection}:\n" + string.Join("\n", missing.Select(m => m.Row)));
    }

    [Fact]
    public void EveryAuditAndHistoryPresentationCodeIsListed()
    {
        var listed = Rows(PresentationSection).Where(r => r.Count >= 4 && r[2].Length > 0).Select(r => (r[0], r[1])).ToHashSet();
        var missing = PresentationCodes.Where(p => !listed.Contains((p.Code, p.Kind))).Select(p => $"| `{p.Code}` | {p.Kind} | {p.English} | L-BE-TEXT |").ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} presentation code(s) missing from {PresentationSection}:\n" + string.Join("\n", missing));
        Assert.Equal(PresentationCodes.Count, PresentationCodes.Select(p => (p.Code, p.Kind)).Distinct().Count());
    }

    [Fact]
    public void EveryWithheldPolicyHasACodeAndTheTranslationActionsShowCodesAndCountsOnly()
    {
        Assert.All(AuditEventCatalog.Entries.Values.SelectMany(e => e.Withheld), w => Assert.True(AuditEventCatalog.PolicyCodes.ContainsKey(w.Policy), w.Key));
        foreach (var action in new[] { Domain.Features.Audit.AuditActions.FormTranslationsPublished, Domain.Features.Audit.AuditActions.FormDefinitionTranslationsUpdated })
        {
            var entry = AuditEventCatalog.Find(action)!;
            Assert.All(entry.Shown, r => Assert.Contains(r.Kind, new[] { AuditMetadataKind.Code, AuditMetadataKind.Count }));
            Assert.Equal(AuditDescriptionPolicy.Catalog, entry.DescriptionPolicy);
        }
    }

    /// <summary>Writes the expected rows to the file named by C14_HANDOFF_ROWS (a generator for the handoff list; never runs in CI).</summary>
    [Fact(Explicit = true)]
    public void WriteExpectedRows()
    {
        var path = Environment.GetEnvironmentVariable("C14_HANDOFF_ROWS") ?? Path.Combine(Path.GetTempPath(), "c14-handoff-rows.md");
        File.WriteAllLines(path, [ActionsSection, .. ExpectedActionRows(), string.Empty, KeysSection, .. ExpectedKeyRows().Select(k => k.Row), string.Empty, PresentationSection,
            .. PresentationCodes.Select(p => $"| `{p.Code}` | {p.Kind} | {p.English} | L-BE-TEXT |")]);
    }

    private static IEnumerable<string> ExpectedActionRows() =>
        AuditEventCatalog.Entries.Values.OrderBy(e => e.Action, StringComparer.Ordinal).Select(e => $"| `{e.Action}` | {Escape(e.Label)} | {Escape(e.Description)} | L-BE-TEXT (Audit) |");

    private static List<(string Key, string? Action, string Row)> ExpectedKeyRows()
    {
        var uses = AuditEventCatalog.Entries.Values
            .SelectMany(e => e.Shown.Select(r => (e.Action, r.Key, r.Label, Kind: r.Kind.ToString()))
                .Concat(e.Withheld.Select(w => (e.Action, w.Key, w.Label, Kind: "Withheld " + AuditEventCatalog.PolicyCodes[w.Policy]))))
            .ToList();
        var rows = new List<(string, string?, string)>();
        foreach (var key in uses.GroupBy(u => u.Key, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var labels = key.Select(u => u.Label).Distinct(StringComparer.Ordinal).ToList();
            var kinds = string.Join(", ", key.Select(u => u.Kind).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
            rows.Add((key.Key, null, $"| `{key.Key}` | — | {kinds} | {Escape(string.Join(" / ", labels))} | L-BE-TEXT (Audit) |"));
            if (labels.Count > 1)
            {
                foreach (var use in key.DistinctBy(u => u.Action).OrderBy(u => u.Action, StringComparer.Ordinal))
                {
                    rows.Add((key.Key, use.Action, $"| `{key.Key}` | `{use.Action}` | {use.Kind} | {Escape(use.Label)} | L-BE-TEXT (Audit) |"));
                }
            }
        }

        return rows;
    }

    private static string Escape(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);

    private static List<List<string>> Rows(string heading)
    {
        var lines = File.ReadAllLines(Path.Combine(RepositoryPaths.Root, "docs", "architecture", "c14-handoff", TextList));
        var start = Array.FindIndex(lines, l => l.TrimEnd() == heading);
        Assert.True(start >= 0, $"{TextList} has no section '{heading}'");
        var rows = new List<List<string>>();
        var header = true;
        for (var i = start + 1; i < lines.Length && !lines[i].StartsWith("## ", StringComparison.Ordinal); i++)
        {
            var line = lines[i].Trim();
            if (!line.StartsWith('|'))
            {
                header = true;
                continue;
            }

            if (header)
            {
                header = false; // the header row; the separator row follows
                continue;
            }

            var cells = line.Trim('|').Replace("\\|", "\u0001", StringComparison.Ordinal).Split('|').Select(c => c.Replace("\u0001", "|", StringComparison.Ordinal).Trim().Trim('`').Trim()).ToList();
            if (cells.All(c => c.Length > 0 && c.All(ch => ch is '-' or ':')))
            {
                continue;
            }

            rows.Add(cells);
        }

        return rows;
    }
}
