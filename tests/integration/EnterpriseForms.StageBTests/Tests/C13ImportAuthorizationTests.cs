using System.Text;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportAuthorizationTests; §3.4, §3.7; AC-C13-03, -04, -05, -13): who may import (import_records
/// and create_record on the target and on every child form, at creation, dry run and approval), grants (Security Administrators with
/// step-up, users only, never self), ownership (the importer or a team the importer belongs to; forged owner columns and cross-tenant ids
/// confer nothing), field restrictions and unknown or classification-claiming source keys, and tenant isolation on the real stack.
/// Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportAuthorizationTests(StageBFixture fixture)
{
    private async Task<C13ImportHarness> WorkspaceAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        return new C13ImportHarness(s);
    }

    private static object CsvMapping(params (int Index, string Target, string? Key)[] columns) => new
    {
        columns = columns.Select(c => new { columnIndex = c.Index, target = c.Target, fieldKey = c.Key }).ToArray(),
        excludedSourceKeys = (string[]?)null, excludeFieldsNotInTargetVersion = false, presets = new { dateFormat = "yyyy-MM-dd", numberFormat = "Invariant", timeZone = "Etc/UTC" },
        ownerSubjectKind = "User", ownerTeamId = (Guid?)null, duplicateDetection = false,
    };

    [Fact]
    public async Task WithoutTheImportPermissionAnImportIsRefusedAndOwnersOrDesignersGetNothing()
    {
        using var h = await WorkspaceAsync("c13-auth-permission");
        var s = h.Scenario;
        foreach (var user in new[] { s.Clerk, s.Designer, s.Administrator })
        {
            var session = await h.SessionAsync(user);
            var refused = await h.CreateAsync(user, session, s.AccusedFormId);
            Assert.Equal(403, (int)refused.Status);
            Assert.Equal("IMPORT_PERMISSION_REQUIRED", refused.ErrorCode);
        }

        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE tenant_id = '{s.OrganizationId:D}';"));

        // The permission alone, without record creation on the form, is not enough either.
        await h.GrantImporterAsync(s.AccusedFormId, s.DesignerOnly);
        var designerSession = await h.SessionAsync(s.DesignerOnly);
        Assert.Equal(403, (int)(await h.CreateAsync(s.DesignerOnly, designerSession, s.AccusedFormId)).Status);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE tenant_id = '{s.OrganizationId:D}';"));
    }

    [Fact]
    public async Task GrantsNeedASecurityAdministratorWithStepUpAndAreNeverSelfOrTeamGrants()
    {
        using var h = await WorkspaceAsync("c13-auth-self-grant");
        var s = h.Scenario;
        var self = await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{s.AccusedFormId:D}/record-importers", s.Token(s.Administrator),
            new { grantUserIds = new[] { s.Administrator.AuthorityUserId }, revokeUserIds = Array.Empty<Guid>(), useDevelopmentStepUp = true }, Guid.NewGuid().ToString("N"));
        Assert.False(self.IsSuccess, self.Body);
        var team = await h.Exports.CreateTeamAsync(s.Clerk);
        var teamGrant = await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{s.AccusedFormId:D}/record-importers", s.Token(s.Administrator),
            new { grantUserIds = new[] { team }, revokeUserIds = Array.Empty<Guid>(), useDevelopmentStepUp = true }, Guid.NewGuid().ToString("N"));
        Assert.False(teamGrant.IsSuccess, teamGrant.Body);
        Assert.False((await h.UpdateImportersAsync(s.AccusedFormId, [s.Clerk], [], stepUp: false)).IsSuccess); // no step-up
        Assert.False((await h.UpdateImportersAsync(s.AccusedFormId, [s.Clerk], [], stepUp: true, actor: s.Designer)).IsSuccess); // an organization owner and designer is not a security administrator
        Assert.False((await h.UpdateImportersAsync(s.AccusedFormId, [s.Clerk], [], stepUp: true, actor: s.Clerk)).IsSuccess);
        Assert.Equal("0", h.Authority($"SELECT count(*) FROM authority_relationship_edges WHERE organization_id = '{s.OrganizationId:D}' AND relationship_name = 'record_importer' AND removed_by_security_command_id IS NULL;"));

        // The legitimate grant is a journaled security command and an Authority edge.
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        Assert.Equal("1", h.Authority($"SELECT count(*) FROM authority_relationship_edges WHERE organization_id = '{s.OrganizationId:D}' AND relationship_name = 'record_importer' AND subject_entity_id = '{s.Clerk.AuthorityUserId:D}' AND removed_by_security_command_id IS NULL;"));
    }

    [Fact]
    public async Task EveryChildFormNeedsTheImportPermissionAndATreeImportsParentsBeforeChildren()
    {
        using var h = await WorkspaceAsync("c13-auth-child-form");
        var s = h.Scenario;
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var source = C13ImportHarness.AccusedJson(roots: 2, childrenPerRoot: 2);

        var (job, refused) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, source, C13ImportHarness.KeyMapping());
        Assert.Equal(403, (int)refused.Status);
        Assert.Equal("IMPORT_PERMISSION_REQUIRED", refused.ErrorCode);
        Assert.Equal(string.Empty, h.AuthorizationId(job));

        await h.GrantImporterAsync(s.AddressFormId, s.Clerk);
        var dryRun = await h.DryRunAsync(s.Clerk, session, job);
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal(6, dryRun.Root.GetProperty("validItemCount").GetInt32());
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());

        // Parent before child: every child's first content was committed after its parent's, in a later registration command, under its parent.
        var authorization = h.AuthorizationId(job);
        Assert.Equal("0", h.Authority($"SELECT count(*) FROM import_authorization_items c JOIN import_authorization_items p ON p.import_authorization_id = c.import_authorization_id AND p.item_path = c.parent_item_path WHERE c.import_authorization_id = '{authorization}' AND (c.first_content_committed_on < p.first_content_committed_on OR c.registered_by_security_command_id = p.registered_by_security_command_id OR c.parent_form_record_id <> p.derived_form_record_id);"));
        Assert.Equal("4", h.Authority($"SELECT count(*) FROM import_authorization_items WHERE import_authorization_id = '{authorization}' AND parent_item_path IS NOT NULL AND first_content_operation_id IS NOT NULL;"));
        Assert.Equal(4, h.BusinessCount($"SELECT count(*) FROM form_record_relationships r JOIN form_records c ON c.form_record_id = r.child_form_record_id WHERE r.tenant_id = '{s.OrganizationId:D}' AND r.form_relationship_definition_id = '{s.RelationshipId:D}' AND c.form_definition_id = '{s.AddressFormId:D}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM form_records c WHERE c.tenant_id = '{s.OrganizationId:D}' AND c.form_definition_id = '{s.AddressFormId:D}' AND (c.owner_user_id IS DISTINCT FROM NULL AND c.owner_user_id <> '{s.Clerk.AuthorityUserId:D}');"));
        Assert.All((await Task.WhenAll(h.DerivedRecordIds(job).Take(1).Select(id => s.ChildrenAsync(s.Clerk, id)))), r => Assert.True(r.IsSuccess, r.Body));

        // A child under a relationship key the parent form does not have is a row error (never a guess), its parent stays importable.
        var unrelated = C13ImportHarness.AccusedJson(roots: 1, childrenPerRoot: 1, relationshipKey: "unrelated_list");
        var (_, unrelatedDryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, unrelated, C13ImportHarness.KeyMapping());
        Assert.True(unrelatedDryRun.IsSuccess, unrelatedDryRun.Body);
        Assert.Equal(1, unrelatedDryRun.Root.GetProperty("errorItemCount").GetInt32());
        Assert.Equal(1, unrelatedDryRun.Root.GetProperty("validItemCount").GetInt32());
    }

    [Fact]
    public async Task ForgedOwnerColumnsAreRefusedOrIgnoredAndATeamOwnerOnlyWhenTheImporterIsAMember()
    {
        using var h = await WorkspaceAsync("c13-auth-owner");
        var s = h.Scenario;
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var csv = Encoding.UTF8.GetBytes($"given_name,family_name,owner_user_id\r\nAda,Lovelace,{s.Reader.AuthorityUserId:D}\r\n");

        // An owner column mapped onto a field (here the Guid field) is refused: it can only be marked Do not import.
        var (job, refused) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, csv, CsvMapping((0, "Field", "given_name"), (1, "Field", "family_name"), (2, "Field", "external_reference")));
        Assert.Equal("IMPORT_OWNER_CLAIM_MAPPING_REFUSED", refused.ErrorCode);
        Assert.True((await h.MapAsync(s.Clerk, session, job, CsvMapping((0, "Field", "given_name"), (1, "Field", "family_name"), (2, "DoNotImport", null)))).IsSuccess);
        Assert.True((await h.DryRunAsync(s.Clerk, session, job)).IsSuccess);
        Assert.True((await h.ApproveAsync(s.Clerk, session, job)).IsSuccess);
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM form_records WHERE tenant_id = '{s.OrganizationId:D}' AND owner_user_id = '{s.Reader.AuthorityUserId:D}';"));
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM form_records WHERE tenant_id = '{s.OrganizationId:D}' AND owner_user_id = '{s.Clerk.AuthorityUserId:D}' AND owner_team_id IS NULL;"));
        Assert.Equal("0", h.Authority($"SELECT count(*) FROM authority_relationship_edges WHERE organization_id = '{s.OrganizationId:D}' AND subject_entity_id = '{s.Reader.AuthorityUserId:D}' AND resource_type_name = 'form_record' AND removed_by_security_command_id IS NULL;"));

        // A team the importer is not a member of is refused at approval, and nothing is bound.
        var foreignTeam = await h.Exports.CreateTeamAsync(s.Reader);
        var (teamJob, teamDryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Alan", "Turing", "open")), C13ImportHarness.AccusedCsvMapping(owner: "Team", team: foreignTeam));
        Assert.True(teamDryRun.IsSuccess, teamDryRun.Body);
        Assert.Equal("IMPORT_OWNER_NOT_AVAILABLE", (await h.ApproveAsync(s.Clerk, session, teamJob)).ErrorCode);
        Assert.Equal(string.Empty, h.AuthorizationId(teamJob));
        Assert.True((await h.CancelAsync(s.Clerk, session, teamJob)).IsSuccess);

        // A team the importer is a member of owns the imported roots (in the Authority as in BusinessDb).
        var ownTeam = await h.Exports.CreateTeamAsync(s.Clerk);
        var owned = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Grace", "Hopper", "open")), C13ImportHarness.AccusedCsvMapping(owner: "Team", team: ownTeam));
        var record = h.DerivedRecordIds(owned).Single();
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM form_records WHERE form_record_id = '{record:D}' AND owner_team_id = '{ownTeam:D}' AND owner_user_id IS NULL;"));
        Assert.Equal($"Team|{ownTeam:D}", h.Authority($"SELECT owner_subject_kind_name || '|' || owner_team_id FROM import_authorizations WHERE import_job_id = '{owned:D}';"));
    }

    [Fact]
    public async Task CrossTenantTeamsAndFormsConferNothing()
    {
        using var h = await WorkspaceAsync("c13-auth-cross-tenant");
        var s = h.Scenario;
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var other = new StageBScenario(fixture, "c13-auth-cross-tenant-other");
        await other.BootstrapAsync();
        await other.BuildAccusedWorkspaceAsync();
        using var otherHarness = new C13ImportHarness(other);
        var otherTeam = await otherHarness.Exports.CreateTeamAsync(other.Clerk);

        // Another organization's form is no target (one refusal, nothing created).
        var foreignForm = await h.CreateAsync(s.Clerk, session, other.AccusedFormId);
        Assert.Contains((int)foreignForm.Status, new[] { 403, 404 });

        // Another organization's team is no owner.
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Ada", "Lovelace", "open")), C13ImportHarness.AccusedCsvMapping(owner: "Team", team: otherTeam));
        var approval = dryRun.IsSuccess ? await h.ApproveAsync(s.Clerk, session, job) : dryRun;
        Assert.False(approval.IsSuccess, approval.Body);
        Assert.Equal(string.Empty, h.AuthorizationId(job));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM form_records WHERE owner_team_id = '{otherTeam:D}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE tenant_id = '{other.OrganizationId:D}';"));
    }

    [Fact]
    public async Task FieldRestrictionsUnknownKeysAndSourceClaimsAreRefusedExcludedOrIgnored()
    {
        using var h = await WorkspaceAsync("c13-auth-fields");
        var s = h.Scenario;
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);

        // A CSV column onto a document field, or onto a key the form does not have, is refused before anything is approved.
        var csv = Encoding.UTF8.GetBytes("given_name,family_name,attachment\r\nAda,Lovelace,x\r\n");
        var (job, toFile) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, csv, CsvMapping((0, "Field", "given_name"), (1, "Field", "family_name"), (2, "Field", "case_documents")));
        Assert.Equal("IMPORT_CSV_SHAPE_UNSUPPORTED", toFile.ErrorCode);
        Assert.True((await h.MapAsync(s.Clerk, session, job, CsvMapping((0, "Field", "given_name"), (1, "Field", "family_name"), (2, "Field", "no_such_field")))).IsSuccess);
        Assert.Equal("IMPORT_MAPPING_INVALID", (await h.DryRunAsync(s.Clerk, session, job)).ErrorCode);
        Assert.Equal(string.Empty, h.AuthorizationId(job));
        Assert.True((await h.CancelAsync(s.Clerk, session, job)).IsSuccess);

        // A JSON source key that is no field of the form must be explicitly excluded; then its value is stored nowhere. Classification
        // and ownership claims are ignored and reported, never applied.
        var json = Encoding.UTF8.GetBytes("""{"format":"enterpriseforms.import.records.v1","records":[{"values":{"given_name":"Ada","family_name":"Lovelace","secret_column":"Unlisted-Value-7"},"classification":"Public","owner":"someone"}]}""");
        var (jsonJob, incomplete) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, json, C13ImportHarness.KeyMapping());
        Assert.Equal("MAPPING_INCOMPLETE", incomplete.ErrorCode);
        Assert.True((await h.MapAsync(s.Clerk, session, jsonJob, C13ImportHarness.KeyMapping(excluded: ["secret_column"]))).IsSuccess);
        var dryRun = await h.DryRunAsync(s.Clerk, session, jsonJob);
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Contains("IMPORT_OWNER_CLAIM_IGNORED", h.BusinessScalar($"SELECT coalesce(string_agg(row_issue_codes_json::text, ' '), '') FROM import_job_rows WHERE import_job_id = '{jsonJob:D}';"), StringComparison.Ordinal);
        Assert.DoesNotContain("secret_column", h.BusinessScalar($"SELECT mapping_configuration_json::text FROM import_jobs WHERE import_job_id = '{jsonJob:D}';"), StringComparison.Ordinal); // stored only as a keyed MAC
        Assert.True((await h.ApproveAsync(s.Clerk, session, jsonJob)).IsSuccess);
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, jsonJob)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM field_string_values WHERE tenant_id = '{s.OrganizationId:D}' AND string_value LIKE '%Unlisted-Value-7%';"));

        // The value is stored under the field's current policy: the imported given name sits in the store its field definition prescribes.
        var protection = h.BusinessScalar($"SELECT field_protection_mode FROM field_definitions WHERE field_definition_id = '{s.AccusedFields["given_name"]:D}';");
        var record = h.DerivedRecordIds(jsonJob).Single();
        var plain = h.BusinessCount($"SELECT count(*) FROM field_string_values WHERE form_record_id = '{record:D}' AND field_definition_id = '{s.AccusedFields["given_name"]:D}';");
        var sealedValue = h.BusinessCount($"SELECT count(*) FROM field_encrypted_values WHERE form_record_id = '{record:D}' AND field_definition_id = '{s.AccusedFields["given_name"]:D}';");
        Assert.Equal(1, plain + sealedValue);
        Assert.Equal(protection == "Standard" ? 1 : 0, plain); // never a plaintext copy of a protected field
    }

    [Fact]
    public async Task AnotherOrganizationsJobIsOneNotFound()
    {
        using var h = await WorkspaceAsync("c13-auth-tenant");
        var s = h.Scenario;
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var created = await h.CreateAsync(s.Clerk, session, s.AccusedFormId);
        var job = created.Root.GetProperty("importJobId").GetGuid();
        var other = new StageBScenario(fixture, "c13-auth-tenant-other");
        await other.BootstrapAsync();
        using var otherHarness = new C13ImportHarness(other);
        var otherSession = await otherHarness.SessionAsync(other.Clerk);
        Assert.Equal(404, (int)(await otherHarness.SendAsync(HttpMethod.Get, $"/api/v1/imports/{job:D}", other.Clerk, otherSession, null)).Status);
        Assert.Equal(404, (int)(await otherHarness.AdvanceAsync(other.Clerk, otherSession, job)).Status);
        Assert.Equal(404, (int)(await otherHarness.CancelAsync(other.Clerk, otherSession, job)).Status);
        var readerSession = await h.SessionAsync(s.Reader);
        Assert.Equal(404, (int)(await h.SendAsync(HttpMethod.Get, $"/api/v1/imports/{job:D}", s.Reader, readerSession, null)).Status);
        Assert.Equal(404, (int)(await h.ReportAsync(s.Reader, readerSession, job, "DryRun")).Status);
        Assert.Equal("Created", h.State(job));
    }

    /// <summary>
    /// Owner decision 2026-11-29 (item 2; ab6feadf): PG-076 lists the forms the person can create records in, so the server enforces the import
    /// permission at every step whatever the UI showed. The Clerk keeps record creation on the form throughout (proved at the end by creating a
    /// record) but, at the step under test, no longer holds import_records: job creation, source completion, dry run, approval and the
    /// execution step each answer 403 IMPORT_PERMISSION_REQUIRED, and no record, registration or approval results.
    /// </summary>
    [Theory]
    [InlineData("job-creation")]
    [InlineData("source-completion")]
    [InlineData("dry-run")]
    [InlineData("approval")]
    [InlineData("execution-step")]
    public async Task RecordCreationWithoutTheImportPermissionIsRefusedAtEveryImportStep(string step)
    {
        using var h = await WorkspaceAsync("c13-auth-create-only-" + step);
        var s = h.Scenario;
        var session = await h.SessionAsync(s.Clerk);
        var source = C13ImportHarness.Rows(2, "CreateOnly");
        Guid? job = null;
        HttpResult refused;
        if (step == "job-creation")
        {
            refused = await h.CreateAsync(s.Clerk, session, s.AccusedFormId); // never granted
        }
        else
        {
            await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
            var created = await h.CreateAsync(s.Clerk, session, s.AccusedFormId);
            Assert.True(created.IsSuccess, created.Body);
            job = created.Root.GetProperty("importJobId").GetGuid();
            var chunks = await h.UploadChunksAsync(s.Clerk, session, job.Value, source);
            if (step == "source-completion")
            {
                await h.RevokeImporterAsync(s.AccusedFormId, s.Clerk);
                refused = await h.CompleteSourceAsync(s.Clerk, session, job.Value, chunks, source.LongLength);
                Assert.Equal("Created", h.State(job.Value));
            }
            else
            {
                Assert.True((await h.CompleteSourceAsync(s.Clerk, session, job.Value, chunks, source.LongLength)).IsSuccess);
                Assert.True((await h.MapAsync(s.Clerk, session, job.Value, C13ImportHarness.AccusedCsvMapping())).IsSuccess);
                if (step == "dry-run")
                {
                    await h.RevokeImporterAsync(s.AccusedFormId, s.Clerk);
                    refused = await h.DryRunAsync(s.Clerk, session, job.Value);
                }
                else
                {
                    var dryRun = await h.DryRunAsync(s.Clerk, session, job.Value);
                    Assert.True(dryRun.IsSuccess, dryRun.Body);
                    if (step == "approval")
                    {
                        await h.RevokeImporterAsync(s.AccusedFormId, s.Clerk);
                        refused = await h.ApproveAsync(s.Clerk, session, job.Value);
                        Assert.Equal(string.Empty, h.AuthorizationId(job.Value));
                    }
                    else
                    {
                        Assert.True((await h.ApproveAsync(s.Clerk, session, job.Value)).IsSuccess);
                        await h.RevokeImporterAsync(s.AccusedFormId, s.Clerk);
                        refused = await h.AdvanceAsync(s.Clerk, session, job.Value);
                        Assert.Equal("Failed", h.State(job.Value));
                        Assert.Equal("IMPORT_PERMISSION_REQUIRED", h.LastError(job.Value));
                        Assert.Equal(0, h.AuthorityRegistered(job.Value));
                    }
                }
            }
        }

        Assert.Equal(403, (int)refused.Status);
        Assert.Equal("IMPORT_PERMISSION_REQUIRED", refused.ErrorCode);
        Assert.Equal(0, h.AccusedRecordCount());
        Assert.Equal(0, h.EffectiveRegistrationCommands());
        if (step != "execution-step")
        {
            Assert.Equal("0", h.Authority($"SELECT count(*) FROM import_authorizations WHERE organization_id = '{s.OrganizationId:D}';"));
        }

        if (step == "job-creation")
        {
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_jobs WHERE tenant_id = '{s.OrganizationId:D}';"));
        }

        // Record creation itself was held all along: the refusals were about importing only.
        await s.CreateAccusedAsync(s.Clerk);
        Assert.Equal(1, h.AccusedRecordCount());
        Assert.Equal(0, h.ImportIncidents());
    }

    /// <summary>
    /// Owner decision 2026-11-29 (item 3; 7bb87eb1): <c>GET /api/v1/teams/mine</c>, the PG-076 owner picker's source, lists exactly the active
    /// teams of the active organization of which the caller is an active member — ids and names only, no-store — and nothing about other
    /// teams or people. It confers nothing: the Authority remains the final ownership validator, so approving with a team the importer is not
    /// (or no longer) an active member of is still refused with IMPORT_OWNER_NOT_AVAILABLE, and a listed team is accepted.
    /// </summary>
    [Fact]
    public async Task TheOwnerPickerListsOnlyTheImportersActiveTeamsAndTheAuthorityStillValidatesTheOwner()
    {
        using var h = await WorkspaceAsync("c13-auth-my-teams");
        var s = h.Scenario;
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var none = await h.MyTeamsAsync(s.Clerk);
        Assert.Equal(200, none.Status);
        Assert.Empty(none.Teams);

        var own = await h.Exports.CreateTeamAsync(s.Clerk);
        var shared = await h.Exports.CreateTeamAsync(s.Clerk, s.Reader);
        var foreign = await h.Exports.CreateTeamAsync(s.Reader);
        var left = await h.Exports.CreateTeamAsync(s.Clerk);
        await h.Exports.RemoveTeamMemberAsync(left, s.Clerk);
        var other = new StageBScenario(fixture, "c13-auth-my-teams-other");
        await other.BootstrapAsync();
        using var otherHarness = new C13ImportHarness(other);
        var otherTeam = await otherHarness.Exports.CreateTeamAsync(other.Clerk);

        static List<Guid> Ids(List<System.Text.Json.JsonElement> teams) => teams.Select(t => t.GetProperty("teamId").GetGuid()).ToList();
        var mine = await h.MyTeamsAsync(s.Clerk);
        Assert.Equal(200, mine.Status);
        Assert.Contains("no-store", mine.CacheControl ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(new[] { own, shared }.Order(), Ids(mine.Teams).Order());
        Assert.DoesNotContain(foreign, Ids(mine.Teams));
        Assert.DoesNotContain(left, Ids(mine.Teams));
        Assert.DoesNotContain(otherTeam, Ids(mine.Teams));
        Assert.All(mine.Teams, t =>
        {
            Assert.Equal(["teamId", "teamName"], t.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            Assert.False(string.IsNullOrWhiteSpace(t.GetProperty("teamName").GetString()));
        });
        Assert.Equal(mine.Teams.Select(t => t.GetProperty("teamName").GetString()).Order(StringComparer.OrdinalIgnoreCase), mine.Teams.Select(t => t.GetProperty("teamName").GetString()));
        Assert.Equal(new[] { shared, foreign }.Order(), Ids((await h.MyTeamsAsync(s.Reader)).Teams).Order());
        Assert.Empty((await h.MyTeamsAsync(s.Administrator)).Teams); // a member of no team
        Assert.Equal([otherTeam], Ids((await otherHarness.MyTeamsAsync(other.Clerk)).Teams));

        // The Authority still validates: a team not listed (another member's team, or one the importer left) is refused at approval.
        foreach (var team in new[] { foreign, left, otherTeam })
        {
            var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Alan", "Turing", "open")), C13ImportHarness.AccusedCsvMapping(owner: "Team", team: team));
            var approval = dryRun.IsSuccess ? await h.ApproveAsync(s.Clerk, session, job) : dryRun;
            Assert.False(approval.IsSuccess, approval.Body);
            if (team != otherTeam)
            {
                Assert.Equal("IMPORT_OWNER_NOT_AVAILABLE", approval.ErrorCode);
            }

            Assert.Equal(string.Empty, h.AuthorizationId(job));
            if (!C13ImportHarness.TerminalStates.Contains(h.State(job)))
            {
                Assert.True((await h.CancelAsync(s.Clerk, session, job)).IsSuccess);
            }
        }

        // A listed team is accepted as the owner subject.
        var owned = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Grace", "Hopper", "open")), C13ImportHarness.AccusedCsvMapping(owner: "Team", team: shared));
        Assert.Equal($"Team|{shared:D}", h.Authority($"SELECT owner_subject_kind_name || '|' || owner_team_id FROM import_authorizations WHERE import_job_id = '{owned:D}';"));
        Assert.True((await h.CancelAsync(s.Clerk, session, owned)).IsSuccess);
        Assert.Equal(0, h.AccusedRecordCount());
    }
}
