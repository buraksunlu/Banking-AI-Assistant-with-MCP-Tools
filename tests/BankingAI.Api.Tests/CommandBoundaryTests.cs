using BankingAI.Application.Cqrs;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BankingAI.Api.Tests;

// ARCH-01 (CQRS). Every change of state is a command with exactly one handler, and the API is the only program that
// registers handlers. The list of handlers is written out on purpose: a new command fails this test until it is added
// here, so it cannot appear without someone deciding where it may run (the MCP server's twin test says "not there").
public sealed class CommandBoundaryTests
{
    private static readonly string[] KnownHandlers = ["AddTransactionHandler", "OpenAccountHandler"];

    /// <summary>Every closed <c>ICommandHandler&lt;,&gt;</c> a class in the Application assembly implements.</summary>
    internal static IReadOnlyList<(Type Handler, Type Contract)> CommandHandlers() =>
        typeof(ICommandHandler<,>).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .SelectMany(type => type.GetInterfaces()
                .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(ICommandHandler<,>))
                .Select(contract => (type, contract)))
            .OrderBy(pair => pair.type.Name, StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void The_application_has_exactly_the_known_command_handlers()
    {
        Assert.Equal(KnownHandlers, CommandHandlers().Select(pair => pair.Handler.Name));
    }

    [Fact]
    public void Each_command_has_one_handler()
    {
        var commands = CommandHandlers().Select(pair => pair.Contract.GetGenericArguments()[0]).ToList();
        Assert.Equal(commands.Count, commands.Distinct().Count());
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task The_api_registers_every_command_handler()
    {
        await using var api = TestApi.Create();
        var registered = api.Services.GetRequiredService<IServiceProviderIsService>();

        Assert.NotEmpty(CommandHandlers());
        foreach (var (handler, contract) in CommandHandlers())
            Assert.True(registered.IsService(contract), $"{handler.Name} is not registered in the API.");
    }
}
