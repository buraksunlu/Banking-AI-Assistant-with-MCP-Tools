using BankingAI.Application.Analytics;
using BankingAI.Application.Cqrs;
using BankingAI.Data;
using BankingAI.Data.Entities;
using BankingAI.Data.Enums;
using BankingAI.Data.Writing;
using Microsoft.EntityFrameworkCore;

namespace BankingAI.Application.Accounts.Commands;

/// <summary>
/// Opens a personal account (API-07; a command since ARCH-01). It holds only what the customer may choose, a name and a
/// currency; owner, number, type (always Personal), balance (always 0) and creation time are decided by the backend.
/// <see cref="CustomerId"/> comes from the token; <see cref="IdempotencyKey"/> is optional, because a duplicate empty
/// account is harmless while a duplicate payment is not.
/// </summary>
public sealed record OpenAccountCommand(Guid CustomerId, string AccountName, string CurrencyCode, string? IdempotencyKey = null)
    : ICommand<AccountWriteResult>;

/// <summary>The opened account, and whether this call was a retry that found it already opened.</summary>
public sealed record AccountWriteResult(AccountDto Account, bool Replayed);

/// <summary>
/// Carries out <see cref="OpenAccountCommand"/> on PostgreSQL: a personal account with a zero balance and a new "ACC-n"
/// number, returned exactly as <see cref="IAccountReadService.GetAsync"/> would. With an idempotency key, a retry of the same
/// request returns the account it already opened instead of opening a second one. Registered only by the API.
/// </summary>
/// <remarks>
/// Errors: <see cref="ArgumentException"/> for an empty customer id, or a name or currency the account rules reject;
/// <see cref="KeyNotFoundException"/> when the customer does not exist; <see cref="IdempotencyConflictException"/> when the
/// key already opened a different account.
/// </remarks>
public sealed class OpenAccountHandler(BankingDbContext db, PeriodResolver periodResolver, IAccountReadService reader)
    : ICommandHandler<OpenAccountCommand, AccountWriteResult>
{
    // Customer lookup goes through the same place as every read, so "customer not found" means the same everywhere.
    private readonly CustomerScope _customer = new(db, periodResolver);

    /// <inheritdoc />
    public async Task<AccountWriteResult> HandleAsync(OpenAccountCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        Guid? id = command.IdempotencyKey is null ? null : IdempotentId.For(IdempotentId.Account, command.CustomerId, command.IdempotencyKey);
        await _customer.ResolveAccountsAsync(command.CustomerId, accountId: null, personalOnly: false, cancellationToken);

        // Optional key (decision 2-A): a retry finds the account it already opened.
        if (id is { } existingId && await ReplayAsync(existingId, command, cancellationToken) is { } replay)
            return replay;

        // The sequence hands out each number exactly once, even to concurrent requests, so no retry or lock
        // is needed. Taking it before the insert keeps the entity complete for the C# validation.
        var number = await db.Database
            .SqlQueryRaw<long>($"SELECT nextval('\"{BankingDbContext.AccountNumberSequence}\"') AS \"Value\"")
            .SingleAsync(cancellationToken);

        // Type, balance and creation time are never taken from the caller: always Personal, always 0, and
        // CreatedAt is set to server time by SaveChanges. Name and currency are validated there as well.
        var entity = new Account
        {
            Id = id ?? Guid.NewGuid(),
            CustomerId = command.CustomerId,
            AccountName = command.AccountName,
            AccountNumber = $"ACC-{number}",
            CurrencyCode = command.CurrencyCode,
            AccountType = AccountType.Personal
        };
        db.Accounts.Add(entity);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (ArgumentException)
        {
            // Leave the context clean for the caller; the rejected account must not be saved by a later call.
            db.Entry(entity).State = EntityState.Detached;
            throw;
        }
        catch (DbUpdateException error) when (id is not null && error.InnerException is Npgsql.PostgresException
                                              { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent retry with the same key opened it between our check and our insert.
            db.Entry(entity).State = EntityState.Detached;
            return await ReplayAsync(entity.Id, command, cancellationToken) ?? throw new IdempotencyConflictException();
        }

        return new AccountWriteResult(await reader.GetAsync(command.CustomerId, entity.Id, cancellationToken), Replayed: false);
    }

    // The account this key already opened: the same request is a replay, a different one a conflict; none yet is null.
    private async Task<AccountWriteResult?> ReplayAsync(Guid id, OpenAccountCommand command, CancellationToken cancellationToken)
    {
        var stored = await db.Accounts.AsNoTracking()
            .Where(a => a.Id == id)
            .Select(a => new { a.CustomerId, a.AccountName, a.CurrencyCode })
            .SingleOrDefaultAsync(cancellationToken);
        if (stored is null)
            return null;
        if (stored.CustomerId != command.CustomerId || stored.AccountName != command.AccountName
            || stored.CurrencyCode != command.CurrencyCode)
            throw new IdempotencyConflictException();
        return new AccountWriteResult(await reader.GetAsync(command.CustomerId, id, cancellationToken), Replayed: true);
    }
}
