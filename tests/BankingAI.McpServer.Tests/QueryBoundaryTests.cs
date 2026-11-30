using BankingAI.Application.Cqrs;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BankingAI.McpServer.Tests;

// ARCH-01 PR2 (CQRS). The MCP server shares the API's read setup, so every query the API answers can be answered here too;
// what it lacks are the command handlers (CommandBoundaryTests).
public sealed class QueryBoundaryTests
{
    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task The_mcp_server_registers_every_query_handler()
    {
        var contracts = typeof(IQueryHandler<,>).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .SelectMany(type => type.GetInterfaces())
            .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IQueryHandler<,>))
            .ToList();
        await using var server = McpTestServer.Create();
        var registered = server.Services.GetRequiredService<IServiceProviderIsService>();

        Assert.NotEmpty(contracts);
        Assert.All(contracts, contract => Assert.True(registered.IsService(contract), $"{contract} is not registered in the MCP server."));
    }
}
