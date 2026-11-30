using BankingAI.Api.Controllers;
using FluentValidation;

namespace BankingAI.Api.Validation;

/// <summary>
/// The rules of <see cref="LoginRequest"/> (SEC-01b, API-18): both fields are required. Nothing more is said about them, so a
/// 400 never hints at what a valid user name or password looks like.
/// </summary>
public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    /// <summary>Declares the rules.</summary>
    public LoginRequestValidator()
    {
        RuleFor(request => request.Username).NotEmpty().WithMessage(RequestRules.Required);
        RuleFor(request => request.Password).NotEmpty().WithMessage(RequestRules.Required);
    }
}
