using FluentValidation;
using FluentValidation.Validators;

namespace BankingAI.Api.Validation;

/// <summary>A rule whose allowed values are a fixed list, so the OpenAPI document can show them (API-18).</summary>
public interface IOneOfValidator
{
    /// <summary>The allowed values, compared exactly (no trimming, no case folding).</summary>
    IReadOnlyList<string> Values { get; }
}

/// <summary>
/// A text that must be exactly one of <see cref="Values"/>, such as a currency code: "try" is not "TRY". The list is published
/// in the OpenAPI document as the field's <c>enum</c> by <see cref="RequestSchemas"/>.
/// </summary>
public sealed class OneOfValidator<T>(IReadOnlyList<string> values) : PropertyValidator<T, string>, IOneOfValidator
{
    /// <inheritdoc />
    public IReadOnlyList<string> Values { get; } = values;

    /// <inheritdoc />
    public override string Name => "OneOfValidator";

    /// <inheritdoc />
    public override bool IsValid(ValidationContext<T> context, string value) => value is not null && Values.Contains(value);

    /// <inheritdoc />
    protected override string GetDefaultMessageTemplate(string errorCode) => "Geçerli bir değer değil.";
}
