namespace BankingAI.Application.Cqrs;

/// <summary>
/// A request that only reads (ARCH-01, CQRS): a spending summary, an account, a page of transactions. It carries everything the
/// answer depends on, the customer from the token included, and never changes state; that is what lets the API and the
/// MCP server, which the model drives, share every query.
/// </summary>
/// <typeparam name="TResult">What the handler answers.</typeparam>
public interface IQuery<TResult>
{
}
