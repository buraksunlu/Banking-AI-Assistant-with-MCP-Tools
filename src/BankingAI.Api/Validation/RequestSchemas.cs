using System.Reflection;
using System.Text.Json.Nodes;
using FluentValidation;
using FluentValidation.Validators;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace BankingAI.Api.Validation;

/// <summary>
/// Writes what the request validators say into the OpenAPI document (API-18, decision K4-A): a field with an unconditional
/// not-null or not-empty rule is <c>required</c>, and a field with a <see cref="IOneOfValidator"/> lists its allowed values as
/// an <c>enum</c>. The document then follows the rules the API really runs, without validation attributes on the requests.
/// </summary>
public static class RequestSchemas
{
    /// <summary>A schema transformer for <c>OpenApiOptions.AddSchemaTransformer</c>.</summary>
    public static Task ApplyAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        var validatorType = typeof(IValidator<>).MakeGenericType(context.JsonTypeInfo.Type);
        if (context.ApplicationServices.GetService(validatorType) is not IValidator validator)
            return Task.CompletedTask;

        var descriptor = validator.CreateDescriptor();
        foreach (var property in context.JsonTypeInfo.Properties)
        {
            if (property.AttributeProvider is not PropertyInfo member)
                continue;
            var components = descriptor.GetRulesForMember(member.Name).SelectMany(rule => rule.Components).ToList();

            // A rule with a condition (a shop name only on a purchase) does not make the field required.
            if (components.Any(component => component is { HasCondition: false, HasAsyncCondition: false }
                                            && component.Validator is INotNullValidator or INotEmptyValidator))
                (schema.Required ??= new HashSet<string>()).Add(property.Name);

            if (components.Select(component => component.Validator).OfType<IOneOfValidator>().FirstOrDefault() is { } oneOf
                && schema.Properties is not null && schema.Properties.TryGetValue(property.Name, out var field) && field is OpenApiSchema text)
                text.Enum = oneOf.Values.Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
        }
        return Task.CompletedTask;
    }
}
