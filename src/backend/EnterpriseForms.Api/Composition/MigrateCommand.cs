using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EnterpriseForms.Api.Composition;

/// <summary><c>dotnet EnterpriseForms.Api.dll --migrate</c>: applies business migrations with the migration credential and grants the runtime role, then exits.</summary>
public static class MigrateCommand
{
    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (Array.IndexOf(args, "--migrate") < 0)
        {
            return false;
        }

        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args).Build();
        var connectionString = configuration.GetConnectionString("BusinessDbMigration") ?? configuration.GetConnectionString("BusinessDb");
        var runtimeRole = configuration["Database:RuntimeRoleName"] ?? "business_api_runtime";
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("ConnectionStrings__BusinessDbMigration is required for --migrate");
            exitCode = 2;
            return true;
        }

        using var context = new BusinessDbContext(new DbContextOptionsBuilder<BusinessDbContext>().UseNpgsql(connectionString).Options);
        context.Database.Migrate();
        BusinessRuntimeGrants.Apply(context, runtimeRole);
        // Phase C16: the retention purge role exists only where the bootstrap created it (its own credential); without it purges fail closed.
        if (configuration["Database:RetentionPurgeRoleName"] is { Length: > 0 } purgeRole)
        {
            Console.WriteLine(EnterpriseForms.Infrastructure.Features.Organizations.Retention.RetentionPurgeGrants.Apply(context, purgeRole)
                ? $"Retention purge grants applied to role '{purgeRole}'."
                : $"Retention purge role '{purgeRole}' does not exist; retention purges fail closed until it is created.");
        }
        Console.WriteLine($"Business migrations applied; runtime grants applied to role '{runtimeRole}'.");
        return true;
    }
}
