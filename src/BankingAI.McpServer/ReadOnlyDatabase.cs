using BankingAI.Data;
using Microsoft.EntityFrameworkCore;

namespace BankingAI.McpServer;

/// <summary>
/// The MCP server's database connection (ARCH-01 PR3, SEC-04). The model drives this server, so besides having no command
/// handler it connects with its own setting, as a PostgreSQL role that may only read a fixed list of tables and whose
/// transactions are read-only (<c>scripts/db-reader-role.sql</c>). The database itself refuses a write, whatever the code does.
/// </summary>
public static class ReadOnlyDatabase
{
    /// <summary>Configuration key of the read-only connection string; the API's own connection is never used here.</summary>
    public const string ConnectionStringKey = "BANKINGAI_MCP_CONNECTION_STRING";

    // Tables in public the connected role may change in any way; has_table_privilege is true if any listed privilege is held.
    private const string WritableTablesSql = """
        SELECT count(*)::int AS "Value" FROM pg_tables
        WHERE schemaname = 'public'
          AND has_table_privilege(format('%I.%I', schemaname, tablename), 'INSERT, UPDATE, DELETE, TRUNCATE')
        """;

    private const string ReadOnlyTransactionsSql =
        """SELECT current_setting('default_transaction_read_only') AS "Value" """;

    /// <summary>
    /// Refuses to start when the database answers and the connected role could change a table or its transactions are not
    /// read-only by default: a copied owner connection string would otherwise silently give the model's server write access.
    /// </summary>
    /// <remarks>
    /// When the database cannot be reached the server still starts and its <c>/health</c> answers 503, as before; the role is
    /// then checked by the database itself on every statement, and by the next start.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The role can write.</exception>
    public static async Task EnsureReadOnlyAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BankingDbContext>();
        if (!await db.Database.CanConnectAsync(cancellationToken))
            return;

        var writable = await db.Database.SqlQueryRaw<int>(WritableTablesSql).SingleAsync(cancellationToken);
        var readOnly = await db.Database.SqlQueryRaw<string>(ReadOnlyTransactionsSql).SingleAsync(cancellationToken);
        if (writable > 0 || readOnly != "on")
            throw new InvalidOperationException(
                $"The MCP server must connect as the read-only role (scripts/db-reader-role.sh). Point {ConnectionStringKey} at it.");
    }
}
