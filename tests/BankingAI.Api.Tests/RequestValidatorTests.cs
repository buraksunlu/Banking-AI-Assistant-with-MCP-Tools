using BankingAI.Api.Controllers;
using BankingAI.Api.Errors;
using BankingAI.Api.Validation;
using BankingAI.Data.Enums;
using FluentValidation;
using Xunit;

namespace BankingAI.Api.Tests;

// API-18. The request bodies are checked by FluentValidation validators; each case names every error the client gets,
// keyed by its JSON field name, in the API's Turkish. Within a field the first failing rule stops the others (a missing
// currency is only "Zorunlu alan."); across fields every error is reported at once (K5-A). No database.
public sealed class RequestValidatorTests
{
    private static Dictionary<string, string[]> Errors<T>(IValidator<T> validator, T request) =>
        validator.Validate(request).Errors
            .GroupBy(error => ApiValidation.FieldName(error.PropertyName))
            .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).ToArray());

    private static Dictionary<string, string[]> One(string field, string message) => new() { [field] = [message] };

    public static TheoryData<string?, string?, Dictionary<string, string[]>> Accounts => new()
    {
        { "Tatil", "EUR", new() },
        { "Sterlin", "GBP", new() },
        { "Tatil", "try", One("currencyCode", "TRY, USD, EUR veya GBP olmalı.") }, // no silent correction
        { "Tatil", "JPY", One("currencyCode", "TRY, USD, EUR veya GBP olmalı.") },
        { "Tatil", "", One("currencyCode", "Zorunlu alan.") },
        { "Tatil", null, One("currencyCode", "Zorunlu alan.") },
        { "", "TRY", One("accountName", "Zorunlu alan.") },
        { "   ", "TRY", One("accountName", "Zorunlu alan.") },
        { null, "TRY", One("accountName", "Zorunlu alan.") },
        { new string('a', 100), "TRY", new() },
        { new string('a', 101), "TRY", One("accountName", "En fazla 100 Unicode karakter kullanılabilir.") },
        { "Tatil\u0000", "TRY", One("accountName", "Geçerli Unicode metin olmalı; NUL içeremez.") },
        { "", "", new() { ["accountName"] = ["Zorunlu alan."], ["currencyCode"] = ["Zorunlu alan."] } },
    };

    [Theory]
    [MemberData(nameof(Accounts))]
    public void Account_request(string? name, string? currency, Dictionary<string, string[]> expected)
    {
        var request = new CreateAccountRequest { AccountName = name!, CurrencyCode = currency! };

        Assert.Equal(expected, Errors(new CreateAccountRequestValidator(), request));
    }

    public static TheoryData<TransactionKind?, string?, string, string?, Dictionary<string, string[]>> Transactions => new()
    {
        { TransactionKind.Purchase, "210.00", "POS 4412 STARBUCKS KADIKOY", "Starbucks", new() },
        { TransactionKind.Salary, "45000", "Maaş ödemesi", null, new() },
        { TransactionKind.Transfer, "10", "x", null, One("kind", "Purchase veya Salary olmalı.") },
        { TransactionKind.OpeningFunding, "10", "x", null, One("kind", "Purchase veya Salary olmalı.") },
        { null, "10", "x", null, One("kind", "Zorunlu alan.") },
        { TransactionKind.Purchase, null, "x", null, One("amount", "Zorunlu alan.") },
        { TransactionKind.Purchase, "0", "x", null, One("amount", "Tutar 0.01 ile parasal üst sınır arasında olmalı.") },
        { TransactionKind.Purchase, "12.345", "x", null, One("amount", "En fazla iki anlamlı ondalık basamak kullanılabilir.") },
        { TransactionKind.Purchase, "10", "   ", null, One("description", "Zorunlu alan.") },
        { TransactionKind.Purchase, "10", new string('d', 501), null, One("description", "En fazla 500 Unicode karakter kullanılabilir.") },
        { TransactionKind.Purchase, "10", "x", "", One("merchant", "Metin null, boş veya yalnızca whitespace olamaz.") },
        { TransactionKind.Salary, "10", "x", "Starbucks", One("merchant", "Maaş işleminde mağaza adı olmaz.") },
        // Every field's error at once (K5-A); before API-18 the description's length waited for the kind.
        { null, "10", new string('d', 501), null,
          new() { ["kind"] = ["Zorunlu alan."], ["description"] = ["En fazla 500 Unicode karakter kullanılabilir."] } },
    };

    [Theory]
    [MemberData(nameof(Transactions))]
    public void Transaction_request(TransactionKind? kind, string? amount, string description, string? merchant,
        Dictionary<string, string[]> expected)
    {
        var request = new CreateTransactionRequest
        {
            Kind = kind, Amount = amount is null ? null : decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture),
            Description = description, Merchant = merchant
        };

        Assert.Equal(expected, Errors(new CreateTransactionRequestValidator(), request));
    }

    [Fact]
    public void Login_request_needs_both_fields()
    {
        Assert.Equal(new Dictionary<string, string[]> { ["username"] = ["Zorunlu alan."], ["password"] = ["Zorunlu alan."] },
            Errors(new LoginRequestValidator(), new LoginRequest("", " ")));
        Assert.Empty(Errors(new LoginRequestValidator(), new LoginRequest("ada", "secret")));
    }

    [Theory]
    [InlineData("Bu ay ne harcadım?", null)]
    [InlineData("", "Zorunlu alan.")]
    [InlineData("Bu ay\u0000", "Geçerli Unicode metin olmalı; NUL içeremez.")]
    public void Assistant_message_request(string message, string? error)
    {
        var expected = error is null ? new Dictionary<string, string[]>() : One("message", error);

        Assert.Equal(expected, Errors(new AssistantMessageRequestValidator(), new AssistantMessageRequest { Message = message }));
    }

    [Fact]
    public void Assistant_message_may_have_500_characters_but_not_501()
    {
        var validator = new AssistantMessageRequestValidator();

        Assert.True(validator.Validate(new AssistantMessageRequest { Message = new string('m', 500) }).IsValid);
        Assert.Equal(One("message", "En fazla 500 Unicode karakter kullanılabilir."),
            Errors(validator, new AssistantMessageRequest { Message = new string('m', 501) }));
    }
}
