using System.Reflection;
using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C13 WP1 (WP-0 §5): the import tables' write-once guards cover every column (each one is immutable, or explicitly one of the
/// once-only or bounded columns), the runtime grants and names follow the conventions, and the PostgreSQL scope really serves the import
/// store (the interface default would fail closed, but silently skip nothing).
/// </summary>
public sealed partial class ImportSchemaTests
{
    [GeneratedRegex(@"NEW\.([a-z0-9_]+) IS DISTINCT FROM OLD\.\1")]
    private static partial Regex DistinctColumn();

    private static Microsoft.EntityFrameworkCore.Metadata.IModel Model()
    {
        var options = new DbContextOptionsBuilder<AuthorityDbContext>()
            .UseNpgsql("Host=unit-test.invalid;Database=unused;Username=unused;Password=unused", n => n.MigrationsHistoryTable("ef_migrations_history", AuthorityDbContext.SchemaName))
            .Options;
        using var context = new AuthorityDbContext(options);
        return Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>(context).Model;
    }

    private static string Migration() => MigrationFile("*_AuthorityC13ImportAuthorizations.cs");

    private static string MigrationFile(string pattern)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "EnterpriseForms.All.slnx")))
        {
            directory = directory.Parent;
        }

        var folder = Path.Combine(directory!.FullName, "src", "authority", "AuthorizationAuthority.Infrastructure", "Persistence", "Migrations");
        return File.ReadAllText(Directory.EnumerateFiles(folder, pattern).Single()).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string Guard(string text, string function) => Regex.Match(text, $@"CREATE (?:OR REPLACE )?FUNCTION authority\.{function}\(\).*?\$\$;", RegexOptions.Singleline).Value;

    private static string[] Columns(Type entity) => Model().FindEntityType(entity)!.GetProperties().Select(p => p.GetColumnName()).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void TheAuthorizationGuardCoversEveryColumn()
    {
        var guard = Guard(Migration(), "guard_import_authorization_update");
        Assert.NotEmpty(guard);
        var immutable = guard[..guard.IndexOf("RAISE EXCEPTION 'C13: the import authorization binding is immutable'", StringComparison.Ordinal)];
        var immutableColumns = DistinctColumn().Matches(immutable).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

        // BL-DOCSEC-01 DS-2a review M1: the archive source and the partial-package acknowledgement are frozen by their own guard
        // (owner decision C-255 replaced the guard function to add the excluded challenged record count; the latest definition applies).
        var source = Guard(MigrationFile("*_AuthorityBlDocSec01PartialImportExcludedChallenged.cs"), "guard_import_authorization_source_update");
        var sourceColumns = DistinctColumn().Matches(source).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(["acknowledged_partial_source_manifest_sha256", "source_excluded_challenged_record_count", "source_export_authorization_id", "source_manifest_sha256", "source_withheld_document_count"], sourceColumns.Order(StringComparer.Ordinal).ToArray());
        immutableColumns.UnionWith(sourceColumns);

        // The only columns a runtime update may change: the session binding (Rebind), the single expiry extension, and the final revocation.
        string[] changeable = ["bound_authenticated_session_id", "bound_session_digest", "session_bound_on", "session_rebind_count", "authorization_expires_on", "expiry_extended_on",
            "authorization_revoked_on", "authorization_revocation_reason_code", "authorization_revoked_by_name"];
        Assert.Equal(Columns(typeof(ImportAuthorization)), immutableColumns.Concat(changeable).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(immutableColumns.Intersect(changeable));
        foreach (var final in new[] { "authorization_revoked_on", "authorization_revocation_reason_code", "authorization_revoked_by_name", "bound_authenticated_session_id", "authorization_expires_on", "expiry_extended_on" })
        {
            Assert.Contains($"NEW.{final} IS DISTINCT FROM OLD.{final}", guard[guard.IndexOf("IF OLD.authorization_revoked_on IS NOT NULL", StringComparison.Ordinal)..], StringComparison.Ordinal);
        }

        Assert.Contains("NEW.session_rebind_count < OLD.session_rebind_count", guard, StringComparison.Ordinal);
    }

    [Fact]
    public void TheItemGuardCoversEveryColumnAndStampsAreWriteOnce()
    {
        var guard = Guard(Migration(), "guard_import_authorization_item_update");
        Assert.NotEmpty(guard);
        var immutable = guard[..guard.IndexOf("RAISE EXCEPTION 'C13: an approved import item is immutable'", StringComparison.Ordinal)];
        var immutableColumns = DistinctColumn().Matches(immutable).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        string[] stamps = ["registered_by_security_command_id", "record_registered_on", "first_content_operation_id", "first_content_committed_on"];
        Assert.Equal(Columns(typeof(ImportAuthorizationItem)), immutableColumns.Concat(stamps).Order(StringComparer.Ordinal).ToArray());
        var once = guard[guard.IndexOf("RAISE EXCEPTION 'C13: an approved import item is immutable'", StringComparison.Ordinal)..];
        Assert.Contains("OLD.registered_by_security_command_id IS NOT NULL AND (NEW.registered_by_security_command_id IS DISTINCT FROM OLD.registered_by_security_command_id", once, StringComparison.Ordinal);
        Assert.Contains("OLD.first_content_operation_id IS NOT NULL AND (NEW.first_content_operation_id IS DISTINCT FROM OLD.first_content_operation_id", once, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTablesAreGrantedNamedAndBounded()
    {
        Assert.Contains("import_authorizations", AuthorityRuntimeGrants.GrantedTables);
        Assert.Contains("import_authorization_items", AuthorityRuntimeGrants.GrantedTables);
        var model = Model();
        var authorization = model.FindEntityType(typeof(ImportAuthorization))!;
        var item = model.FindEntityType(typeof(ImportAuthorizationItem))!;
        Assert.Equal(("import_authorizations", "import_authorization_id"), (authorization.GetTableName(), authorization.FindPrimaryKey()!.Properties.Single().GetColumnName()));
        Assert.Equal(("import_authorization_items", "import_authorization_item_id"), (item.GetTableName(), item.FindPrimaryKey()!.Properties.Single().GetColumnName()));
        foreach (var column in Columns(typeof(ImportAuthorization)).Concat(Columns(typeof(ImportAuthorizationItem))))
        {
            Assert.Contains('_', column); // descriptive multiword snake_case, never a single word
            Assert.Matches("^[a-z0-9_]+$", column);
        }

        Assert.Contains(item.GetIndexes(), i => i.GetDatabaseName() == "uq_import_authorization_item_record" && i.IsUnique);
        Assert.Contains(authorization.GetIndexes(), i => i.GetDatabaseName() == "uq_import_authorization_job" && i.IsUnique);
        Assert.Contains("approved_item_count BETWEEN 1 AND 2000", authorization.GetCheckConstraints().Single(c => c.Name == "ck_import_authorization_counts").Sql, StringComparison.Ordinal);
        Assert.Contains("interval '24 hours'", authorization.GetCheckConstraints().Single(c => c.Name == "ck_import_authorization_expiry").Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePostgreSqlScopeServesTheImportStore()
    {
        var scopeType = typeof(AuthorityStore).GetNestedType("AuthorityScope", BindingFlags.NonPublic)!;
        var property = scopeType.GetProperty(nameof(IAuthorityScope.ImportAuthorizations), BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(property);
        Assert.Equal(typeof(IImportAuthorizationStore), property!.PropertyType);
        Assert.Contains(scopeType.GetInterfaceMap(typeof(IAuthorityScope)).TargetMethods, m => m == property.GetMethod);
    }
}
