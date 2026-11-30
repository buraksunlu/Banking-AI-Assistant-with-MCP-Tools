using BankingAI.Api.Errors;
using FluentValidation;

namespace BankingAI.Api.Validation;

/// <summary>
/// What every request validator shares (API-18): the Turkish "required" text and a way to run the database layer's input
/// rules (<c>InputRules</c>) inside FluentValidation, so a request reuses the rule the database enforces instead of copying it.
/// </summary>
public static class RequestRules
{
    /// <summary>The message of a missing, empty or whitespace-only field, the same on every body.</summary>
    public const string Required = "Zorunlu alan.";

    /// <summary>The value must be exactly one of <paramref name="values"/>; the document lists them as the field's enum.</summary>
    public static IRuleBuilderOptions<T, string> OneOf<T>(this IRuleBuilder<T, string> rule, IReadOnlyList<string> values) =>
        rule.SetValidator(new OneOfValidator<T>(values));

    /// <summary>
    /// Runs <paramref name="check"/> (an <c>InputRules</c> call) and reports its <see cref="ArgumentException"/> message as this
    /// field's error; the rule's own field name is ignored, FluentValidation's property name is used.
    /// </summary>
    public static IRuleBuilderOptionsConditions<T, TProperty> Satisfies<T, TProperty>(
        this IRuleBuilder<T, TProperty> rule, Action<TProperty> check) =>
        rule.Custom((value, context) =>
        {
            try
            {
                check(value);
            }
            catch (ArgumentException error)
            {
                context.AddFailure(ApiValidation.Message(error));
            }
        });
}
