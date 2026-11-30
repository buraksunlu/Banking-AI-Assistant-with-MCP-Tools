# CQRS (ARCH-01)

**Command Query Responsibility Segregation:** durumu değiştiren istekler (komut) ile yalnız okuyan istekler (sorgu)
ayrı yollardan geçer. Bu projede ayrım "lite" düzeydedir: iki taraf aynı PostgreSQL'i ve aynı EF modelini kullanır, ama
kod, kayıt (DI) ve test seviyesinde ayrıdır.

## Seviyeler ve bu projenin yeri

| Seviye | Ne demek | Bu projede |
|---|---|---|
| 1. Ayrı sözleşmeler | Komut ve sorgu nesnesi, her birinin tek işleyicisi | Var: 2 komut (PR1), 24 sorgu (PR2) |
| 2. Ayrı kayıt | Okuyan program yazma koduna ulaşamaz | Var: MCP server'da hiç komut işleyicisi yok, testli |
| 3. Ayrı okuma modeli | Önceden hesaplanmış tablolar/görünümler | Yok (bilinçli) |
| 4. Ayrı veritabanı + olaylar | Yazma olay yayar, okuma tarafı sonradan güncellenir | Yok (bilinçli) |

**Neden 3 ve 4 yok:** veri küçük ve sorgular zaten hızlı; daha önemlisi bankacılıkta bakiye ve harcama yazıldığı anda
doğru görünmeli. Ayrı okuma modeli "eventual consistency" (bir süre eski veri) getirir ve iki doğruluk kaynağı yaratır
(testlerdeki elle hesaplanmış rakamlarla birlikte). Event sourcing sunumdaki "bilerek yok" şeridinde.

## Kodda nerede

```text
src/BankingAI.Application/
├── Cqrs/ICommand.cs, ICommandHandler.cs        komut sözleşmeleri
├── Cqrs/IQuery.cs, IQueryHandler.cs            sorgu sözleşmeleri
├── Accounts/Commands/OpenAccount.cs            OpenAccountCommand + OpenAccountHandler      (POST /api/accounts)
└── Transactions/Commands/AddTransaction.cs     AddTransactionCommand + AddTransactionHandler (POST /api/accounts/{id}/transactions)

src/BankingAI.Api/Program.cs                    komut işleyicilerinin TEK kayıt yeri
src/BankingAI.Hosting/BankingServiceCollectionExtensions.cs   ortak kurulum: 24 sorgu işleyicisi (API + MCP), AddQuery<,,>
```

**Sorgu tarafı (PR2):** 24 sorgu record'u (`SpendingSummaryQuery`, `TransactionSearchQuery`, `GetAccountQuery`, …), her biri
`IQuery<TResult>`. Ortak dönem/hesap kapsamı `SpendingQuery` silinmedi; altı harcama sorgusunun içinde `Scope` olarak durur
(`new SpendingSummaryQuery(Spending(period, from, to, accountId))`). İşleyiciler mevcut 16 servis sınıfıdır: her biri
`IQueryHandler<,>`'ı açık (explicit) uygular ve eski metoduna tek satırla yönlendirir; bir sınıf birden çok sorguya bakabilir
(`MerchantSpendingService` dört). Eski metotlar durur, çünkü Application testleri ve birbirinin üstüne kurulan servisler
(bütçe → özet) onları kullanır. Sorgu sayılmayan iç parçalar: `MarketPriceReader`, `CustomerScope`, `PurchaseScope`,
`CustomerCheck` (sohbet kapısının ön kontrolü).

## Bir komutun yolu

```text
POST /api/accounts/{accountId}/transactions
  → ASP.NET: JSON ve biçim kuralları (hatalıysa 400, controller çalışmaz)
  → TransactionsController: müşteri token'dan (User.GetCustomerId()), AddTransactionCommand kurulur
  → AddTransactionHandler.HandleAsync: tür → yön, idempotency anahtarı, hesap sahipliği, iş saati,
                                       kayıt + bakiye tek DB işleminde (TransactionWriter)
  → controller: 201 + Location (+ Idempotent-Replayed)
  hata → ApiExceptionHandler (404 / 409 / 400), controller'da try/catch yok
```

Controller yalnız HTTP'yi çevirir; iş kuralları işleyicide. MCP araçları aynı sorgu işleyicilerini controller'sız çağırır,
yani mantık controller'a bağlı değildir.

## Bir sorgunun yolu

```text
GET /api/analytics/spending-summary?period=ThisMonth
  → AnalyticsController.SpendingSummaryAsync(..., [FromServices] IQueryHandler<SpendingSummaryQuery, SpendingSummary> handler)
  → new SpendingSummaryQuery(Spending(...))      müşteri token'dan, dönem query string'den
  → SpendingSummaryService (IQueryHandler)       yalnız okur
MCP get_spending_summary → SpendingTools (işleyici kurucudan) → aynı işleyici
```

Her action yalnız kendi işleyicisini alır; imzası hangi sorguyu çalıştırdığını söyler. MCP araçlarında işleyici kurucudan gelir
(SDK metot parametresindeki servisi ara sıra modelin dolduracağı argüman sanıyordu).

## Ayrımı koruyan testler

- `tests/BankingAI.Api.Tests/CommandBoundaryTests.cs`: Application'daki komut işleyicileri yazılı listeyle aynı (yeni komut bu
  listeye bilerek eklenmeden test kırmızı), her komutun tek işleyicisi var, hepsi API'de kayıtlı.
- `tests/BankingAI.McpServer.Tests/CommandBoundaryTests.cs`: MCP server'ın DI kabında hiçbir komut işleyicisi yok (model bu
  server'ı sürdüğü için yazma yolu fiziksel olarak kapalı).
- `tests/BankingAI.Api.Tests/QueryBoundaryTests.cs`: 24 sorgu var ve her birinin tam bir işleyicisi var; hiçbir sınıf hem komut hem
  sorgu işleyicisi değil; hepsi API'de kayıtlı; birden çok sorguya bakan sınıf istek başına tek örnek.
- `tests/BankingAI.McpServer.Tests/QueryBoundaryTests.cs`: 24 sorgu işleyicisinin hepsi MCP'de de kayıtlı.

## Kararlar

- **Dağıtıcı (mediator) yok:** controller `ICommandHandler<AddTransactionCommand, TransactionWriteResult>`'ı doğrudan alır.
  Hangi kodun çalıştığı okurken görünür, derleme zamanında denetlenir. MediatR eklenmedi (yeni bağımlılık ve lisans sorusu,
  okuyandan işleyiciyi gizler).
- **Komut her şeyi taşır:** müşteri kimliği (token'dan), alanlar ve idempotency anahtarı tek nesnede; işleyici başka yerden
  değer okumaz (saat hariç: iş saati `BusinessClock`'tan).
- **İş mantığı aynen taşındı:** HTTP sözleşmesi bayt bayt aynı (`OpenApiContractTests`), beklenen test değerleri değişmedi.

## Yeni sorgu eklemek

1. Servisin yanına `<Ad>Query : IQuery<TResult>` record'u; servis `IQueryHandler<<Ad>Query, TResult>`'u uygular.
2. `AddBankingCore`'a `services.AddQuery<<Ad>Query, TResult, <Servis>>();` (API ve MCP birlikte alır).
3. `QueryBoundaryTests.QueryCount`'u bir artır.
4. Controller action'ı `[FromServices] IQueryHandler<…> handler` alır; MCP aracı kurucudan.

## Yeni komut eklemek

1. `Application/<Özellik>/Commands/<Ad>.cs`: `<Ad>Command : ICommand<TResult>` + `<Ad>Handler : ICommandHandler<…>`.
2. `Program.cs`'te kaydet (Hosting'e **değil**).
3. `CommandBoundaryTests.KnownHandlers` listesine ekle.
4. Controller komutu kurup işleyiciye verir; müşteri yalnız `User.GetCustomerId()`'den.

## Sırada

- PR3: MCP server için yalnız `SELECT` yetkili PostgreSQL rolü (ayrımı veritabanı yetkisine indirir; SEC-04 kanıtı).
