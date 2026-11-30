using BankingAI.Application.Analytics;
using BankingAI.Application.Cqrs;
using BankingAI.Data;
using BankingAI.Data.Entities;
using BankingAI.Data.Enums;
using BankingAI.Data.Writing;
using Microsoft.EntityFrameworkCore;

namespace BankingAI.Application.Transactions.Commands;

/// <summary>
/// Adds a Purchase (money out) or a Salary (money in) to one of the customer's accounts (API-11; a command since ARCH-01).
/// It holds only what the customer may say about the event; direction, currency, time and every category field are decided
/// by the backend. <see cref="CustomerId"/> comes from the token, never from the request; <see cref="IdempotencyKey"/> is
/// required, because without it a retried request would move money twice.
/// </summary>
public sealed record AddTransactionCommand(
    Guid CustomerId, Guid AccountId, TransactionKind Kind, decimal Amount, string Description, string? Merchant,
    string? IdempotencyKey) : ICommand<TransactionWriteResult>;

/// <summary>
/// The written transaction, and whether this call was a retry that found it already written (nothing moved again).
/// </summary>
public sealed record TransactionWriteResult(TransactionItem Transaction, bool Replayed);

/// <summary>
/// Carries out <see cref="AddTransactionCommand"/> on PostgreSQL through the atomic <see cref="TransactionWriter"/>: the row
/// and the balance change in one database transaction, then the transaction is returned exactly as
/// <see cref="TransactionSearchService.GetAsync"/> would. Registered only by the API; the LLM and MCP stay read-only.
/// </summary>
/// <remarks>
/// Errors: <see cref="ArgumentException"/> for an empty customer id, a kind other than Purchase/Salary, a Salary with a
/// merchant, a missing or malformed idempotency key, or values the transaction rules reject; <see cref="KeyNotFoundException"/>
/// when the customer, or the account, is missing or someone else's; <see cref="BalanceLimitException"/> when the balance would
/// leave its range; <see cref="IdempotencyConflictException"/> when the key was used for a different transaction. Nothing is
/// written in any of these cases.
/// </remarks>
public sealed class AddTransactionHandler(
    BankingDbContext db, PeriodResolver periodResolver, TimeProvider clock, TransactionSearchService reader)
    : ICommandHandler<AddTransactionCommand, TransactionWriteResult>
{
    private readonly CustomerScope _scope = new(db, periodResolver);

    /// <inheritdoc />
    public async Task<TransactionWriteResult> HandleAsync(AddTransactionCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        // Transfers and sales need both legs and opening funding is seed-only, so only these two map to a direction.
        var direction = command.Kind switch
        {
            TransactionKind.Purchase => TransactionDirection.Debit,
            TransactionKind.Salary => TransactionDirection.Credit,
            _ => throw new ArgumentException("Yalnız Purchase veya Salary eklenebilir.", nameof(command.Kind))
        };
        if (command.Kind == TransactionKind.Salary && command.Merchant is not null)
            throw new ArgumentException("Maaş işleminde mağaza adı olmaz.", nameof(command.Merchant));
        // Required for money (decision 2-A): without it a retried request would silently move money twice.
        if (command.IdempotencyKey is null)
            throw new ArgumentException("Zorunlu alan.", "idempotencyKey");
        var id = IdempotentId.For(IdempotentId.Transaction, command.CustomerId, command.IdempotencyKey);

        // Same ownership rule as every read: a foreign account looks exactly like a missing one.
        var (_, accounts) = await _scope.ResolveAccountsAsync(command.CustomerId, command.AccountId, personalOnly: false, cancellationToken);
        var currencyCode = await db.Accounts.AsNoTracking()
            .Where(a => accounts.Contains(a.Id))
            .Select(a => a.CurrencyCode)
            .SingleAsync(cancellationToken);

        // Read the clock before building the entity: its CreatedAt default is taken at construction, and the
        // writer rejects an OccurredAt that is later than CreatedAt.
        var occurredAt = clock.GetUtcNow();
        var entity = new Transaction
        {
            Id = id,
            AccountId = command.AccountId,
            Kind = command.Kind,
            Direction = direction,
            Amount = command.Amount,
            CurrencyCode = currencyCode,
            RawDescription = command.Description,
            NormalizedMerchant = command.Merchant,
            OccurredAt = occurredAt
        };

        // Insert and balance change in one DB transaction; a balance outside its range throws BalanceLimitException
        // and nothing is written. There is deliberately no balance check before this: another request could change
        // the balance in between, so only the atomic update decides. The same key again finds its own row: the same
        // event is a replay, a different one an IdempotencyConflictException.
        var outcome = await TransactionWriter.AddAsync(db, entity, cancellationToken);

        // A replay reads the stored row, so it returns the first answer (its original time included).
        return new TransactionWriteResult(await reader.GetAsync(command.CustomerId, id, cancellationToken),
            Replayed: outcome == WriteOutcome.AlreadyExisted);
    }
}
