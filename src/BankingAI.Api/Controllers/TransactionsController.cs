using System.Text.Json.Serialization;
using BankingAI.Api.Errors;
using BankingAI.Api.Queries;
using BankingAI.Api.Security;
using BankingAI.Application.Analytics;
using BankingAI.Application.Cqrs;
using BankingAI.Application.Transactions.Commands;
using BankingAI.Data.Enums;
using BankingAI.Hosting.Security;
using Microsoft.AspNetCore.Mvc;

namespace BankingAI.Api.Controllers;

/// <summary>
/// One page of an account's transactions: the resolved period, how many transactions it holds, whether more
/// pages follow and the cursor that asks for the next one (null on the last page), and the items (the shared
/// <see cref="TransactionItem"/>, newest first).
/// </summary>
public sealed record TransactionPage(
    ResolvedPeriod Period, int TotalCount, bool HasMore, string? NextCursor, IReadOnlyList<TransactionItem> Items);

/// <summary>
/// The logged-in customer's transactions: an account's list, the search over all accounts, single transactions and
/// adding a synthetic one.
/// Listing, filtering and ownership are done by query handlers (<see cref="TransactionSearchService"/>,
/// <see cref="SpendingBreakdownService"/>), writing by <see cref="AddTransactionHandler"/>, a command (ARCH-01, CQRS). Each action
/// takes only its own handler; this controller only translates HTTP.
/// </summary>
/// <remarks>
/// Each action carries its full route because the two live under different roots: a list belongs to an
/// account, while a single transaction is addressed by its own id.
/// </remarks>
[ApiController]
public sealed class TransactionsController : ControllerBase
{
    /// <summary>Period used when the client gives neither a period nor dates (decision 1-B).</summary>
    public const PeriodKind DefaultPeriod = PeriodKind.Last3Months;

    /// <summary>
    /// <c>GET /api/accounts/{accountId}/transactions</c>: a page of the account's transactions, newest first.
    /// Either a symbolic <paramref name="period"/> (<c>AllTime</c> is the whole history) or both <paramref name="from"/>
    /// and <paramref name="to"/> (local dates, inclusive); neither means the last three months. The next page is asked
    /// for with the previous page's <c>nextCursor</c> (API-17). Another customer's account is a 404.
    /// </summary>
    [HttpGet("api/accounts/{accountId}/transactions")]
    public async Task<ActionResult<TransactionPage>> ListAsync(
        Guid accountId,
        [FromServices] IQueryHandler<TransactionSearchQuery, TransactionSearchResult> handler,
        [FromQuery] string? period,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int limit = TransactionSearchService.DefaultLimit,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        var kind = PeriodParameters.Resolve(period, from, to, DefaultPeriod, allowAllTime: true);

        // The limit, the cursor and date rules are the service's and the period resolver's; their errors, like a
        // missing or foreign account, are answered by ApiExceptionHandler.
        var result = await handler.HandleAsync(
            new TransactionSearchQuery(User.GetCustomerId(), kind, from, to, accountId, Limit: limit, Cursor: cursor),
            cancellationToken);
        return Ok(new TransactionPage(result.Period, result.TotalCount, result.HasMore, result.NextCursor, result.Items));
    }

    /// <summary>
    /// <c>GET /api/transactions</c>: searches all of the customer's accounts (a Business shop account included) like a
    /// statement, newest first, with optional filters: kind, direction, category or only unclassified purchases, merchant
    /// (matched against the customer's own merchants, never guessed), one account, a currency and an inclusive amount
    /// range in it (ANA-11), or only the Personal or only the Business accounts (CHAT-07: the spending figures count
    /// Personal accounts only, so a chat link asks for the same). Without a period the last three months are searched, like an account's list (decision
    /// K1-B); <c>AllTime</c> is the whole history. The answer names its period; the next page is asked for with the
    /// previous page's <c>nextCursor</c> (API-17).
    /// </summary>
    [HttpGet("api/transactions")]
    public async Task<ActionResult<TransactionSearchResult>> SearchAsync(
        [FromQuery] string? period,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] Guid? accountId,
        [FromQuery] string? kind,
        [FromQuery] string? direction,
        [FromQuery] string? categoryCode,
        [FromServices] IQueryHandler<TransactionSearchQuery, TransactionSearchResult> handler,
        [FromQuery] bool onlyUnclassified = false,
        [FromQuery] string? merchant = null,
        [FromQuery] int limit = TransactionSearchService.DefaultLimit,
        [FromQuery] string? cursor = null,
        [FromQuery] string? minAmount = null,
        [FromQuery] string? maxAmount = null,
        [FromQuery] string? currencyCode = null,
        [FromQuery] string? accountType = null,
        [FromQuery] string? counterparty = null,
        CancellationToken cancellationToken = default) =>
        // Filter combinations, paging bounds and account ownership are the service's rules.
        Ok(await handler.HandleAsync(
            new TransactionSearchQuery(User.GetCustomerId(), PeriodParameters.Resolve(period, from, to, DefaultPeriod, allowAllTime: true),
                from, to, accountId,
                ExactEnum.Parse<TransactionKind>(kind, nameof(kind), "Purchase, Sale, Transfer, Salary veya OpeningFunding olmalı."),
                ExactEnum.Parse<TransactionDirection>(direction, nameof(direction), "Debit veya Credit olmalı."),
                categoryCode, onlyUnclassified, merchant, limit, cursor,
                AmountParameter.Parse(minAmount, nameof(minAmount)), AmountParameter.Parse(maxAmount, nameof(maxAmount)), currencyCode,
                ExactEnum.Parse<AccountType>(accountType, nameof(accountType), "Personal veya Business olmalı."), counterparty),
            cancellationToken));

    /// <summary>
    /// <c>GET /api/transactions/breakdown</c> (DEMO-02): the period's purchases on personal accounts in two groups, "Rutin ve temel" and
    /// "Rutin olmayan", per currency, with the non-routine discretionary lira spending compared with dollars, euros and gold bought on
    /// each purchase's own day and at most two habit advices. The period is required (no <c>AllTime</c>); a period longer than 31 days
    /// answers <c>periodTooLong: true</c> with no currencies, and the client shows the plain list. <paramref name="categoryCode"/> and
    /// <paramref name="merchant"/> narrow it like a chat answer's link.
    /// </summary>
    [HttpGet("api/transactions/breakdown")]
    public async Task<ActionResult<SpendingBreakdown>> BreakdownAsync(
        [FromQuery] string? period,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] string? categoryCode,
        [FromQuery] string? merchant,
        [FromServices] IQueryHandler<SpendingBreakdownQuery, SpendingBreakdown> handler,
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            Breakdown(period, from, to, categoryCode, merchant), cancellationToken));

    /// <summary>
    /// <c>GET /api/transactions/breakdown/routine</c> (IOS-14): the next page of a currency's "Rutin ve temel" rows, after
    /// <paramref name="cursor"/> (a group's or a page's <c>nextCursor</c>; without it the first page). The period, category and
    /// merchant are the breakdown's own; a period longer than 31 days is a 400, its rows are the plain list's.
    /// </summary>
    [HttpGet("api/transactions/breakdown/routine")]
    public async Task<ActionResult<BreakdownPage<RoutineItem>>> RoutineItemsAsync(
        [FromQuery] string? period,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] string? categoryCode,
        [FromQuery] string? merchant,
        [FromQuery] string? currencyCode,
        [FromQuery] string? cursor,
        [FromServices] IQueryHandler<RoutineItemsQuery, BreakdownPage<RoutineItem>> handler,
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new RoutineItemsQuery(Breakdown(period, from, to, categoryCode, merchant), currencyCode, cursor), cancellationToken));

    /// <summary>
    /// <c>GET /api/transactions/breakdown/non-routine</c> (IOS-14): the next page of a currency's "Rutin olmayan" rows, like
    /// <c>breakdown/routine</c>.
    /// </summary>
    [HttpGet("api/transactions/breakdown/non-routine")]
    public async Task<ActionResult<BreakdownPage<NonRoutineItem>>> NonRoutineItemsAsync(
        [FromQuery] string? period,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] string? categoryCode,
        [FromQuery] string? merchant,
        [FromQuery] string? currencyCode,
        [FromQuery] string? cursor,
        [FromServices] IQueryHandler<NonRoutineItemsQuery, BreakdownPage<NonRoutineItem>> handler,
        CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(
            new NonRoutineItemsQuery(Breakdown(period, from, to, categoryCode, merchant), currencyCode, cursor), cancellationToken));

    private SpendingBreakdownQuery Breakdown(string? period, DateOnly? from, DateOnly? to, string? categoryCode, string? merchant) =>
        new(User.GetCustomerId(), PeriodParameters.Resolve(period, from, to, null), from, to, categoryCode, merchant);

    /// <summary>
    /// <c>GET /api/transactions/{id}/insight</c> (DEMO-02): one transaction's routine reason and spending group and, for a non-routine
    /// discretionary lira purchase at least 7 days old, what it would be worth in dollars, euros and gold today; otherwise a fixed note
    /// says why. Another customer's transaction gets exactly the 404 of a missing one.
    /// </summary>
    [HttpGet("api/transactions/{id}/insight")]
    public async Task<ActionResult<TransactionInsight>> InsightAsync(
        Guid id, [FromServices] IQueryHandler<TransactionInsightQuery, TransactionInsight> handler, CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(new TransactionInsightQuery(User.GetCustomerId(), id), cancellationToken));

    /// <summary>
    /// <c>GET /api/transactions/{id}</c>: one transaction of the customer, of any kind and on any of their accounts,
    /// without a period limit. Another customer's transaction gets exactly the 404 of a missing one; an id that is
    /// not a GUID is a 400.
    /// </summary>
    [HttpGet("api/transactions/{id}")]
    public async Task<ActionResult<TransactionItem>> GetAsync(
        Guid id, [FromServices] IQueryHandler<GetTransactionQuery, TransactionItem> handler, CancellationToken cancellationToken) =>
        Ok(await handler.HandleAsync(new GetTransactionQuery(User.GetCustomerId(), id), cancellationToken));

    /// <summary>
    /// <c>POST /api/accounts/{accountId}/transactions</c>: adds a synthetic Purchase or Salary to one of the
    /// customer's accounts and answers 201 with its <c>Location</c> and the transaction exactly as
    /// <c>GET /api/transactions/{id}</c> returns it. Needs an <c>Idempotency-Key</c>: the same key again returns
    /// the first answer. A balance that would leave its range, or a key reused for another request, is a 409;
    /// another customer's account is a 404.
    /// </summary>
    [HttpPost("api/accounts/{accountId}/transactions")]
    [ProducesResponseType<TransactionItem>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status409Conflict,
        Description = "The balance would leave its range (balance_limit) or the key was used for another request (idempotency_conflict).")]
    public async Task<ActionResult<TransactionItem>> CreateAsync(
        Guid accountId, CreateTransactionRequest request,
        [FromHeader(Name = ApiProblems.IdempotencyKeyHeader)] string? idempotencyKey,
        [FromServices] ICommandHandler<AddTransactionCommand, TransactionWriteResult> addTransaction,
        CancellationToken cancellationToken)
    {
        // Required and validated by the request rules before this runs, so the values are present. The key is
        // checked by the handler (required for money), so its error names the field like every other rule.
        var result = await addTransaction.HandleAsync(new AddTransactionCommand(User.GetCustomerId(), accountId,
            request.Kind!.Value, request.Amount!.Value, request.Description, request.Merchant, idempotencyKey), cancellationToken);
        // A retry gets the first answer unchanged (201, same body and Location); the header only says so.
        if (result.Replayed)
            Response.Headers[ApiProblems.ReplayedHeader] = "true";
        return CreatedAtAction(nameof(GetAsync), new { id = result.Transaction.Id }, result.Transaction);
    }
}

/// <summary>
/// Body of <c>POST /api/accounts/{accountId}/transactions</c> (API-11): only the event itself. The backend
/// derives direction from the kind and currency from the account, takes the account from the URL and the time
/// from its own clock, and owns every category field; any of those in the JSON is a 400.
/// </summary>
/// <remarks>The rules are in <see cref="Validation.CreateTransactionRequestValidator"/> (API-18).</remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateTransactionRequest
{
    /// <summary>
    /// <c>Purchase</c> (money out) or <c>Salary</c> (money in, so new zero-balance accounts can be used).
    /// Two-legged kinds (Transfer, Sale) and OpeningFunding are not accepted.
    /// </summary>
    public TransactionKind? Kind { get; init; }

    /// <summary>Positive, at most two decimals, within the money ceiling; never rounded.</summary>
    public decimal? Amount { get; init; }

    /// <summary>The raw statement text, 1–500 characters, not only whitespace.</summary>
    public string Description { get; init; } = "";

    /// <summary>
    /// Optional shop name, part of the event like on a card statement (1–150 characters). The category, the
    /// bank's interpretation, is never taken from the client.
    /// </summary>
    public string? Merchant { get; init; }
}
