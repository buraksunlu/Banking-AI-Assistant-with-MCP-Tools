using BankingAI.Api.Controllers;
using BankingAI.Data.Enums;
using BankingAI.Data.Validation;
using FluentValidation;

namespace BankingAI.Api.Validation;

/// <summary>
/// The rules of <see cref="CreateTransactionRequest"/> (API-11, API-18): only Purchase or Salary, a positive amount with at most
/// two decimals within the money ceiling, a statement text of 1–500 characters, an optional shop name of 1–150, and no shop on
/// a salary. Money and text rules are the database layer's own.
/// </summary>
public sealed class CreateTransactionRequestValidator : AbstractValidator<CreateTransactionRequest>
{
    /// <summary>Declares the rules; within a field the first failing rule stops the rest.</summary>
    public CreateTransactionRequestValidator()
    {
        // Two-legged kinds (Transfer, Sale) need both legs and OpeningFunding is seed-only.
        RuleFor(request => request.Kind).Cascade(CascadeMode.Stop)
            .NotNull().WithMessage(RequestRules.Required)
            .Must(kind => kind is TransactionKind.Purchase or TransactionKind.Salary).WithMessage("Purchase veya Salary olmalı.");

        RuleFor(request => request.Amount).Cascade(CascadeMode.Stop)
            .NotNull().WithMessage(RequestRules.Required)
            .Satisfies(amount => InputRules.Money(amount!.Value, nameof(CreateTransactionRequest.Amount), positive: true));

        RuleFor(request => request.Description).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage(RequestRules.Required)
            .Satisfies(description => InputRules.Text(description, 500, nameof(CreateTransactionRequest.Description)));

        RuleFor(request => request.Merchant)
            .Satisfies(merchant => InputRules.Text(merchant, 150, nameof(CreateTransactionRequest.Merchant), optional: true));

        RuleFor(request => request.Merchant)
            .Null().When(request => request.Kind == TransactionKind.Salary).WithMessage("Maaş işleminde mağaza adı olmaz.");
    }
}
