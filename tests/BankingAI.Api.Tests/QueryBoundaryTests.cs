using BankingAI.Application.Accounts;
using BankingAI.Application.Cqrs;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BankingAI.Api.Tests;

// ARCH-01 PR2 (CQRS). Every read is a query type with exactly one handler, no class both reads and writes, and the API can
// answer every query. The number of queries is written out: a new query changes it on purpose, a lost one fails here.
public sealed class QueryBoundaryTests
{
    // 14 query records that existed before ARCH-01 plus 10 that gave the shared SpendingQuery and the bare ids a type of their own.
    private const int QueryCount = 26;

    private static readonly Type[] ApplicationTypes = typeof(IQueryHandler<,>).Assembly.GetTypes()
        .Where(type => type is { IsClass: true, IsAbstract: false })
        .ToArray();

    private static IEnumerable<Type> Closed(Type type, Type definition) =>
        type.GetInterfaces().Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == definition);

    /// <summary>Every closed <c>IQueryHandler&lt;,&gt;</c> a class in the Application assembly implements.</summary>
    internal static IReadOnlyList<(Type Handler, Type Contract)> QueryHandlers() =>
        ApplicationTypes.SelectMany(type => Closed(type, typeof(IQueryHandler<,>)).Select(contract => (type, contract))).ToList();

    [Fact]
    public void Every_query_has_exactly_one_handler()
    {
        var queries = ApplicationTypes.Where(type => Closed(type, typeof(IQuery<>)).Any()).ToList();
        var handled = QueryHandlers().Select(pair => pair.Contract.GetGenericArguments()[0]).ToList();

        Assert.Equal(QueryCount, queries.Count);
        Assert.All(queries, query => Assert.True(handled.Count(type => type == query) == 1,
            $"{query.Name} has {handled.Count(type => type == query)} handlers."));
        Assert.Equal(QueryCount, handled.Count);
    }

    [Fact]
    public void No_class_handles_both_commands_and_queries()
    {
        var both = ApplicationTypes
            .Where(type => Closed(type, typeof(ICommandHandler<,>)).Any() && Closed(type, typeof(IQueryHandler<,>)).Any())
            .Select(type => type.Name);

        Assert.Empty(both);
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task The_api_registers_every_query_handler()
    {
        await using var api = TestApi.Create();
        var registered = api.Services.GetRequiredService<IServiceProviderIsService>();

        Assert.Equal(QueryCount, QueryHandlers().Count);
        foreach (var (handler, contract) in QueryHandlers())
            Assert.True(registered.IsService(contract), $"{contract} ({handler.Name}) is not registered in the API.");
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task A_class_with_several_queries_is_one_instance_per_request()
    {
        await using var api = TestApi.Create();
        using var scope = api.Services.CreateScope();

        var list = scope.ServiceProvider.GetRequiredService<IQueryHandler<ListAccountsQuery, IReadOnlyList<AccountDto>>>();
        var single = scope.ServiceProvider.GetRequiredService<IQueryHandler<GetAccountQuery, AccountDto>>();

        Assert.Same(list, single);
        Assert.Same(list, scope.ServiceProvider.GetRequiredService<IAccountReadService>());
    }
}
