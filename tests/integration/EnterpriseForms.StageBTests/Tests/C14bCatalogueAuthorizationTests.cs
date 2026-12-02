using System.Net;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §3.2 (a)–(f), §3.8, §11 "Authorization" and "OD-C14b-9 C boundary"; AC-C14b-15, AC-C14b-28):
/// only the OrganizationOwner manages its organization's catalogues (Authority permissions manage_organization_catalog /
/// manage_organization_localization / manage_organization_settings); Designer, System Administrator, members and another organization's owner
/// are refused and nothing moves; the owner gains no record or form-design authority. Field-option overlays follow the owner's explicit
/// boundary: only forms the caller may already read through a DIRECT design or create_record grant (team grants do not count); an unreadable
/// form is refused exactly like a nonexistent one; create_record-only callers see and restrict only the current published version's options;
/// a grant revoked between prepare and commit refuses the commit; an overlay never re-enables a designer-deactivated option; orphaned
/// restrictions are counted only. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bCatalogueAuthorizationTests(StageBFixture fixture)
{
    private static Task<HttpResult> GrantFormAccessAsync(C14bCatalogue c, Guid formId, Guid[]? users = null, Guid[]? teams = null, Guid[]? revokeUsers = null) =>
        c.Fixture.Api.PostAsync($"/api/v1/form-definitions/{formId:D}/access", c.S.Token(c.S.Designer),
            new { grantUserIds = users ?? [], grantTeamIds = teams ?? [], revokeUserIds = revokeUsers ?? [], revokeTeamIds = Array.Empty<Guid>(), changeReason = "C14b Stage B" });

    [Fact]
    public async Task OnlyTheOrganizationOwnerChangesCataloguesAndTheOwnerGainsNoRecordOrDesignAuthority()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-authz-owner", workspace: true, additionalOwners: true);
        var other = await C14bCatalogue.NewAsync(fixture, "c14b-authz-other");
        var s = c.S;
        var regina = c.TimeZoneId("America/Regina");
        var heads = c.HeadRevisions();

        foreach (var user in new[] { s.Clerk, s.Reader, s.DesignerOnly, s.Administrator })
        {
            // Policy reads and writes, settings, list configurations, dependencies and affinities are refused for every non-owner.
            Assert.Equal(HttpStatusCode.Forbidden, (await c.GetPoliciesAsync(user, "TIME_ZONE")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await c.PutPoliciesAsync(user, "TIME_ZONE", [(regina, false)], heads["TIME_ZONE"])).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await c.BulkAsync(user, [("LANGUAGE", c.LanguageId("de"), false)], heads)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await c.PutSettingsAsync(user, zone: "America/Winnipeg")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Api.GetAsync("/api/v1/organization/catalog-lists", s.Token(user))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/list-dependencies", s.Token(user),
                new { parentOptionListId = c.GlobalListId("countries"), childOptionListId = c.GlobalListId("administrative_divisions_ca"), dependencies = Array.Empty<object>(), reasonText = C14bCatalogue.ReasonText }, Guid.NewGuid().ToString("N"), C14bCatalogue.ETag(heads["LIST_DEPENDENCY"]))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/option-affinities", s.Token(user),
                new { catalogTypeKey = "TIME_ZONE", affinities = Array.Empty<object>(), reasonText = C14bCatalogue.ReasonText }, Guid.NewGuid().ToString("N"), C14bCatalogue.ETag(heads["OPTION_AFFINITY"]))).Status);
            // Every member may still read the effective lookups and the organization settings.
            Assert.True((await c.LookupAsync(user, "catalog/time-zones")).IsSuccess);
            Assert.True((await c.SettingsAsync(user)).IsSuccess);
        }

        // Another organization's owner acts only on its own organization.
        Assert.True((await other.SetPoliciesAsync("TIME_ZONE", (other.TimeZoneId("America/Regina"), false))).IsSuccess);
        Assert.Equal(heads, c.HeadRevisions());
        Assert.True(c.AuthorityJournalCount("OrganizationCatalogCommandRejected") + c.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{c.Org}' AND event_outcome <> 'Success' AND event_action LIKE 'ORGANIZATION_%';") >= 1, "refusals are audited");

        // The second owner (owner role only, no form grant) manages catalogues but gains no record content or form design authority.
        var second = await c.PutPoliciesAsync(s.SecondOwner, "TIME_ZONE", [(regina, false)], heads["TIME_ZONE"]);
        Assert.True(second.IsSuccess, second.Body);
        var record = await s.CreateAccusedAsync(s.Clerk);
        Assert.False((await s.ProjectionAsync(s.SecondOwner, record)).IsSuccess);
        var field = await fixture.Api.PostAsync($"/api/v1/form-definitions/{s.AccusedFormId:D}/fields", s.Token(s.SecondOwner), new { fieldKey = "owner_field", fieldDisplayName = "Owner field", fieldDescription = string.Empty, fieldDataType = "String" });
        Assert.True(field.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, field.Body);
        var draft = await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{s.AccusedFormId:D}/draft", s.Token(s.SecondOwner), new { expectedDraftRevision = await s.CurrentDraftRevisionAsync(s.AccusedFormId), layoutJson = s.AccusedLayout() }, null);
        Assert.True(draft.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, draft.Body);
    }

    [Fact]
    public async Task FieldOptionOverlaysFollowTheOwnersDirectReadBoundaryAndOnlyEverNarrowAvailability()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-authz-od9c", additionalOwners: true);
        var s = c.S;
        var owner = s.SecondOwner;
        var form = await c.OptionFormAsync("Boundary", ["case_title"], ["case_status"]);
        var options = await c.OptionIdsAsync(form.FormId, "case_status");
        // A draft-only option (designers create live options before publication): visible only with design.
        var added = await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{form.FormId:D}/fields/{form.Fields["case_status"]:D}/options", s.Token(s.Designer),
            new { changes = new[] { new { fieldOptionId = (Guid?)null, optionKey = "pending", optionDisplayText = "Pending", optionSortOrder = 9, isActive = true } } }, null);
        Assert.True(added.IsSuccess, added.Body);
        var pending = (await c.OptionIdsAsync(form.FormId, "case_status"))["pending"];
        Task<HttpResult> Policies(string query = "") => c.GetPoliciesAsync(owner, "FIELD_OPTION", query);
        Task<HttpResult> Disable(Guid option, bool enabled = false) => c.PutPoliciesAsync(owner, "FIELD_OPTION", [(option, enabled)], c.Head("FIELD_OPTION").Revision);

        // No grant: the form is invisible and uncountable; its id is refused exactly like a nonexistent one (status and code).
        var unreadable = await Policies($"formDefinitionId={form.FormId:D}");
        var nonexistent = await Policies($"formDefinitionId={Guid.CreateVersion7():D}");
        Assert.Equal((nonexistent.Status, nonexistent.ErrorCode), (unreadable.Status, unreadable.ErrorCode));
        Assert.False(unreadable.IsSuccess);
        var listing = await Policies();
        Assert.True(listing.IsSuccess, listing.Body);
        Assert.DoesNotContain(form.FormId.ToString("D"), listing.Body, StringComparison.OrdinalIgnoreCase);
        var optionOfUnreadable = await Disable(options["closed"]);
        var unknownOption = await Disable(Guid.CreateVersion7());
        Assert.False(optionOfUnreadable.IsSuccess);
        Assert.Equal((unknownOption.Status, unknownOption.ErrorCode), (optionOfUnreadable.Status, optionOfUnreadable.ErrorCode));

        // A team-derived form grant does not qualify (M2).
        var team = await new C12ExportHarness(s).CreateTeamAsync(owner);
        Assert.True((await GrantFormAccessAsync(c, form.FormId, teams: [team])).IsSuccess);
        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        var viaTeam = await Disable(options["closed"]);
        Assert.Equal((unknownOption.Status, unknownOption.ErrorCode), (viaTeam.Status, viaTeam.ErrorCode));

        // A direct create_record grant: only the current published version's options are listed and restrictable (M1).
        Assert.True((await GrantFormAccessAsync(c, form.FormId, users: [owner.AuthorityUserId])).IsSuccess);
        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        var readable = await Policies($"formDefinitionId={form.FormId:D}");
        Assert.True(readable.IsSuccess, readable.Body);
        var listed = readable.Root.GetProperty("policies").EnumerateArray().Select(p => p.GetProperty("optionKey").GetString()).ToHashSet();
        Assert.Equal(new HashSet<string?> { "open", "closed", "archived" }, listed);
        Assert.False((await Disable(pending)).IsSuccess, "a draft-only option cannot be restricted by a create_record-only caller");
        var restricted = await Disable(options["closed"]);
        Assert.True(restricted.IsSuccess, restricted.Body);
        Assert.True(c.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{c.Org}' AND event_action = 'ORGANIZATION_CATALOG_OPTION_DISABLED' AND event_metadata_json::text LIKE '%FIELD_OPTION%';") >= 1);
        // The overlay never changed the form definition, a draft or a published version.
        Assert.Equal(1, c.BusinessCount($"SELECT count(*) FROM form_versions WHERE form_definition_id = '{form.FormId:D}';"));
        Assert.Equal("t", c.Business($"SELECT is_active FROM field_options WHERE field_option_id = '{options["closed"]:D}';"));

        // An overlay can only narrow: enabling a designer-deactivated option removes only the organization's restriction.
        var deactivated = await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{form.FormId:D}/fields/{form.Fields["case_status"]:D}/options", s.Token(s.Designer),
            new { changes = new[] { new { fieldOptionId = (Guid?)options["archived"], optionKey = "archived", optionDisplayText = "Archived", optionSortOrder = 3, isActive = false } } }, null);
        Assert.True(deactivated.IsSuccess, deactivated.Body);
        await Disable(options["archived"]);
        var enable = await Disable(options["archived"], enabled: true);
        Assert.True(enable.IsSuccess || enable.ErrorCode == "CATALOG_NO_CHANGE", enable.Body);
        var archived = (await Policies($"formDefinitionId={form.FormId:D}")).Root.GetProperty("policies").EnumerateArray().Single(p => p.GetProperty("optionKey").GetString() == "archived");
        Assert.Equal("DeactivatedByDesigner", archived.GetProperty("availabilityStatus").GetString());
        var create = await c.CreateRecordRawAsync(s.Clerk, form.FormId, new() { ["case_title"] = "Archived", ["case_status"] = "archived" });
        C14bCatalogue.AssertRefused(create, HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED");
        Assert.Contains("DESIGNER_DEACTIVATED", create.Body, StringComparison.Ordinal);

        // Re-review m-1: a commit after the caller's grant is revoked between prepare and commit is refused (Authority-checked at commit).
        var body = await c.AuthorityCatalogAsync("/head-body", new { organization_id = s.OrganizationId, catalog_type_key = "FIELD_OPTION" });
        Assert.True(body.IsSuccess, body.Body);
        var rows = (JsonArray)JsonNode.Parse(body.Root.GetProperty("body").GetProperty("option_policies").GetRawText())!;
        rows.Add(new JsonObject { ["catalog_option_id"] = options["open"].ToString("D"), ["is_option_enabled"] = false, ["catalog_option_key"] = null, ["form_definition_id"] = form.FormId.ToString("D") });
        var commandId = Guid.CreateVersion7();
        var prepared = await c.AuthorityCatalogAsync("/commands", new JsonObject
        {
            ["organization_id"] = c.Org,
            ["organization_catalog_command_id"] = commandId.ToString("D"),
            ["command_kind_name"] = "OPTION_POLICY_UPDATE",
            ["expected_head_revisions"] = new JsonArray(new JsonObject { ["catalog_type_key"] = "FIELD_OPTION", ["head_revision"] = c.Head("FIELD_OPTION").Revision }),
            ["candidate_bodies"] = new JsonArray(new JsonObject { ["catalog_type_key"] = "FIELD_OPTION", ["option_policies"] = rows }),
            ["change_reason"] = C14bCatalogue.ReasonText,
        }, owner, "c14b-" + Guid.NewGuid().ToString("N"));
        Assert.True(prepared.IsSuccess, prepared.Body);
        Assert.True((await GrantFormAccessAsync(c, form.FormId, revokeUsers: [owner.AuthorityUserId])).IsSuccess);
        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        var committed = await c.AuthorityCatalogAsync($"/commands/{commandId:D}/commit", new { organization_id = s.OrganizationId }, owner);
        Assert.False(committed.IsSuccess && committed.Root.GetProperty("command_state_name").GetString() == "Committed", "a revoked caller's command must not commit: " + committed.Body);
        Assert.NotEqual("Committed", c.CommandState(commandId));

        // M3: the form is unreadable again; the earlier restriction stays effective (fail-safe) and is counted, never listed.
        var orphaned = await Policies();
        Assert.True(orphaned.IsSuccess, orphaned.Body);
        Assert.Equal(1, orphaned.Root.GetProperty("unreadableFormRestrictionCount").GetInt32());
        Assert.DoesNotContain(form.FormId.ToString("D"), orphaned.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(options["closed"].ToString("D"), orphaned.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Closed", orphaned.Body, StringComparison.Ordinal);
        C14bCatalogue.AssertRefused(await c.CreateRecordRawAsync(s.Clerk, form.FormId, new() { ["case_title"] = "Closed", ["case_status"] = "closed" }), HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED");
    }

    [Fact]
    public async Task ARequiredFieldOfAnUnreadableFormIsProtectedWithoutDisclosingTheForm()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-authz-m10", additionalOwners: true);
        var s = c.S;
        // A required dropdown bound to an organization list, on a form the second owner cannot read.
        var created = await fixture.Api.PostAsync("/api/v1/option-lists", s.Token(s.Designer), new { optionListName = "Priority " + s.Name, optionListDescription = "C14b", items = new[] { new { optionKey = "high", optionDisplayText = "High" }, new { optionKey = "low", optionDisplayText = "Low" } } });
        Assert.True(created.Status == HttpStatusCode.Created, created.Body);
        var list = created.Root.GetProperty("optionListId").GetGuid();
        var formId = await s.CreateFormAsync("Secret priority " + s.Name, s.Clerk);
        var field = await c.AddListFieldAsync(formId, "secret_priority", list);
        await s.SaveDraftAsync(formId, C14LocalizationHarness.V3(StageBScenario.Layout("Secret", StageBScenario.Section("main", "Main", StageBScenario.Field(field, "select", "Secret priority", 4, required: true)))));
        await s.PublishAsync(formId, "required list field");

        var refused = await c.PutPoliciesAsync(s.SecondOwner, "LIST_OPTION", [(c.ListItemId(list, "high"), false), (c.ListItemId(list, "low"), false)], c.Head("LIST_OPTION").Revision);
        C14bCatalogue.AssertRefused(refused, HttpStatusCode.UnprocessableEntity, "REQUIRED_FIELD_WOULD_HAVE_NO_OPTION");
        Assert.Equal("FORM_NOT_READABLE", refused.Root.GetProperty("reason").GetString());
        Assert.DoesNotContain(formId.ToString("D"), refused.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret_priority", refused.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret", refused.Body, StringComparison.Ordinal);
        Assert.Equal(1L, c.Head("LIST_OPTION").Revision);
    }
}
