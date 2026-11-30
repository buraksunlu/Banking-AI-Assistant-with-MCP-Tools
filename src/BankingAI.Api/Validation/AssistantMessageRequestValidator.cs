using BankingAI.Api.Controllers;
using BankingAI.Data.Validation;
using FluentValidation;

namespace BankingAI.Api.Validation;

/// <summary>
/// The rules of <see cref="AssistantMessageRequest"/> (AI-14b, API-18): 1–500 characters, not only whitespace, no NUL; the same
/// limit as the AI service.
/// </summary>
public sealed class AssistantMessageRequestValidator : AbstractValidator<AssistantMessageRequest>
{
    /// <summary>Declares the rules; the first failing rule stops the rest.</summary>
    public AssistantMessageRequestValidator()
    {
        RuleFor(request => request.Message).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage(RequestRules.Required)
            .Satisfies(message => InputRules.Text(message, 500, nameof(AssistantMessageRequest.Message)));
    }
}
