using BankingAI.Api.Queries;
using BankingAI.Api.Security;
using BankingAI.Application.Analytics;
using BankingAI.Application.Cqrs;
using BankingAI.Application.Investment;
using BankingAI.Hosting.Security;
using Microsoft.AspNetCore.Mvc;

namespace BankingAI.Api.Controllers;

/// <summary>
/// The deterministic analytics of the logged-in customer (ANA-09). Every figure is computed by a query handler (ARCH-01 PR2,
/// CQRS); each action takes only its own handler, so its signature says which query it runs. This controller only reads the
/// query string and passes the token's customer on. A period is required
/// (decision 3-A): either a symbolic <c>period</c> or both <c>from</c> and <c>to</c>.
/// </summary>
[ApiController]
[Route("api/analytics")]
public sealed class AnalyticsController : ControllerBase
{
    /// <summary>
    /// <c>GET /api/analytics/spending-summary</c>: spending (purchases only) per currency, with the unclassified part.
    /// </summary>
    [HttpGet("spending-summary")]
    public async Task<ActionResult<SpendingSummary>> SpendingSummaryAsync(
        [FromQuery] string? period, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? accountId,
        [FromServices] IQueryHandler<SpendingSummaryQuery, SpendingSummary> handler, CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(new SpendingSummaryQuery(Spending(period, from, to, accountId)), cancellationToken));

    /// <summary><c>GET /api/analytics/category-breakdown</c>: spending per category and currency, largest first.</summary>
    [HttpGet("category-breakdown")]
    public async Task<ActionResult<CategoryBreakdown>> CategoryBreakdownAsync(
        [FromQuery] string? period, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? accountId,
        [FromServices] IQueryHandler<CategoryBreakdownQuery, CategoryBreakdown> handler, CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(new CategoryBreakdownQuery(Spending(period, from, to, accountId)), cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/category-spending</c>: one category's spending per currency (UX-01 PR3): the period and the one
    /// before it, its merchants, the largest purchase, the last six complete months plus the running one and the share of
    /// all spending. <c>categoryCode</c> must be a defined category code.
    /// </summary>
    [HttpGet("category-spending")]
    public async Task<ActionResult<CategorySpendingDetail>> CategorySpendingAsync(
        [FromQuery] string? categoryCode,
        [FromQuery] string? period, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? accountId,
        [FromServices] IQueryHandler<CategorySpendingQuery, CategorySpendingDetail> handler, CancellationToken cancellationToken) =>
        // A missing code reaches the service's own text rule, which names the field.
        Ok(await handler.HandleAsync(
            new CategorySpendingQuery(Spending(period, from, to, accountId), categoryCode!), cancellationToken));

    /// <summary><c>GET /api/analytics/merchant-breakdown</c>: spending per merchant and currency, largest first.</summary>
    [HttpGet("merchant-breakdown")]
    public async Task<ActionResult<MerchantBreakdown>> MerchantBreakdownAsync(
        [FromQuery] string? period, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? accountId,
        [FromServices] IQueryHandler<MerchantBreakdownQuery, MerchantBreakdown> handler, CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(new MerchantBreakdownQuery(Spending(period, from, to, accountId)), cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/merchant-spending</c>: spending at one merchant. The text is matched against the
    /// customer's own merchants; an ambiguous or unknown name returns the match without amounts, never a guess.
    /// </summary>
    [HttpGet("merchant-spending")]
    public async Task<ActionResult<MerchantSpendingResult>> MerchantSpendingAsync(
        [FromQuery] string? merchant,
        [FromQuery] string? period, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? accountId,
        [FromServices] IQueryHandler<MerchantSpendingQuery, MerchantSpendingResult> handler, CancellationToken cancellationToken) =>
        // A missing merchant reaches the service's own text rule, which names the field.
        Ok(await handler.HandleAsync(new MerchantSpendingQuery(Spending(period, from, to, accountId), merchant!), cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/period-comparison</c>: spending of two periods per currency, with the change and the
    /// categories that caused it (largest first). The comparison is required: <c>PreviousFullMonth</c> (last complete
    /// month against the month before), <c>MonthToDate</c>, or two explicit ranges given by four dates.
    /// </summary>
    [HttpGet("period-comparison")]
    public async Task<ActionResult<SpendingComparison>> PeriodComparisonAsync(
        [FromQuery] string? comparison,
        [FromQuery] DateOnly? currentFrom, [FromQuery] DateOnly? currentTo,
        [FromQuery] DateOnly? previousFrom, [FromQuery] DateOnly? previousTo,
        [FromQuery] Guid? accountId, [FromServices] IQueryHandler<SpendingComparisonQuery, SpendingComparison> handler,
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new SpendingComparisonQuery(User.GetCustomerId(),
                PeriodParameters.ResolveComparison(comparison, currentFrom, currentTo, previousFrom, previousTo),
                currentFrom, currentTo, previousFrom, previousTo, accountId),
            cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/monthly-trend</c>: spending per calendar month for the last <c>months</c> complete months
    /// plus the running month; a month without spending is 0. Optionally narrowed to one category or one merchant.
    /// </summary>
    [HttpGet("monthly-trend")]
    public async Task<ActionResult<SpendingTrend>> MonthlyTrendAsync(
        [FromQuery] int? months, [FromQuery] string? categoryCode, [FromQuery] string? merchant, [FromQuery] Guid? accountId,
        [FromServices] IQueryHandler<SpendingTrendQuery, SpendingTrend> handler, CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new SpendingTrendQuery(User.GetCustomerId(), PeriodParameters.TrendMonths(months), categoryCode, merchant, accountId),
            cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/highest-transactions</c>: the largest purchases per currency (5 by default, at most 100).
    /// <c>includeAllTransactions=true</c> widens it to every kind on every account of the customer. An optional inclusive
    /// amount range needs <c>currencyCode</c> (ANA-11).
    /// </summary>
    [HttpGet("highest-transactions")]
    public async Task<ActionResult<HighestTransactions>> HighestTransactionsAsync(
        [FromQuery] string? period, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? accountId,
        [FromQuery] int? limit, [FromQuery] bool? includeAllTransactions,
        [FromQuery] string? minAmount, [FromQuery] string? maxAmount, [FromQuery] string? currencyCode,
        [FromServices] IQueryHandler<HighestTransactionsQuery, HighestTransactions> handler, CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new HighestTransactionsQuery(User.GetCustomerId(), PeriodParameters.Resolve(period, from, to, fallback: null),
                from, to, accountId, limit ?? HighestTransactionsService.DefaultLimit, includeAllTransactions ?? false,
                AmountParameter.Parse(minAmount, nameof(minAmount)), AmountParameter.Parse(maxAmount, nameof(maxAmount)),
                currencyCode),
            cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/recurring-payments</c>: the monthly payments found in the last six months and what they
    /// add up to per month. The six months are the rule itself, so this endpoint takes no period (decision K3-A).
    /// </summary>
    [HttpGet("recurring-payments")]
    public async Task<ActionResult<RecurringPayments>> RecurringPaymentsAsync(
        [FromQuery] Guid? accountId, [FromServices] IQueryHandler<RecurringPaymentQuery, RecurringPayments> handler,
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(new RecurringPaymentQuery(User.GetCustomerId(), accountId), cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/upcoming-payments</c>: the recurring payments expected in the next <c>days</c> days (1–31,
    /// default 30; decision K3-A), earliest first, with overdue ones flagged and an estimated total per currency. Dates
    /// and amounts are estimates from the recurring rule, never promises (ANA-12).
    /// </summary>
    [HttpGet("upcoming-payments")]
    public async Task<ActionResult<UpcomingPayments>> UpcomingPaymentsAsync(
        [FromQuery] int? days, [FromQuery] Guid? accountId,
        [FromServices] IQueryHandler<UpcomingPaymentQuery, UpcomingPayments> handler,
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new UpcomingPaymentQuery(User.GetCustomerId(), days ?? UpcomingPaymentService.DefaultDays, accountId), cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/budget-check</c>: this month's spending against a budget given by the user (never stored):
    /// spent, remaining or over, daily average and a linear month-end projection whose method is named in the answer.
    /// Without <c>categoryCode</c> and <c>merchant</c> the budget covers total spending; <c>currencyCode</c> is required
    /// (ANA-13).
    /// </summary>
    [HttpGet("budget-check")]
    public async Task<ActionResult<BudgetCheck>> BudgetCheckAsync(
        [FromQuery] string? amount, [FromQuery] string? currencyCode, [FromQuery] string? categoryCode, [FromQuery] string? merchant,
        [FromQuery] Guid? accountId, [FromServices] IQueryHandler<BudgetCheckQuery, BudgetCheck> handler,
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new BudgetCheckQuery(User.GetCustomerId(), AmountParameter.Required(amount, nameof(amount), "Bütçe tutarı zorunlu."),
                currencyCode, categoryCode, merchant, accountId),
            cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/savings-simulation</c>: "what if I cut it by N %?". The average of the last <c>months</c>
    /// complete months (default 6, months without spending included) times the rate, per month and per year, one row per
    /// currency; the assumption is named in <c>method</c>. Not investment advice: no return, interest or inflation (ANA-14).
    /// </summary>
    [HttpGet("savings-simulation")]
    public async Task<ActionResult<SavingsSimulation>> SavingsSimulationAsync(
        [FromQuery] int? reductionPercent, [FromQuery] string? categoryCode, [FromQuery] string? merchant, [FromQuery] int? months,
        [FromQuery] Guid? accountId, [FromServices] IQueryHandler<SavingsSimulationQuery, SavingsSimulation> handler,
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new SavingsSimulationQuery(User.GetCustomerId(),
                RequiredParameter.Value(reductionPercent, nameof(reductionPercent), "Azaltma oranı zorunlu."),
                categoryCode, merchant, months ?? SavingsSimulationService.DefaultMonths, accountId),
            cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/income-share</c>: one complete month's spending and categories as a share of the average monthly
    /// salary of the three complete months ending with it (INC-01). Only <c>period=LastMonth</c> or <c>from</c>/<c>to</c>
    /// covering one whole calendar month; shares are null in a currency without salary.
    /// </summary>
    [HttpGet("income-share")]
    public async Task<ActionResult<IncomeShare>> IncomeShareAsync(
        [FromQuery] string? period, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromServices] IQueryHandler<IncomeShareQuery, IncomeShare> handler,
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new IncomeShareQuery(User.GetCustomerId(), PeriodParameters.Resolve(period, from, to, fallback: null), from, to),
            cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/spending-advice</c>: one complete month split into essential, discretionary and unknown spending,
    /// with at most two pieces of rule-based saving advice per currency (INC-02). The same month parameters as
    /// <c>income-share</c>; no advice without salary (<c>reason</c> NoIncome) or when every rule holds (NoRuleMatched).
    /// </summary>
    [HttpGet("spending-advice")]
    public async Task<ActionResult<SpendingAdvice>> SpendingAdviceAsync(
        [FromQuery] string? period, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromServices] IQueryHandler<SpendingAdviceQuery, SpendingAdvice> handler,
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new SpendingAdviceQuery(User.GetCustomerId(), PeriodParameters.Resolve(period, from, to, fallback: null), from, to),
            cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/what-if/one-off</c>: "had I not spent it" (INV-01): the period's lira spending (optionally one
    /// category) bought on the period's first day as USD, EUR and gram gold, valued on the customer's today with past prices only.
    /// One row per asset in a fixed order; a stale or missing price gives a row without figures. Every result carries the fixed
    /// warning: not a forecast, not investment advice.
    /// </summary>
    [HttpGet("what-if/one-off")]
    public async Task<ActionResult<OneOffWhatIf>> WhatIfOneOffAsync(
        [FromQuery] string? period, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string? categoryCode,
        [FromServices] IQueryHandler<OneOffWhatIfQuery, OneOffWhatIf> handler, CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new OneOffWhatIfQuery(User.GetCustomerId(), PeriodParameters.Resolve(period, from, to, fallback: null), from, to, categoryCode),
            cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/what-if/monthly</c>: "had I saved it every month" (INV-01): the same lira amount bought on the first
    /// day of each of the last <c>months</c> complete months (2-22, required; INV-03) as USD, EUR and gram gold, valued on the
    /// customer's today with past prices only, with each asset's volatility (worst and best month, largest fall, worst moment of
    /// the saving). The amount is either <c>amount</c> + <c>currencyCode=TRY</c> or <c>fromAdvice=true</c> (INC-02's advice for
    /// the last complete month), never both. Every result carries the fixed warning: not a forecast, not investment advice.
    /// </summary>
    [HttpGet("what-if/monthly")]
    public async Task<ActionResult<MonthlyWhatIf>> WhatIfMonthlyAsync(
        [FromQuery] string? amount, [FromQuery] string? currencyCode, [FromQuery] bool? fromAdvice, [FromQuery] int? months,
        [FromServices] IQueryHandler<MonthlyWhatIfQuery, MonthlyWhatIf> handler, CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new MonthlyWhatIfQuery(User.GetCustomerId(), AmountParameter.Parse(amount, nameof(amount)), currencyCode, fromAdvice == true,
                months),
            cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/merchants</c>: every merchant the customer has bought from on personal accounts, all time,
    /// with the latest category and purchase date (ANA-10). This is the closed set a model chooses names from.
    /// </summary>
    [HttpGet("merchants")]
    public async Task<ActionResult<MerchantList>> MerchantsAsync(
        [FromQuery] Guid? accountId, [FromServices] IQueryHandler<MerchantListQuery, MerchantList> handler, 
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(new MerchantListQuery(User.GetCustomerId(), accountId), cancellationToken));

    /// <summary>
    /// <c>GET /api/analytics/merchant-group-spending?merchants=…&amp;merchants=…</c>: spending at 1–20 merchants chosen from
    /// <c>/merchants</c> ("kahve" → Starbucks and Kahve Durağı), per currency and per merchant (ANA-10). Each name must be
    /// another spelling of one of the customer's merchants; anything else is a 400, never completed or guessed.
    /// </summary>
    [HttpGet("merchant-group-spending")]
    public async Task<ActionResult<MerchantGroupSpending>> MerchantGroupSpendingAsync(
        [FromQuery(Name = "merchants")] string[]? names,
        [FromQuery] string? period, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? accountId,
        [FromServices] IQueryHandler<MerchantGroupSpendingQuery, MerchantGroupSpending> handler,
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new MerchantGroupSpendingQuery(Spending(period, from, to, accountId), names ?? []), cancellationToken));

    // The customer comes from the token only; the period is required (no fallback).
    private SpendingQuery Spending(string? period, DateOnly? from, DateOnly? to, Guid? accountId) =>
        new(User.GetCustomerId(), PeriodParameters.Resolve(period, from, to, fallback: null), from, to, accountId);
}
