using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.RecordChallenges;
using AuthorizationAuthority.Domain.Features.Sessions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthorizationAuthority.Infrastructure.Persistence.Configurations;

/// <summary>Phase C15: one passphrase challenge per record (Authority-held; never a security command).</summary>
public sealed class RecordAccessChallengeConfiguration : IEntityTypeConfiguration<RecordAccessChallenge>
{
    public void Configure(EntityTypeBuilder<RecordAccessChallenge> builder)
    {
        builder.MapSnakeCase("record_access_challenges");
        builder.HasKey(e => e.RecordAccessChallengeId);
        builder.Property(e => e.ChallengeTypeName).HasMaxLength(20);
        builder.Property(e => e.LastConfigureIdempotencyKey).HasMaxLength(200);
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId }).IsUnique().HasDatabaseName("uq_record_access_challenge_record");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_record_access_challenge_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_record_access_challenge_type", "challenge_type_name = 'Passphrase'");
            t.HasCheckConstraint("ck_record_access_challenge_secret",
                "(is_challenge_enabled AND octet_length(challenge_secret_hash) = 32 AND octet_length(challenge_hash_salt) = 16 AND challenge_hash_parameters_version >= 1 AND challenge_revoked_on IS NULL)"
                + " OR (NOT is_challenge_enabled AND octet_length(challenge_secret_hash) = 0 AND octet_length(challenge_hash_salt) = 0 AND challenge_revoked_on IS NOT NULL)");
            t.HasCheckConstraint("ck_record_access_challenge_policy", "challenge_policy_version >= 1 AND unlock_lifetime_minutes BETWEEN 1 AND 60");
            t.HasCheckConstraint("ck_record_access_challenge_idempotency",
                "(last_configure_idempotency_key IS NULL) = (last_configure_request_digest IS NULL) AND (last_configure_request_digest IS NULL OR octet_length(last_configure_request_digest) = 32)");
        });
    }
}

/// <summary>Phase C15: short-lived, session-bound unlocks of a record challenge.</summary>
public sealed class RecordAccessUnlockConfiguration : IEntityTypeConfiguration<RecordAccessUnlock>
{
    public void Configure(EntityTypeBuilder<RecordAccessUnlock> builder)
    {
        builder.MapSnakeCase("record_access_unlocks");
        builder.HasKey(e => e.RecordAccessUnlockId);
        builder.Property(e => e.UnlockRevocationReason).HasMaxLength(40);
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId, e.AuthorityUserId, e.AuthenticatedSessionId }).HasDatabaseName("ix_record_access_unlock_holder");
        builder.HasIndex(e => e.AuthenticatedSessionId).HasDatabaseName("ix_record_access_unlock_session");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_record_access_unlock_org");
        builder.HasOne<AuthenticatedSession>().WithMany().HasForeignKey(e => e.AuthenticatedSessionId).HasConstraintName("fk_record_access_unlock_session").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_record_access_unlock_lifetime", "unlock_expires_on > unlock_issued_on AND unlock_expires_on <= unlock_issued_on + interval '60 minutes'");
            t.HasCheckConstraint("ck_record_access_unlock_revocation", "(unlock_revoked_on IS NULL) = (unlock_revocation_reason IS NULL)");
            t.HasCheckConstraint("ck_record_access_unlock_versions", "challenge_policy_version >= 1 AND unlock_authorization_revision >= 0");
        });
    }
}

/// <summary>Phase C15: durable throttling counters of record challenges (one row per user and record, one per record).</summary>
public sealed class RecordChallengeAttemptConfiguration : IEntityTypeConfiguration<RecordChallengeAttempt>
{
    public void Configure(EntityTypeBuilder<RecordChallengeAttempt> builder)
    {
        builder.MapSnakeCase("record_challenge_attempts");
        builder.HasKey(e => e.RecordChallengeAttemptId);
        builder.Property(e => e.AttemptScopeName).HasMaxLength(20);
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId, e.AttemptScopeName, e.AuthorityUserId }).IsUnique().AreNullsDistinct(false).HasDatabaseName("uq_record_challenge_attempt_scope");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_record_challenge_attempt_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_record_challenge_attempt_scope",
                "(attempt_scope_name = 'UserRecord' AND authority_user_id IS NOT NULL) OR (attempt_scope_name = 'Record' AND authority_user_id IS NULL)");
            t.HasCheckConstraint("ck_record_challenge_attempt_count", "failed_attempt_count >= 0");
        });
    }
}
