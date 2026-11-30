using BankingAI.Application.Analytics;
using BankingAI.Application.Investment;
using BankingAI.Data;
using BankingAI.Data.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static BankingAI.Application.Tests.DemoData;

namespace BankingAI.Application.Tests;

// IOS-14: the breakdown's rows come a page at a time. Selin's October 2025 (Europe/Istanbul) on the fixed demo data is the busiest
// month of the data set: 61 purchases, 7.063,99 TL, all lira on her personal account (counted with SQL for the plan). The groups'
// split is the existing classifier's (its own tests pin it); here every purchase must come exactly once, in order, over the pages,
// and the figures must stay the whole group's.
public sealed class SpendingBreakdownPagingTests
{
    private static readonly DateOnly October1 = new(2025, 10, 1);
    private static readonly DateOnly October31 = new(2025, 10, 31);

    private static BankingDbContext Db()
    {
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BANKINGAI_CONNECTION_STRING")),
            "PostgreSQL testi için önce .env ortam değişkenlerini yükleyin.");
        return new BankingDbContext();
    }

    private static SpendingBreakdownService Service(BankingDbContext db) =>
        new(db, new PeriodResolver(new FixedTimeProvider(DemoNowUtc)), new MarketPriceReader(db));

    private static SpendingBreakdownQuery October(Guid customer) => new(customer, PeriodKind.Custom, October1, October31);

    private static async Task<CurrencyBreakdown> SelinsOctoberAsync(BankingDbContext db) =>
        Assert.Single((await Service(db).GetAsync(October(Selin))).Currencies);

    // Follows a group's cursors to the end; every page has at most a page of rows. The month has 61 purchases, so more than four
    // pages after the first means a cursor that does not move (it would otherwise loop for ever).
    private static async Task<List<TransactionItem>> RestAsync<TItem>(
        string? cursor, Func<string, Task<BreakdownPage<TItem>>> page, Func<TItem, TransactionItem> transaction)
    {
        var rows = new List<TransactionItem>();
        for (var pages = 0; cursor is not null; pages++)
        {
            Assert.True(pages < 4, "Sayfa imleci ilerlemiyor.");
            var next = await page(cursor);
            Assert.InRange(next.Items.Count, 1, SpendingBreakdownRules.PageSize);
            rows.AddRange(next.Items.Select(transaction));
            cursor = next.NextCursor;
        }
        return rows;
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task The_first_page_holds_twenty_rows_of_a_group_and_the_figures_of_all()
    {
        await using var db = Db();
        var lira = await SelinsOctoberAsync(db);

        Assert.Equal(61, lira.Routine.Count + lira.NonRoutine.Count);
        Assert.Equal(7063.99m, lira.Routine.Total + lira.NonRoutine.Total);
        Assert.Equal(Math.Min(20, lira.Routine.Count), lira.Routine.Items.Count);
        Assert.Equal(Math.Min(20, lira.NonRoutine.Count), lira.NonRoutine.Items.Count);
        Assert.Equal(lira.Routine.Count > 20, lira.Routine.NextCursor is not null);
        Assert.Equal(lira.NonRoutine.Count > 20, lira.NonRoutine.NextCursor is not null);
        // The month is big enough that at least one group pages; otherwise this test proves nothing.
        Assert.True(lira.Routine.NextCursor is not null || lira.NonRoutine.NextCursor is not null);
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task Following_the_cursors_lists_every_purchase_once_newest_first()
    {
        await using var db = Db();
        var service = Service(db);
        var lira = await SelinsOctoberAsync(db);

        var routine = lira.Routine.Items.Select(i => i.Transaction).Concat(await RestAsync(lira.Routine.NextCursor,
            c => service.RoutineItemsAsync(new RoutineItemsQuery(October(Selin), "TRY", c)), i => i.Transaction)).ToList();
        var nonRoutine = lira.NonRoutine.Items.Select(i => i.Transaction).Concat(await RestAsync(lira.NonRoutine.NextCursor,
            c => service.NonRoutineItemsAsync(new NonRoutineItemsQuery(October(Selin), "TRY", c)), i => i.Transaction)).ToList();

        Assert.Equal((lira.Routine.Count, lira.Routine.Total), (routine.Count, routine.Sum(i => i.Amount)));
        Assert.Equal((lira.NonRoutine.Count, lira.NonRoutine.Total), (nonRoutine.Count, nonRoutine.Sum(i => i.Amount)));
        foreach (var group in new[] { routine, nonRoutine })
        {
            Assert.Equal(group.Count, group.Select(i => i.Id).Distinct().Count());
            Assert.Equal(group.OrderByDescending(i => i.OccurredAtUtc).Select(i => i.OccurredAtUtc), group.Select(i => i.OccurredAtUtc));
        }

        // Independently of the service: the month's purchases straight from the table.
        var start = new DateTimeOffset(2025, 9, 30, 21, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2025, 10, 31, 21, 0, 0, TimeSpan.Zero);
        var expected = await db.Transactions.AsNoTracking()
            .Where(t => t.Kind == TransactionKind.Purchase && t.OccurredAt >= start && t.OccurredAt < end
                        && db.Accounts.Any(a => a.Id == t.AccountId && a.CustomerId == Selin))
            .Select(t => t.Id).ToListAsync();
        Assert.Equal(61, expected.Count);
        Assert.Equal(expected.Order(), routine.Concat(nonRoutine).Select(i => i.Id).Order());
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task A_page_carries_the_rows_reasons_like_the_first_one()
    {
        await using var db = Db();
        var service = Service(db);
        var lira = await SelinsOctoberAsync(db);
        var (cursor, isRoutine) = lira.Routine.NextCursor is { } r ? (r, true) : (lira.NonRoutine.NextCursor!, false);

        if (isRoutine)
            Assert.All((await service.RoutineItemsAsync(new RoutineItemsQuery(October(Selin), "TRY", cursor))).Items,
                i => Assert.True(Enum.IsDefined(i.Reason)));
        else
            Assert.NotEmpty((await service.NonRoutineItemsAsync(new NonRoutineItemsQuery(October(Selin), "TRY", cursor))).Items);
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task Without_a_cursor_a_page_is_the_first_page_again()
    {
        await using var db = Db();
        var service = Service(db);
        var lira = await SelinsOctoberAsync(db);

        var first = await service.NonRoutineItemsAsync(new NonRoutineItemsQuery(October(Selin), "TRY", null));

        Assert.Equal(lira.NonRoutine.Items.Select(i => i.Transaction.Id), first.Items.Select(i => i.Transaction.Id));
        Assert.Equal(lira.NonRoutine.NextCursor, first.NextCursor);
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task A_small_month_has_no_cursor()
    {
        await using var db = Db();
        var lira = Assert.Single((await Service(db).GetAsync(new SpendingBreakdownQuery(Murat, PeriodKind.LastMonth))).Currencies);

        Assert.Equal((18, 2), (lira.Routine.Items.Count, lira.NonRoutine.Items.Count));
        Assert.Equal((null, null), (lira.Routine.NextCursor, lira.NonRoutine.NextCursor));
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task A_currency_without_purchases_is_an_empty_last_page()
    {
        await using var db = Db();

        var page = await Service(db).RoutineItemsAsync(new RoutineItemsQuery(October(Selin), "USD", null));

        Assert.Equal((0, (string?)null), (page.Items.Count, page.NextCursor));
    }

    [Theory]
    [Trait("Category", "PostgreSQL")]
    [InlineData("XYZ", null, "CurrencyCode")]
    [InlineData("TRY", "not-a-cursor", "Cursor")]
    public async Task A_wrong_currency_or_cursor_is_refused_on_its_field(string currency, string? cursor, string field)
    {
        await using var db = Db();

        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            Service(db).RoutineItemsAsync(new RoutineItemsQuery(October(Selin), currency, cursor)));

        Assert.Equal(field, error.ParamName);
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task A_period_too_long_to_break_down_has_no_pages()
    {
        await using var db = Db();

        var error = await Assert.ThrowsAsync<ArgumentException>(() => Service(db).NonRoutineItemsAsync(
            new NonRoutineItemsQuery(new SpendingBreakdownQuery(Selin, PeriodKind.Custom, October1, new DateOnly(2025, 11, 30)), "TRY", null)));

        Assert.Equal("Period", error.ParamName);
    }

    // The pages continue past equal moments in the list's own order, which PostgreSQL sets by comparing uuids byte by byte; the
    // service compares them with Guid.CompareTo, so the two must agree wherever two ids differ (first, middle and last fields).
    [Theory]
    [Trait("Category", "PostgreSQL")]
    [InlineData("01000000-0000-0000-0000-000000000002", "02000000-0000-0000-0000-000000000001")]
    [InlineData("00000001-0000-0000-0000-000000000000", "00000100-0000-0000-0000-000000000000")]
    [InlineData("00000000-0001-0000-0000-000000000000", "00000000-0100-0000-0000-000000000000")]
    [InlineData("00000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000100")]
    [InlineData("00000000-0000-0000-0000-0000000000ff", "00000000-0000-0000-0001-000000000000")]
    public async Task Equal_moments_continue_in_postgresqls_uuid_order(string first, string second)
    {
        var (a, b) = (Guid.Parse(first), Guid.Parse(second));
        await using var db = Db();

        var postgresSaysFirstIsLower = await db.Database.SqlQuery<bool>($"SELECT {a} < {b} AS \"Value\"").SingleAsync();

        Assert.True(postgresSaysFirstIsLower);
        Assert.True(a.CompareTo(b) < 0);
    }
}
