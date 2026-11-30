-- ARCH-01 PR3 (SEC-04): the MCP server's database role. The model drives that server, so its role may log in and read six
-- tables and nothing else: no write on any table, no password hashes, no migration history, and its transactions start
-- read-only. Run only through scripts/db-reader-role.sh (as the container's admin role, once per database); safe to repeat.

DO $$
BEGIN
  IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'bankingai_reader') THEN
    CREATE ROLE bankingai_reader LOGIN;
  END IF;
END $$;

ALTER ROLE bankingai_reader LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS;
-- psql reads the password from the environment, so it never appears in this file, in a command line or in the output.
\getenv reader_password BANKINGAI_READER_PASSWORD
ALTER ROLE bankingai_reader PASSWORD :'reader_password';
-- A second layer only: a session may switch this off, the grants below are what the database enforces.
ALTER ROLE bankingai_reader SET default_transaction_read_only = on;

-- Start from nothing in this database, then allow the list. A new table stays closed until it is added here on purpose.
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM bankingai_reader;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM bankingai_reader;
GRANT CONNECT ON DATABASE :"DBNAME" TO bankingai_reader;
GRANT USAGE ON SCHEMA public TO bankingai_reader;
GRANT SELECT ON "Accounts", "Customers", "Transactions", "TransactionCategories", "MarketAssets", "DailyMarketPrices"
  TO bankingai_reader;
