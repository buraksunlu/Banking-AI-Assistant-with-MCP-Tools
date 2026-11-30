# CQRS (ARCH-01)

**Command Query Responsibility Segregation:** durumu değiştiren istekler (komut) ile yalnız okuyan istekler (sorgu)
ayrı yollardan geçer. Bu projede ayrım "lite" düzeydedir: iki taraf aynı PostgreSQL'i ve aynı EF modelini kullanır, ama
kod, kayıt (DI) ve test seviyesinde ayrıdır.

## Seviyeler ve bu projenin yeri

| Seviye | Ne demek | Bu projede |
|---|---|---|
| 1. Ayrı sözleşmeler | Komut nesnesi + tek işleyici; sorgular ayrı servisler | Var (PR1 komutlar; PR2 sorgu sözleşmesi sırada) |
| 2. Ayrı kayıt | Okuyan program yazma koduna ulaşamaz | Var: MCP server'da hiç komut işleyicisi yok, testli |
| 3. Ayrı okuma modeli | Önceden hesaplanmış tablolar/görünümler | Yok (bilinçli) |
| 4. Ayrı veritabanı + olaylar | Yazma olay yayar, okuma tarafı sonradan güncellenir | Yok (bilinçli) |

**Neden 3 ve 4 yok:** veri küçük ve sorgular zaten hızlı; daha önemlisi bankacılıkta bakiye ve harcama yazıldığı anda
doğru görünmeli. Ayrı okuma modeli "eventual consistency" (bir süre eski veri) getirir ve iki doğruluk kaynağı yaratır
(testlerdeki elle hesaplanmış rakamlarla birlikte). Event sourcing sunumdaki "bilerek yok" şeridinde.

## Kodda nerede

```text
src/BankingAI.Application/
├── Cqrs/ICommand.cs, ICommandHandler.cs        sözleşmeler
├── Accounts/Commands/OpenAccount.cs            OpenAccountCommand + OpenAccountHandler      (POST /api/accounts)
└── Transactions/Commands/AddTransaction.cs     AddTransactionCommand + AddTransactionHandler (POST /api/accounts/{id}/transactions)

src/BankingAI.Api/Program.cs                    komut işleyicilerinin TEK kayıt yeri
src/BankingAI.Hosting/BankingServiceCollectionExtensions.cs   ortak kurulum: yalnız okuma servisleri (API + MCP)
```

Sorgu tarafı: `Application/Analytics`, `Application/Investment` ve `AccountReadService`; isteği taşıyan `*Query`
record'ları (`SpendingQuery`, `TransactionSearchQuery`, …) zaten var.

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

Controller yalnız HTTP'yi çevirir; iş kuralları işleyicide. MCP araçları aynı okuma servislerini controller'sız çağırır,
yani mantık controller'a bağlı değildir.

## Ayrımı koruyan testler

- `tests/BankingAI.Api.Tests/CommandBoundaryTests.cs`: Application'daki komut işleyicileri yazılı listeyle aynı (yeni komut bu
  listeye bilerek eklenmeden test kırmızı), her komutun tek işleyicisi var, hepsi API'de kayıtlı.
- `tests/BankingAI.McpServer.Tests/CommandBoundaryTests.cs`: MCP server'ın DI kabında hiçbir komut işleyicisi yok (model bu
  server'ı sürdüğü için yazma yolu fiziksel olarak kapalı).

## Kararlar

- **Dağıtıcı (mediator) yok:** controller `ICommandHandler<AddTransactionCommand, TransactionWriteResult>`'ı doğrudan alır.
  Hangi kodun çalıştığı okurken görünür, derleme zamanında denetlenir. MediatR eklenmedi (yeni bağımlılık ve lisans sorusu,
  okuyandan işleyiciyi gizler).
- **Komut her şeyi taşır:** müşteri kimliği (token'dan), alanlar ve idempotency anahtarı tek nesnede; işleyici başka yerden
  değer okumaz (saat hariç: iş saati `BusinessClock`'tan).
- **İş mantığı aynen taşındı:** HTTP sözleşmesi bayt bayt aynı (`OpenApiContractTests`), beklenen test değerleri değişmedi.

## Yeni komut eklemek

1. `Application/<Özellik>/Commands/<Ad>.cs`: `<Ad>Command : ICommand<TResult>` + `<Ad>Handler : ICommandHandler<…>`.
2. `Program.cs`'te kaydet (Hosting'e **değil**).
3. `CommandBoundaryTests.KnownHandlers` listesine ekle.
4. Controller komutu kurup işleyiciye verir; müşteri yalnız `User.GetCustomerId()`'den.

## Sırada

- PR2: `IQuery<T>` / `IQueryHandler<,>`; okuma servisleri işleyici arayüzünü uygular, controller ve MCP araçları arayüze bağlanır.
- PR3: MCP server için yalnız `SELECT` yetkili PostgreSQL rolü (ayrımı veritabanı yetkisine indirir; SEC-04 kanıtı).
