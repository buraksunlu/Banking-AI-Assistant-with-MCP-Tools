using BankingAI.Api.Errors;
using FluentValidation;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace BankingAI.Api.Validation;

/// <summary>
/// Runs the FluentValidation validator of every request body once model binding succeeded (API-18, decision K2-A) and answers
/// an invalid one with the API's usual 400 (<see cref="ApiValidation.InvalidModelState"/>: camelCase fields, Turkish messages),
/// so controllers stay free of validation code. JSON and binding errors are answered earlier by ASP.NET's own check.
/// </summary>
public sealed class RequestValidationFilter : IAsyncActionFilter
{
    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        foreach (var parameter in context.ActionDescriptor.Parameters)
        {
            if (parameter.BindingInfo?.BindingSource != BindingSource.Body
                || !context.ActionArguments.TryGetValue(parameter.Name, out var body) || body is null)
                continue;
            // Fail closed: a body without rules never reaches a handler (RequestValidatorSweepTests keeps this from happening).
            var validator = (IValidator?)context.HttpContext.RequestServices.GetService(typeof(IValidator<>).MakeGenericType(parameter.ParameterType))
                ?? throw new InvalidOperationException($"No validator is registered for {parameter.ParameterType.Name}.");
            var result = await validator.ValidateAsync(new ValidationContext<object>(body), context.HttpContext.RequestAborted);
            foreach (var error in result.Errors)
                context.ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
        }

        if (!context.ModelState.IsValid)
        {
            context.Result = ApiValidation.InvalidModelState(context);
            return;
        }
        await next();
    }
}
