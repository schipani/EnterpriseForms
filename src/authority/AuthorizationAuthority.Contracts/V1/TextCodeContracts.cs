namespace AuthorizationAuthority.Contracts.V1;

/// <summary>
/// C14 (design §3.3, R-CONSOLE-2): a statement the Authority returns for display, as a stable <c>Code</c> with its parameters
/// (strings, integers or ISO 8601 instants). The client renders it from its catalogs; the English sentence beside it is a deprecated
/// fallback. Most parameters are codes, counts, identifiers or instants. A few carry display-only text the caller already sees elsewhere —
/// identity and directory values or operator-entered references (<c>organizationDisplayName</c>, <c>subjectIdentifier</c>,
/// <c>issuerUri</c>, <c>incidentReference</c>): such text is user content, never translated, never interpreted as a code and always
/// rendered as plain text (never as markup).
/// </summary>
public sealed record CodedText(string Code, IReadOnlyDictionary<string, object> Parameters)
{
    public static CodedText Of(string code) => new(code, new Dictionary<string, object>(StringComparer.Ordinal));

    public static CodedText Of(string code, params (string Name, object Value)[] parameters) =>
        new(code, parameters.ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal));
}

/// <summary>
/// C14 (design §3.3 invariant 2): the stable assurance mode of an approval or evidence assurance, sent as <c>approvalAssuranceMode</c> /
/// <c>evidenceAssuranceMode</c> beside the deprecated English <c>approvalAssurance</c> / <c>evidenceAssurance</c>. The producer that states
/// the assurance (the operator approval verifier, the platform operator policy, the recovery approval verifier) states its mode explicitly;
/// a mode is never derived from the English explanation.
/// </summary>
public static class AssuranceModes
{
    public const string SyntheticDevelopment = "SyntheticDevelopment";
    public const string None = "None";

    public static IReadOnlyList<string> All { get; } = [SyntheticDevelopment, None];
}

/// <summary>C14: stable codes of the statements, warnings and details the Authority returns for display (R-CONSOLE-2).</summary>
public static class AuthorityTextCodes
{
    // Consequences of a membership or Security Administrator decision.
    public const string MembershipGranted = "MEMBERSHIP_GRANTED";
    public const string MembershipIsNotSignIn = "MEMBERSHIP_IS_NOT_SIGN_IN";
    public const string NoOtherAccessGranted = "NO_OTHER_ACCESS_GRANTED";
    public const string RequestedByOwner = "REQUESTED_BY_OWNER";
    public const string ApprovalsRequiredRegisteredApprovers = "APPROVALS_REQUIRED_REGISTERED_APPROVERS";
    public const string ApprovalsRequiredPlatformOperators = "APPROVALS_REQUIRED_PLATFORM_OPERATORS";
    public const string SecurityAdministratorGranted = "SECURITY_ADMINISTRATOR_GRANTED";
    public const string SecurityAdministratorPowers = "SECURITY_ADMINISTRATOR_POWERS";
    public const string SecurityAdministratorNoOtherAccess = "SECURITY_ADMINISTRATOR_NO_OTHER_ACCESS";
    public const string RecoveryRemovesAdministrators = "RECOVERY_REMOVES_ADMINISTRATORS";
    public const string AllowedOnlyWithoutSecurityAdministrator = "ALLOWED_ONLY_WITHOUT_SECURITY_ADMINISTRATOR";

    // Dry-run warnings.
    public const string FewerThanRecommendedOwners = "FEWER_THAN_RECOMMENDED_OWNERS";
    public const string OwnerMemberElsewhere = "OWNER_MEMBER_ELSEWHERE";
    public const string RecoveryLeavesFewOwners = "RECOVERY_LEAVES_FEW_OWNERS";

    // Key custody details.
    public const string KeyNotFound = "KEY_NOT_FOUND";
    public const string KeyNotHmac = "KEY_NOT_HMAC";
    public const string KeyExportable = "KEY_EXPORTABLE";
    public const string KeyHasNoVersion = "KEY_HAS_NO_VERSION";
    public const string KeyUsable = "KEY_USABLE";
    public const string LocalTestKey = "LOCAL_TEST_KEY";
    public const string SigningProviderUnreachable = "SIGNING_PROVIDER_UNREACHABLE";

    // Protection attestation coverage statement (its counts are the attestation's own fields).
    public const string ProtectionAttestationCoverage = "PROTECTION_ATTESTATION_COVERAGE";

    public static IReadOnlyList<string> All { get; } =
    [
        MembershipGranted, MembershipIsNotSignIn, NoOtherAccessGranted, RequestedByOwner, ApprovalsRequiredRegisteredApprovers, ApprovalsRequiredPlatformOperators,
        SecurityAdministratorGranted, SecurityAdministratorPowers, SecurityAdministratorNoOtherAccess, RecoveryRemovesAdministrators, AllowedOnlyWithoutSecurityAdministrator,
        FewerThanRecommendedOwners, OwnerMemberElsewhere, RecoveryLeavesFewOwners,
        KeyNotFound, KeyNotHmac, KeyExportable, KeyHasNoVersion, KeyUsable, LocalTestKey, SigningProviderUnreachable,
        ProtectionAttestationCoverage,
    ];
}
