using BankingAI.Data;
using BankingAI.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace BankingAI.McpServer.Tests;

// ARCH-01 PR3 (SEC-04). The MCP server reaches the database as bankingai_reader (scripts/db-reader-role.sql): it reads six
// tables and can change none, whatever the code asks. Every statement here runs on the server's own DbContext, so it is the
// connection the tools use. The write attempts are "WHERE false": even if a grant were wrong, no row could change.
[Trait("Category", "PostgreSQL")]
public sealed class ReadOnlyDatabaseTests
{
    private const string ReadableTables = "Accounts, Customers, DailyMarketPrices, MarketAssets, TransactionCategories, Transactions";

    private static async Task<T> WithDbAsync<T>(Func<BankingDbContext, Task<T>> action)
    {
        await using var server = McpTestServer.Create();
        await using var scope = server.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<BankingDbContext>());
    }

    private static Task<string> TablesWithAsync(BankingDbContext db, string privileges) =>
        db.Database.SqlQueryRaw<string>(
            """
            SELECT coalesce(string_agg(tablename, ', ' ORDER BY tablename), '') AS "Value" FROM pg_tables
            WHERE schemaname = 'public' AND has_table_privilege(format('%I.%I', schemaname, tablename), {0})
            """, privileges).SingleAsync();

    [Fact]
    public async Task The_role_reads_exactly_the_tables_the_tools_need()
    {
        Assert.Equal(ReadableTables, await WithDbAsync(db => TablesWithAsync(db, "SELECT")));
    }

    [Fact]
    public async Task The_role_can_change_no_table()
    {
        Assert.Equal("", await WithDbAsync(db => TablesWithAsync(db, "INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER")));
    }

    [Fact]
    public async Task Transactions_start_read_only()
    {
        var error = await WithDbAsync(db => Assert.ThrowsAsync<PostgresException>(
            () => db.Database.ExecuteSqlRawAsync("""UPDATE "Accounts" SET "Balance" = "Balance" WHERE false""")));

        Assert.Equal(PostgresErrorCodes.ReadOnlySqlTransaction, error.SqlState);
    }

    // The read-only default is only a second layer: a session may switch it off. The grants hold on their own.
    [Fact]
    public async Task A_write_is_refused_even_in_a_read_write_transaction()
    {
        var error = await WithDbAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ WRITE");
            return await Assert.ThrowsAsync<PostgresException>(
                () => db.Database.ExecuteSqlRawAsync("""UPDATE "Accounts" SET "Balance" = "Balance" WHERE false"""));
        });

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task Password_hashes_are_out_of_reach()
    {
        var error = await WithDbAsync(db => Assert.ThrowsAsync<PostgresException>(
            () => db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM "CustomerCredentials" """).SingleAsync()));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task The_server_refuses_to_start_with_a_role_that_can_write()
    {
        // The API's connection: the owner of the tables, a copy-paste away from the right setting.
        var owner = Environment.GetEnvironmentVariable(BankingServiceCollectionExtensions.ConnectionStringKey)!;
        await using var server = McpTestServer.Create(settings: (ReadOnlyDatabase.ConnectionStringKey, owner));

        var error = Assert.Throws<InvalidOperationException>(() => server.CreateClient());

        Assert.Contains(ReadOnlyDatabase.ConnectionStringKey, error.Message);
        Assert.DoesNotContain("Password", error.Message, StringComparison.OrdinalIgnoreCase);
    }
}
