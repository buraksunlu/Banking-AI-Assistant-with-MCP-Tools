namespace BankingAI.Application.Cqrs;

/// <summary>
/// Answers one kind of <see cref="IQuery{TResult}"/>. Each query has exactly one handler. A handler only reads; no class is
/// both a query handler and an <see cref="ICommandHandler{TCommand, TResult}"/>, and a test keeps it so.
/// </summary>
/// <typeparam name="TQuery">The query this handler answers.</typeparam>
/// <typeparam name="TResult">What the query answers.</typeparam>
public interface IQueryHandler<in TQuery, TResult> where TQuery : IQuery<TResult>
{
    /// <summary>Answers <paramref name="query"/>; nothing is written.</summary>
    Task<TResult> HandleAsync(TQuery query, CancellationToken cancellationToken = default);
}
