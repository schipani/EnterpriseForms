using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EnterpriseForms.Infrastructure.Persistence.Conventions;

/// <summary>Walks a compiled EF model and reports every naming violation. Run by the architecture tests; CI fails on any violation.</summary>
public static class ModelNamingValidator
{
    public static IReadOnlyList<NamingViolation> Validate(IModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var violations = new List<NamingViolation>();

        foreach (var entity in model.GetEntityTypes())
        {
            var tableName = entity.GetTableName();
            if (tableName is null)
            {
                continue; // owned/queryless types map elsewhere
            }

            if (!DatabaseColumnNamingRules.IsSnakeCase(tableName))
            {
                violations.Add(new NamingViolation(tableName, "TABLE-SNAKE", "table must be lowercase snake_case"));
            }

            var storeObject = StoreObjectIdentifier.Table(tableName, entity.GetSchema());
            var primaryKey = entity.FindPrimaryKey();
            foreach (var property in entity.GetProperties())
            {
                var columnName = property.GetColumnName(storeObject) ?? property.Name;
                var foreignKeys = property.GetContainingForeignKeys().ToList();

                // Phase C14b (WP-0 §3.1): a column that only references natural (alternate) keys - for example
                // organization_settings.default_country_code -> countries.country_code - keeps its descriptive natural-key name; it must end
                // with the referenced natural-key column name and follow the ordinary multiword rule. Surrogate references stay <entity>_id.
                var naturalKeyReference = !property.IsPrimaryKey() && foreignKeys.Count > 0 && foreignKeys.All(f => !f.PrincipalKey.IsPrimaryKey());
                var isKey = !naturalKeyReference && (property.IsPrimaryKey() || property.IsForeignKey());
                var violation = DatabaseColumnNamingRules.EvaluateColumn(tableName, columnName, isKey);
                if (violation is not null)
                {
                    violations.Add(violation);
                }

                if (naturalKeyReference)
                {
                    foreach (var foreignKey in foreignKeys)
                    {
                        var principal = foreignKey.PrincipalKey.Properties[foreignKey.Properties.ToList().IndexOf(property)];
                        var principalColumn = principal.GetColumnName(StoreObjectIdentifier.Table(foreignKey.PrincipalEntityType.GetTableName()!, foreignKey.PrincipalEntityType.GetSchema())) ?? principal.Name;
                        if (!columnName.EndsWith(principalColumn, StringComparison.Ordinal))
                        {
                            violations.Add(new NamingViolation($"{tableName}.{columnName}", "NATURAL-KEY-NAME", $"a natural-key reference must end with the referenced column {principalColumn}"));
                        }
                    }
                }
            }

            if (primaryKey is { Properties.Count: 1 })
            {
                var pkColumn = primaryKey.Properties[0].GetColumnName(storeObject) ?? primaryKey.Properties[0].Name;
                var pkViolation = DatabaseColumnNamingRules.EvaluatePrimaryKey(tableName, pkColumn);
                if (pkViolation is not null)
                {
                    violations.Add(pkViolation);
                }
            }
        }

        return violations;
    }
}
