using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;

namespace AuthorizationAuthority.Application.Features.OrganizationOffboarding;

/// <summary>
/// C17 offboarding (PB13-20): the Authority organization write fence. Called on the locked organization row at the entry of every
/// content Prepare and Commit and every security command, so a write that races the freeze either commits before the fence (it held
/// the organization lock first) or is refused after it. The fence lives only in AuthorityDb; no business state can open it.
/// </summary>
public static class OrganizationWriteFence
{
    public static void Require(OrganizationAuthorizationState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.OrganizationWriteFenceEnabled)
        {
            throw new AuthorityException(AuthorityErrorCodes.OrganizationWriteFrozen, 423, false, "the organization is being offboarded; no changes are accepted");
        }
    }

    /// <summary>Whether the case holds the fence: frozen and not cancelled (a Withdrawn case was never frozen).</summary>
    public static bool Holds(OrganizationOffboardingCase offboardingCase)
    {
        ArgumentNullException.ThrowIfNull(offboardingCase);
        return offboardingCase.OffboardingFrozenOn is not null && offboardingCase.OffboardingStateName is not (OffboardingStates.Cancelled or OffboardingStates.Withdrawn);
    }

    /// <summary>Sets or releases the fence of <paramref name="state"/> as the case dictates (the replay path and the case transitions).</summary>
    public static void Apply(OrganizationAuthorizationState state, OrganizationOffboardingCase offboardingCase)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(offboardingCase);
        if (Holds(offboardingCase))
        {
            state.OrganizationWriteFenceEnabled = true;
            state.OrganizationWriteFencedOn ??= offboardingCase.OffboardingFrozenOn;
            state.OrganizationOffboardingCaseId = offboardingCase.OrganizationOffboardingCaseId;
        }
        else if (state.OrganizationOffboardingCaseId == offboardingCase.OrganizationOffboardingCaseId)
        {
            state.OrganizationWriteFenceEnabled = false;
            state.OrganizationWriteFencedOn = null;
            state.OrganizationOffboardingCaseId = null;
        }
    }
}
