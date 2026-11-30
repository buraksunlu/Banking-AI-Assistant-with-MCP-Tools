namespace BankingAI.Application.Cqrs;

/// <summary>
/// Carries out one kind of <see cref="ICommand{TResult}"/>: checks its rules, stores the change and answers. Each command
/// has exactly one handler, and handlers are registered only by the API: the MCP server, which the model drives, has none,
/// so no tool can reach a write (tests in both projects keep it so).
/// </summary>
/// <typeparam name="TCommand">The command this handler carries out.</typeparam>
/// <typeparam name="TResult">What the command answers.</typeparam>
public interface ICommandHandler<in TCommand, TResult> where TCommand : ICommand<TResult>
{
    /// <summary>Carries out <paramref name="command"/> and returns its result; a refused command stores nothing.</summary>
    Task<TResult> HandleAsync(TCommand command, CancellationToken cancellationToken = default);
}
