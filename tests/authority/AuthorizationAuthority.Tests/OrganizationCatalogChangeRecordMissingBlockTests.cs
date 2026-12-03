using System.Reflection;
using System.Security.Claims;
using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Api.Features.OrganizationCatalogs;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.OrganizationCatalogs;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;
using EnterpriseForms.Integrity.Catalogs;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C14b (design §3.7.2–§3.7.4, lane L-AUTH-BLOCK): a Committed command whose business change record is missing (reason
/// CHANGE_RECORD_MISSING, sent by the business recovery after a hostile removal) or whose operator reconciliation rebuild did not verify
/// (reason RECONCILIATION_UNVERIFIED) is blocked even when the rows still show the previous digest;
/// the benign-race rule (committed or previous digest ⇒ no change) stays for every other block report. The block stays a workload-only route.
/// </summary>
public sealed class OrganizationCatalogChangeRecordMissingBlockTests
{
    private static readonly Guid Vancouver = Guid.CreateVersion7();

    private readonly ImportWorld world = new();
    private readonly TestProjection.RecordingAlerts alerts = new();

    private OrganizationCatalogService Service => new(world.Store, world.Clock, OrganizationCatalogOptions.ForEnvironment("Testing"), alerts: alerts);

    private static CancellationToken Ct => ImportWorld.Ct;

    private static string Hex(byte[]? bytes) => Convert.ToHexStringLower(bytes ?? []);

    private OrganizationCatalogHead Head(string key) => world.Store.CatalogHeads.Single(h => h.OrganizationId == world.Org && h.CatalogTypeKey == key);

    private async Task<OrganizationCatalogCommandView> CommittedTimeZoneCommandAsync()
    {
        await Service.BootstrapAsync(new BootstrapOrganizationCatalogueHeadsRequest(world.Org,
            new OrganizationCatalogBody(OrganizationCatalogTypeKeys.OrganizationDefaults, OrganizationDefaults: new CatalogOrganizationDefaultsRow("CA", null, "America/Toronto", "en", "iso-24h", "en-ca"))), Guid.CreateVersion7(), Ct);
        var command = await Service.PrepareAsync(ImportWorld.Actor(world.OrganizationOwner), new PrepareOrganizationCatalogCommandRequest(world.Org, Guid.CreateVersion7(), OrganizationCatalogCommandKinds.OptionPolicyUpdate,
            [new CatalogPolicyFenceEntry(OrganizationCatalogTypeKeys.TimeZone, 1)],
            [new OrganizationCatalogBody(OrganizationCatalogTypeKeys.TimeZone, OptionPolicies: [new CatalogOptionPolicyRow(Vancouver, false, "America/Vancouver")])], null, null),
            "key-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), Ct);
        var committed = await Service.CommitAsync(null, world.Org, command.OrganizationCatalogCommandId, Guid.CreateVersion7(), Ct);
        Assert.Equal(OrganizationCatalogCommandStates.Committed, committed.CommandStateName);
        Assert.NotNull(Head(OrganizationCatalogTypeKeys.TimeZone).PreviousPolicyDigest);
        return committed;
    }

    private Task<OrganizationCatalogCommandView> BlockAsync(OrganizationCatalogCommandView command, string reason, string digest) =>
        Service.BlockAsync(command.OrganizationCatalogCommandId, new BlockOrganizationCatalogCommandRequest(world.Org, reason, [new(OrganizationCatalogTypeKeys.TimeZone, digest)]), Guid.CreateVersion7(), Ct);

    [Theory]
    [InlineData(OrganizationCatalogService.ChangeRecordMissingReason)]
    [InlineData(OrganizationCatalogService.ReconciliationUnverifiedReason)]
    [InlineData(OrganizationCatalogService.SwitchFailedReason)]
    public async Task APreviousDigestWithAMissingChangeRecordOrAFailedReconciliationBlocksTheCommandAndJournalsTheIncident(string reason)
    {
        var command = await CommittedTimeZoneCommandAsync();
        var previous = Hex(Head(OrganizationCatalogTypeKeys.TimeZone).PreviousPolicyDigest);

        var blocked = await BlockAsync(command, reason, previous);

        Assert.Equal(OrganizationCatalogCommandStates.RecoveryBlocked, blocked.CommandStateName);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
        var incident = Assert.Single(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogService.RecoveryBlockedEvent);
        Assert.Contains("\"reason_code\":\"" + reason + "\"", incident.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Contains(command.OrganizationCatalogCommandId.ToString("D"), incident.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.DoesNotContain(previous, incident.JournalEventBodyJson, StringComparison.Ordinal); // identifiers and codes only
        Assert.Contains(alerts.Raised, a => a.AlertKind == "OrganizationCatalogRecoveryBlocked");

        // Idempotent: a repeated report changes nothing and journals no second incident.
        var again = await BlockAsync(command, reason, previous);
        Assert.Equal(OrganizationCatalogCommandStates.RecoveryBlocked, again.CommandStateName);
        Assert.Single(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogService.RecoveryBlockedEvent);
    }

    [Fact]
    public async Task APreviousDigestWithoutThatReasonIsStillABenignRace()
    {
        var command = await CommittedTimeZoneCommandAsync();
        var head = Head(OrganizationCatalogTypeKeys.TimeZone);

        foreach (var reason in new[] { "SWITCHED_ROWS_UNVERIFIED", "SWITCH_UNVERIFIED", "NEITHER_DIGEST" })
        {
            var view = await BlockAsync(command, reason, Hex(head.PreviousPolicyDigest));
            Assert.Equal(OrganizationCatalogCommandStates.Committed, view.CommandStateName);
        }

        Assert.Equal(OrganizationCatalogHeadStates.Committed, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
        Assert.DoesNotContain(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogService.RecoveryBlockedEvent);
        Assert.Empty(alerts.Raised);
    }

    [Theory]
    [InlineData(OrganizationCatalogService.ChangeRecordMissingReason)]
    [InlineData(OrganizationCatalogService.ReconciliationUnverifiedReason)]
    [InlineData(OrganizationCatalogService.SwitchFailedReason)]
    public async Task RowsOnTheCommittedDigestChangeNothingWhateverTheReason(string reason)
    {
        // Rows reproducing the committed digest are no integrity failure, whatever the reason (the business finalizes those instead).
        var command = await CommittedTimeZoneCommandAsync();
        var view = await BlockAsync(command, reason, Hex(Head(OrganizationCatalogTypeKeys.TimeZone).CommittedPolicyDigest));

        Assert.Equal(OrganizationCatalogCommandStates.Committed, view.CommandStateName);
        Assert.Equal(OrganizationCatalogHeadStates.Committed, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
        Assert.DoesNotContain(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogService.RecoveryBlockedEvent);
    }

    [Fact]
    public void TheBlockRouteRefusesAUserAssertionAndAcceptsTheWorkloadAlone()
    {
        var key = new byte[32];
        Random.Shared.NextBytes(key);
        var validator = new DelegatedUserAssertionValidator(Options.Create(new IdentityOptions
        {
            UserAssertion = new UserAssertionOptions { Issuer = "https://assertion.test", Audience = "authority", SharedKeyBase64 = Convert.ToBase64String(key), ProviderKind = "TestIdentityProvider" },
        }));
        var assertion = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "https://assertion.test",
            Audience = "authority",
            Subject = new ClaimsIdentity([new Claim("sub", world.OrganizationOwner.ToString("D"))]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256),
        });
        var workloadOnly = typeof(OrganizationCatalogEndpoints).GetMethod("WorkloadOnly", BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(typeof(Guid));
        var commandId = Guid.CreateVersion7();

        var user = new DefaultHttpContext();
        user.Request.Headers[InternalAuthentication.UserAssertionHeader] = assertion;
        Assert.NotNull(InternalAuthentication.TryActor(user, validator)); // a valid user assertion: the refusal below is not an invalid token
        var refused = Assert.IsType<AuthorityException>(Assert.Throws<TargetInvocationException>(() => workloadOnly.Invoke(null, [commandId, user, validator])).InnerException);
        Assert.Equal((AuthorityErrorCodes.Forbidden, 403), (refused.ErrorCode, refused.HttpStatusCode));

        Assert.Equal(commandId, workloadOnly.Invoke(null, [commandId, new DefaultHttpContext(), validator]));

        var endpoints = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "authority", "AuthorizationAuthority.Api", "Features", "OrganizationCatalogs", "OrganizationCatalogEndpoints.cs"));
        Assert.Contains("service.BlockAsync(WorkloadOnly(", endpoints, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "EnterpriseForms.All.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
