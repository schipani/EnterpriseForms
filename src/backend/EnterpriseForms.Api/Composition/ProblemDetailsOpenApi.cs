using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace EnterpriseForms.Api.Composition;

/// <summary>
/// C14 (OD-C14-12 B): publishes the additive Problem Details extensions the client renders from its catalogs — <c>reason</c>
/// (the stable sub-code) and <c>reason_parameters</c> (typed safe parameters: string, integer or boolean values) — in the
/// generated <c>ProblemDetails</c> schema, so the generated client carries them.
/// </summary>
public static class ProblemDetailsOpenApi
{
    public static OpenApiOptions AddReasonExtensions(this OpenApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.AddSchemaTransformer((schema, context, _) =>
        {
            if (context.JsonTypeInfo.Type == typeof(ProblemDetails))
            {
                schema.Properties ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
                schema.Properties[BusinessProblemHandler.ReasonExtension] = new OpenApiSchema
                {
                    Type = JsonSchemaType.String | JsonSchemaType.Null,
                    Description = "Stable reason sub-code (upper snake case) of the error code in title; rendered by the client catalogs.",
                };
                schema.Properties[BusinessProblemHandler.ReasonParametersExtension] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object | JsonSchemaType.Null,
                    Description = "Typed safe parameters of the reason, by camelCase name (decimal numbers are invariant-culture strings); never free text or protected values.",
                    AdditionalProperties = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Integer | JsonSchemaType.Boolean },
                };
            }

            return Task.CompletedTask;
        });
        return options;
    }
}
