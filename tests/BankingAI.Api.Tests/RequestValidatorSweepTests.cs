using FluentValidation;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BankingAI.Api.Tests;

// API-18. Every request body the API binds has a FluentValidation validator registered, found from the API's own actions,
// so a new body without rules fails here instead of reaching a handler unchecked.
public sealed class RequestValidatorSweepTests
{
    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task Every_request_body_has_a_validator()
    {
        await using var api = TestApi.Create();
        var bodies = api.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .SelectMany(action => action.Parameters)
            .Where(parameter => parameter.BindingInfo?.BindingSource == BindingSource.Body)
            .Select(parameter => parameter.ParameterType)
            .Distinct()
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToList();
        var registered = api.Services.GetRequiredService<IServiceProviderIsService>();

        Assert.Equal(["AssistantMessageRequest", "CreateAccountRequest", "CreateTransactionRequest", "LoginRequest"],
            bodies.Select(type => type.Name));
        Assert.All(bodies, body => Assert.True(registered.IsService(typeof(IValidator<>).MakeGenericType(body)),
            $"{body.Name} has no validator."));
    }
}
