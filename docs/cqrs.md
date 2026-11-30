# CQRS (ARCH-01)

**Command Query Responsibility Segregation:** durumu değiştiren istekler (komut) ile yalnız okuyan istekler (sorgu)
ayrı yollardan geçer. Bu projede ayrım "lite" düzeydedir: iki taraf aynı PostgreSQL'i ve aynı EF modelini kullanır, ama
kod, kayıt (DI) ve test seviyesinde ayrıdır.

## Seviyeler ve bu projenin yeri

| Seviye | Ne demek | Bu projede |
|---|---|---|
| 1. Ayrı sözleşmeler | Komut ve sorgu nesnesi, her birinin tek işleyicisi | Var: 2 komut (PR1), 26 sorgu (PR2'de 24; IOS-14 döküm sayfaları +2) |
| 2. Ayrı kayıt ve yetki | Okuyan program yazma koduna ulaşamaz, veritabanı da yazmasına izin vermez | Var: MCP server'da hiç komut işleyicisi yok; MCP salt okunur `bankingai_reader` rolüyle bağlanır (PR3), testli |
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
src/BankingAI.Hosting/BankingServiceCollectionExtensions.cs   ortak kurulum: 26 sorgu işleyicisi (API + MCP), AddQuery<,,>
```

**Sorgu tarafı (PR2):** 24 sorgu record'u (IOS-14 ile 26: dökümün iki grubunun sayfaları, `RoutineItemsQuery` ve `NonRoutineItemsQuery`; işleyicileri `SpendingBreakdownService`) (`SpendingSummaryQuery`, `TransactionSearchQuery`, `GetAccountQuery`, …), her biri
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
- `tests/BankingAI.Api.Tests/QueryBoundaryTests.cs`: 26 sorgu var ve her birinin tam bir işleyicisi var; hiçbir sınıf hem komut hem
  sorgu işleyicisi değil; hepsi API'de kayıtlı; birden çok sorguya bakan sınıf istek başına tek örnek.
- `tests/BankingAI.McpServer.Tests/QueryBoundaryTests.cs`: 26 sorgu işleyicisinin hepsi MCP'de de kayıtlı.
- `tests/BankingAI.McpServer.Tests/ReadOnlyDatabaseTests.cs` (PR3): MCP'nin kendi bağlantısı tam olarak altı tabloyu okur, hiçbirini
  değiştiremez; işlem salt okunur başlar (`25006`), okuma-yazmaya çevrilse de yazma yetkiden döner (`42501`); şifre özetleri kapalı;
  API'nin (yazabilen) bağlantısıyla MCP açılmaz.

## Veritabanı rolü (PR3)

MCP server API'nin bağlantısını kullanmaz: `BANKINGAI_MCP_CONNECTION_STRING` ile `bankingai_reader` rolüne bağlanır
(`src/BankingAI.McpServer/ReadOnlyDatabase.cs`, `AddBankingCore(ReadOnlyDatabase.ConnectionStringKey)`). Rol
`scripts/db-reader-role.sql` ile kurulur (`scripts/db-reader-role.sh`, iki veritabanında; tekrar çalıştırılabilir):

- **İzin listesi:** `Accounts`, `Customers`, `Transactions`, `TransactionCategories`, `MarketAssets`, `DailyMarketPrices` için yalnız
  `SELECT`. Varsayılan yetki yok: yeni bir tablo betiğe bilerek eklenene kadar kapalıdır (araç testleri kırmızıyla hatırlatır).
  `CustomerCredentials` (şifre özetleri) ve migration geçmişi kapalı.
- **İki katman:** yetkiler (veritabanının zorladığı asıl kural) ve varsayılan salt okunur işlem (oturum kapatabilir; ikinci katman).
- **Açılış denetimi:** veritabanı cevap veriyorsa ve bağlanılan rol bir tabloyu değiştirebiliyorsa ya da işlemleri salt okunur
  başlamıyorsa MCP açılmaz (kopyalanmış sahip bağlantısına karşı). Veritabanı açılışta kapalıysa sunucu açılır, `/health` 503 döner;
  koruma o zaman her sorguda veritabanının kendi yetki kontrolündedir.
- **Rol neden migration değil:** roller veritabanına değil PostgreSQL sunucusuna aittir ve şifre taşır; betiği container'ın yönetici
  rolü (`bankingai`) çalıştırır, uygulamanın rolü (`bankingai_foundation`) rol oluşturamaz.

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

## Durum

ARCH-01 tamam (PR1 komutlar, PR2 sorgular, PR3 veritabanı rolü). İstenirse sonraki adım her sorguyu ayrı sınıfa bölmek
(eski metotlar ve `HandleAsync`'in iki adı kalkar).
