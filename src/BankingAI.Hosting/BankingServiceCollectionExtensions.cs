using BankingAI.Application.Accounts;
using BankingAI.Application.Analytics;
using BankingAI.Application.Cqrs;
using BankingAI.Application.Customers;
using BankingAI.Application.Investment;
using BankingAI.Data;
using BankingAI.Hosting.Security;
using BankingAI.Hosting.Time;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BankingAI.Hosting;

/// <summary>
/// The setup the API and the MCP server share (MCP-a, decision K8-A): the database, business time, token validation and
/// the read-only analytics services. Write services are deliberately not here; each program adds only what it exposes,
/// so the MCP server cannot even resolve a service that writes.
/// </summary>
public static class BankingServiceCollectionExtensions
{
    /// <summary>Configuration key of the PostgreSQL connection string.</summary>
    public const string ConnectionStringKey = "BANKINGAI_CONNECTION_STRING";

    /// <summary>
    /// Registers the shared services. Settings are read lazily from configuration, so test hosts can override them;
    /// <see cref="EnsureBankingCoreSettings"/> checks them at startup. <paramref name="connectionStringKey"/> names the
    /// setting the database connection is read from: the API's own, or the MCP server's read-only one (ARCH-01 PR3).
    /// </summary>
    public static IServiceCollection AddBankingCore(this IServiceCollection services, string connectionStringKey = ConnectionStringKey)
    {
        // One DbContext per request (scoped); never shared between requests. Migrations are never applied here:
        // schema changes only run through the CLI.
        services.AddDbContext<BankingDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<IConfiguration>()[connectionStringKey]));

        // Security keeps the real clock, so tokens never look expired; business time (analytics periods, new
        // transactions) may be fixed to the demo moment with BANKINGAI_DEMO_NOW (decision ANA-09 2-A).
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(provider => JwtSettings.FromConfiguration(provider.GetRequiredService<IConfiguration>()));
        services.AddSingleton(provider => BusinessClock.FromConfiguration(
            provider.GetRequiredService<IConfiguration>(), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(provider => new PeriodResolver(provider.GetRequiredService<BusinessClock>().Time));

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<JwtSettings>((options, jwt) =>
            {
                // Keep "sub" as "sub" instead of the long legacy claim type name.
                options.MapInboundClaims = false;
                options.TokenValidationParameters = jwt.ValidationParameters();
            });
        // Every endpoint requires a token unless it opts out with [AllowAnonymous]; a forgotten attribute fails closed.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        // Anything that uses the DbContext is scoped like the context itself; a singleton would keep the first
        // request's context forever and share it between concurrent requests.
        services.AddScoped<ICustomerCheck, CustomerCheck>();
        // Queries (ARCH-01 PR2, CQRS): every read is a query with one handler, shared by the API and the MCP server. A class that
        // answers several queries is still one instance per request. ACC-01a: the account list is read-only too, so the MCP
        // server's get_accounts gets it; the commands stay the API's.
        services.AddQuery<ListAccountsQuery, IReadOnlyList<AccountDto>, AccountReadService>();
        services.AddQuery<GetAccountQuery, AccountDto, AccountReadService>();
        services.AddScoped<IAccountReadService>(provider => provider.GetRequiredService<AccountReadService>());
        services.AddQuery<TransactionSearchQuery, TransactionSearchResult, TransactionSearchService>();
        services.AddQuery<GetTransactionQuery, TransactionItem, TransactionSearchService>();
        services.AddQuery<SpendingSummaryQuery, SpendingSummary, SpendingSummaryService>();
        services.AddQuery<CategoryBreakdownQuery, CategoryBreakdown, CategoryBreakdownService>();
        services.AddQuery<CategorySpendingQuery, CategorySpendingDetail, CategorySpendingService>();
        services.AddQuery<MerchantBreakdownQuery, MerchantBreakdown, MerchantSpendingService>();
        services.AddQuery<MerchantSpendingQuery, MerchantSpendingResult, MerchantSpendingService>();
        services.AddQuery<MerchantListQuery, MerchantList, MerchantSpendingService>();
        services.AddQuery<MerchantGroupSpendingQuery, MerchantGroupSpending, MerchantSpendingService>();
        services.AddQuery<SpendingComparisonQuery, SpendingComparison, SpendingComparisonService>();
        services.AddQuery<SpendingTrendQuery, SpendingTrend, SpendingComparisonService>();
        services.AddQuery<HighestTransactionsQuery, HighestTransactions, HighestTransactionsService>();
        services.AddQuery<RecurringPaymentQuery, RecurringPayments, RecurringPaymentService>();
        services.AddQuery<UpcomingPaymentQuery, UpcomingPayments, UpcomingPaymentService>();
        services.AddQuery<BudgetCheckQuery, BudgetCheck, BudgetCheckService>();
        services.AddQuery<SavingsSimulationQuery, SavingsSimulation, SavingsSimulationService>();
        services.AddQuery<IncomeShareQuery, IncomeShare, IncomeShareService>();
        services.AddQuery<SpendingAdviceQuery, SpendingAdvice, SpendingAdviceService>();
        services.AddQuery<OneOffWhatIfQuery, OneOffWhatIf, WhatIfService>();
        services.AddQuery<MonthlyWhatIfQuery, MonthlyWhatIf, WhatIfService>();
        services.AddQuery<SpendingBreakdownQuery, SpendingBreakdown, SpendingBreakdownService>();
        services.AddQuery<TransactionInsightQuery, TransactionInsight, SpendingBreakdownService>();
        services.AddQuery<RoutineItemsQuery, BreakdownPage<RoutineItem>, SpendingBreakdownService>();
        services.AddQuery<NonRoutineItemsQuery, BreakdownPage<NonRoutineItem>, SpendingBreakdownService>();
        // Not a query: a part the what-if and breakdown handlers read prices with.
        services.AddScoped<MarketPriceReader>();
        return services;
    }

    /// <summary>
    /// Registers <typeparamref name="THandler"/> once per request (also when it answers several queries) and answers
    /// <see cref="IQueryHandler{TQuery, TResult}"/> with that same instance (ARCH-01 PR2). The concrete class stays resolvable,
    /// because handlers that build on another one (a budget on the summary) take it by its class.
    /// </summary>
    public static IServiceCollection AddQuery<TQuery, TResult, THandler>(this IServiceCollection services)
        where TQuery : IQuery<TResult>
        where THandler : class, IQueryHandler<TQuery, TResult>
    {
        services.TryAddScoped<THandler>();
        services.AddScoped<IQueryHandler<TQuery, TResult>>(provider => provider.GetRequiredService<THandler>());
        return services;
    }

    /// <summary>
    /// Fails at startup with a clear message instead of on the first request: the connection string, the signing key
    /// and the demo moment are read and checked here.
    /// </summary>
    /// <exception cref="InvalidOperationException">A required setting is missing or invalid.</exception>
    public static void EnsureBankingCoreSettings(this WebApplication app, string connectionStringKey = ConnectionStringKey)
    {
        if (string.IsNullOrWhiteSpace(app.Configuration[connectionStringKey]))
            throw new InvalidOperationException($"Set {connectionStringKey} before starting.");
        app.Services.GetRequiredService<JwtSettings>();
        app.Services.GetRequiredService<BusinessClock>();
    }
}
