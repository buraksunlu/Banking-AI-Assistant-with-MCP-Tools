namespace BankingAI.Application.Cqrs;

/// <summary>
/// A request that changes state (ARCH-01, CQRS): opening an account, adding a transaction. It carries everything the
/// change needs, the customer from the token included, and answers with <typeparamref name="TResult"/>. Reads are not
/// commands; they never reach a command handler.
/// </summary>
/// <typeparam name="TResult">What the handler answers once the change is stored.</typeparam>
public interface ICommand<TResult>
{
}
