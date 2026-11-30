using BankingAI.Application.Analytics;
using BankingAI.Application.Cqrs;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BankingAI.McpServer.Tests;

// ARCH-01 (CQRS). The model drives this server, so it must not be able to change anything: not one command handler is
// registered here, whatever a tool asks for. The API's twin test keeps the list of handlers; this one only needs to find
// them, and fails if it finds none (an empty list would make the check pass without checking anything).
public sealed class CommandBoundaryTests
{
    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task The_mcp_server_registers_no_command_handler()
    {
        var contracts = typeof(ICommandHandler<,>).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .SelectMany(type => type.GetInterfaces())
            .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(ICommandHandler<,>))
            .ToList();
        await using var server = McpTestServer.Create();
        var registered = server.Services.GetRequiredService<IServiceProviderIsService>();

        Assert.NotEmpty(contracts);
        // The check itself works on this container: a read the tools use is there.
        Assert.True(registered.IsService(typeof(SpendingSummaryService)));
        Assert.All(contracts, contract => Assert.False(registered.IsService(contract), $"{contract} is registered in the MCP server."));
    }
}
