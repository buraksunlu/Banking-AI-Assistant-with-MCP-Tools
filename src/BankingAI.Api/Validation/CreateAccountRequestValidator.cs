using BankingAI.Api.Controllers;
using BankingAI.Data.Validation;
using FluentValidation;

namespace BankingAI.Api.Validation;

/// <summary>
/// The rules of <see cref="CreateAccountRequest"/> (API-07, API-18): a name of 1–100 characters and one of the account
/// currencies the database accepts, by exact code ("try" is not corrected).
/// </summary>
public sealed class CreateAccountRequestValidator : AbstractValidator<CreateAccountRequest>
{
    /// <summary>The message of a currency outside <see cref="InputRules.Currencies"/>.</summary>
    public const string CurrencyMessage = "TRY, USD, EUR veya GBP olmalı.";

    /// <summary>Declares the rules; within a field the first failing rule stops the rest.</summary>
    public CreateAccountRequestValidator()
    {
        RuleFor(request => request.AccountName).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage(RequestRules.Required)
            .Satisfies(name => InputRules.Text(name, 100, nameof(CreateAccountRequest.AccountName)));

        RuleFor(request => request.CurrencyCode).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage(RequestRules.Required)
            .OneOf(InputRules.Currencies).WithMessage(CurrencyMessage);
    }
}
