# Pliki kodu w solucji

Lista plików `.cs` solucji `PharmacyTracker.slnx`, pogrupowana według projektów, z krótkim opisem zawartości. Pominięte są pliki generowane w katalogach `obj/` i `bin/`. Podział na projekty i zależności między nimi opisuje [`Implementation.md`](Implementation.md) (sekcja „Struktura kodu i CQRS”).

## BuildingBlocks

### `src/BuildingBlocks/PharmacyReservation.SharedKernel`

Typy bez zależności, współdzielone przez wszystkie projekty.

| Plik | Zawartość |
|---|---|
| `Cqrs/Abstractions.cs` | Interfejsy CQRS: `ICommand<T>`, `IQuery<T>`, `ICommandHandler<,>`, `IQueryHandler<,>` oraz typ `Unit`. |
| `Cqrs/Result.cs` | `Result<T>`, `Error` i `ErrorType` — oczekiwane błędy biznesowe i walidacyjne zwracane zamiast wyjątków. |
| `Domain/Address.cs` | Value object `Address` (ulica, numer, kod pocztowy, miasto, kraj). |
| `Integrations/TransientIntegrationException.cs` | Wyjątek oznaczający przejściowy błąd systemu zewnętrznego (timeout, błąd sieci), który można ponowić. |

### `src/BuildingBlocks/PharmacyReservation.BuildingBlocks`

Infrastruktura techniczna wspólna dla modułów.

| Plik | Zawartość |
|---|---|
| `BuildingBlocksServiceCollectionExtensions.cs` | `AddBuildingBlocks`: rejestracja `TimeProvider` i `IntegrationOptions`. |
| `Cqrs/CqrsServiceCollectionExtensions.cs` | `AddCqrsHandlers`: rejestracja handlerów z assembly modułu i opakowanie handlerów komend dekoratorem. |
| `Cqrs/LoggingCommandHandlerDecorator.cs` | Dekorator logujący czas wykonania i wynik każdej komendy. |
| `Http/ResultHttpExtensions.cs` | `ToProblem()`: mapowanie `Error` na odpowiedź ProblemDetails z kodem HTTP (400, 404, 409, 422, 401, 503). |
| `Integrations/IntegrationCall.cs` | `IntegrationOptions` (timeout) i `IntegrationCall.WithTimeoutAsync` — wywołanie zewnętrznego API z timeoutem, zamieniające timeout i błędy sieci na `TransientIntegrationException`. |
| `Messaging/ProcessableMessage.cs` | `ProcessingStatus` i klasa bazowa wpisów Inbox/Outbox: blokada, licznik prób, harmonogram ponowień z exponential backoff, oznaczanie jako `Processed` / `Failed`. |
| `Messaging/Messages.cs` | Encje `OutboxMessage` (z `ReadPayload<T>()`) i `WebhookInboxMessage`. |
| `Messaging/MessagingConfigurations.cs` | Konfiguracje EF Core tabel Inbox/Outbox (schemat `messaging`, indeks unikalny `Source` + `ExternalEventId`) oraz akcesory `OutboxMessages()` i `WebhookInbox()`. |
| `Messaging/MessageProcessor.cs` | `MessagingOptions`, interfejs `IMessageHandler` oraz procesory `InboxProcessor` i `OutboxProcessor` — usługi w tle pobierające wpisy z `UPDLOCK, READPAST` i przekazujące je handlerom według klucza. |
| `Messaging/MessagingServiceCollectionExtensions.cs` | `AddMessageProcessors` (używane przez Workera) oraz `AddInboxHandler` / `AddOutboxHandler` do rejestracji handlerów przez moduły. |
| `Persistence/PersistenceExtensions.cs` | `IDataSeeder`, rozpoznawanie naruszenia ograniczenia unikalności (`IsUniqueConstraintViolation`) i mapowanie `Address` w EF Core (`MapAddress`). |

## Moduł Orders

### `src/Modules/Orders/PharmacyReservation.Modules.Orders.Domain`

| Plik | Zawartość |
|---|---|
| `Order.cs` | Agregat `Order` z maszyną stanów (tabela dozwolonych przejść, historia statusów, `Version`), `OrderStatus`, `OrderLine` i `InvalidOrderStatusTransitionException`. |
| `OrderItem.cs` | Pozycja zamówienia (`OrderItem`, snapshot ceny) oraz wpis historii statusów (`OrderStatusHistory`, z `TraceId`). |
| `OrderPersonalData.cs` | Dane osobowe jako value objects: `OrderPersonalData`, `CustomerDetails`, `DeliveryDetails`, `InvoiceDetails`, `InvoiceType`. |

### `src/Modules/Orders/PharmacyReservation.Modules.Orders.Contracts`

| Plik | Zawartość |
|---|---|
| `IOrderPaymentEvents.cs` | Kontrakt, przez który moduł Payments informuje moduł Orders o udanej płatności. |

### `src/Modules/Orders/PharmacyReservation.Modules.Orders`

| Plik | Zawartość |
|---|---|
| `OrdersModule.cs` | `AddOrdersModule` (opcje, walidacja, handlery, handler Outbox) i `MapOrdersEndpoints`; `DeliveryPricingOptions` (koszt dostawy). |
| `TrackingTokenService.cs` | `TrackingTokenOptions` i `TrackingTokenService` — token śledzenia jako HMAC, skrót SHA-256, porównanie w stałym czasie, sprawdzenie dostępu (`GrantsAccess`). |
| `OrderPaymentEvents.cs` | Implementacja `IOrderPaymentEvents`: oznacza zamówienie jako `Paid` i zapisuje wiadomość Outbox `SubmitOrder` (bez zapisu do bazy — zapisuje wywołujący). |
| `Features/PlaceOrder/PlaceOrderCommand.cs` | Komenda `PlaceOrderCommand` (z `ComputeRequestHash`), `PlaceOrderLine` i wynik `PlaceOrderResult`. |
| `Features/PlaceOrder/PlaceOrderHandler.cs` | Handler składania zamówienia: idempotencja, porównanie skrótu żądania, snapshot cen, rezerwacja, wznowienie płatności. |
| `Features/PlaceOrder/PlaceOrderEndpoint.cs` | Endpoint `POST /orders` (nagłówek `Idempotency-Key`, kody 201/200/202/422) oraz modele żądania i odpowiedzi z adnotacjami walidacji. |
| `Features/GetOrder/GetOrder.cs` | Zapytanie `GET /orders/{id}`: projekcja `AsNoTracking` do DTO, wymaga nagłówka `X-Tracking-Token`. |
| `Features/RetryPayment/RetryPayment.cs` | Komenda, handler i endpoint `POST /orders/{id}/payments` — nowa próba płatności dla zamówienia w `PendingPayment`. |
| `Features/SubmitOrderToPharmacy/SubmitOrderToPharmacy.cs` | Wiadomość Outbox `SubmitOrder` i jej handler: przekazanie opłaconego zamówienia do apteki, `Order = SubmittedToPharmacy`. |
| `Infrastructure/OrderConfigurations.cs` | Konfiguracje EF Core tabel modułu (schemat `orders`, token współbieżności `Version`, tabela `OrderPersonalData`) i akcesor `Orders()`. |

## Moduł Payments

### `src/Modules/Payments/PharmacyReservation.Modules.Payments.Domain`

| Plik | Zawartość |
|---|---|
| `Payment.cs` | Encja `Payment` (płatność lub zwrot, klucz idempotencji, przejścia `Pending → Succeeded / Failed`) oraz `PaymentType` i `PaymentStatus`. |

### `src/Modules/Payments/PharmacyReservation.Modules.Payments.Contracts`

| Plik | Zawartość |
|---|---|
| `IPaymentService.cs` | Kontrakt `IPaymentService` (`ResumeAsync`, `RetryAsync`), `PaymentInitiationOutcome` i `PaymentInitiationResult`. |

### `src/Modules/Payments/PharmacyReservation.Modules.Payments`

| Plik | Zawartość |
|---|---|
| `PaymentsModule.cs` | `AddPaymentsModule` (opcje, klient operatora, handler Inbox), `MapPaymentsEndpoints` (webhook) i `MapPaymentsDevEndpoints` (symulacja operatora w Development). |
| `PaymentService.cs` | Implementacja `IPaymentService`: zapis płatności przed wywołaniem operatora, wznowienie płatności `Pending`, nowa próba tylko przez `RetryAsync`. |
| `Integration/PaymentProvider.cs` | Adapter operatora: `IPaymentClient`, `PaymentsOptions`, modele żądań i webhooka, `WebhookSignature` (HMAC-SHA256) oraz `FakePaymentClient` w pamięci. |
| `Features/ReceivePaymentWebhook/ReceivePaymentWebhook.cs` | Komenda i handler: weryfikacja podpisu i zapis webhooka w `WebhookInbox` (duplikaty ignorowane). |
| `Features/ReceivePaymentWebhook/ReceivePaymentWebhookEndpoints.cs` | Endpoint `POST /webhooks/payments` i endpoint deweloperski `POST /dev/payments/{id}/complete`. |
| `Features/ProcessPaymentWebhook/ProcessPaymentWebhook.cs` | Handler Inbox uruchamiany przez Workera: weryfikacja identyfikatorów, kwoty i waluty, zapis płatności, zamówienia i Outbox w jednej transakcji. |
| `Infrastructure/PaymentConfiguration.cs` | Konfiguracja EF Core tabeli `Payments` (schemat `payments`, filtrowany indeks unikalny — jedna płatność `Pending` na zamówienie) i akcesor `Payments()`. |

## Moduł Pharmacies

### `src/Modules/Pharmacies/PharmacyReservation.Modules.Pharmacies.Domain`

| Plik | Zawartość |
|---|---|
| `Pharmacy.cs` | Encja `Pharmacy` (rejestr aptek: adres odbioru, typ integracji, aktywność) i `PharmacyProvider`. |

### `src/Modules/Pharmacies/PharmacyReservation.Modules.Pharmacies.Contracts`

| Plik | Zawartość |
|---|---|
| `IPharmacyGateway.cs` | Kontrakt `IPharmacyGateway` (wyszukanie apteki, produkty, rezerwacja, przekazanie zamówienia) oraz DTO: `PharmacyInfo`, `PharmacyProduct`, `ReserveItemLine`, `ReserveItemsOutcome`, `ReserveItemsResult`, `SubmitOrderResult`. |

### `src/Modules/Pharmacies/PharmacyReservation.Modules.Pharmacies`

| Plik | Zawartość |
|---|---|
| `PharmaciesModule.cs` | `AddPharmaciesModule` (gateway, klienci aptek jako keyed services), `DemoPharmacy` (identyfikator apteki demonstracyjnej) i `DemoPharmacySeeder`. |
| `PharmacyGateway.cs` | Implementacja `IPharmacyGateway`: wybór adaptera według `Pharmacy.Provider` i wywołania z timeoutem. |
| `Integration/IPharmacyClient.cs` | Adapter Pharmacy API (`IPharmacyClient`), modele żądań oraz `PharmacyClientResolver` wybierający implementację. |
| `Integration/FakePharmacyClient.cs` | Apteka w pamięci: katalog demonstracyjny, atomowa i idempotentna rezerwacja, symulowane opóźnienie (do testów timeoutu). |
| `Infrastructure/PharmacyConfiguration.cs` | Konfiguracja EF Core tabeli `Pharmacies` (schemat `pharmacies`) i akcesor `Pharmacies()`. |

## Moduł Reservations

### `src/Modules/Reservations/PharmacyReservation.Modules.Reservations.Domain`

| Plik | Zawartość |
|---|---|
| `Reservation.cs` | Encje `Reservation` i `ReservationItem` (lokalne odwzorowanie rezerwacji z kluczem idempotencji) oraz `ReservationStatus` i `ReservationItemStatus`. |

### `src/Modules/Reservations/PharmacyReservation.Modules.Reservations.Contracts`

| Plik | Zawartość |
|---|---|
| `IReservationService.cs` | Kontrakt `IReservationService` (`CreatePending`, `ReserveAsync`, `IsActiveAsync`, `MarkConsumedAsync`), `ReservationLine`, `ReservationAttemptOutcome`, `ReservationAttemptResult`. |

### `src/Modules/Reservations/PharmacyReservation.Modules.Reservations`

| Plik | Zawartość |
|---|---|
| `ReservationsModule.cs` | `AddReservationsModule` — rejestracja usług modułu. |
| `ReservationService.cs` | Implementacja `IReservationService`: rezerwacja przez `IPharmacyGateway` z zapisanym wcześniej kluczem idempotencji; timeout zostawia wynik nieznany. |
| `Infrastructure/ReservationConfigurations.cs` | Konfiguracje EF Core tabel `Reservations` i `ReservationItems` (schemat `reservations`) i akcesor `Reservations()`. |

## Persistence

### `src/Persistence/PharmacyReservation.Persistence`

| Plik | Zawartość |
|---|---|
| `AppDbContext.cs` | Jedyny `DbContext`: stosuje konfiguracje z BuildingBlocks i czterech modułów, oznacza daty odczytane z bazy jako UTC. |
| `CrossModuleRelationships.cs` | Klucze obce między tabelami różnych modułów (Order → Pharmacy, Reservation → Order, ReservationItem → OrderItem, Payment → Order). |
| `PersistenceServiceCollectionExtensions.cs` | `DatabaseOptions`, `AddPersistence` (z kontrolą obecności connection stringa), `InitializeDatabaseAsync` (oczekiwanie na SQL Server, migracje, dane demonstracyjne) i `WaitForDatabaseAsync` (Worker). |
| `Migrations/20261209041500_InitialCreate.cs` (+ `.Designer.cs`) | Migracja początkowa — cały schemat bazy. |
| `Migrations/20261210020310_AddOrderRequestHash.cs` (+ `.Designer.cs`) | Kolumna `Orders.RequestHash`. |
| `Migrations/*_HardenConcurrency.cs` (+ `.Designer.cs`) | `Payments.RowVersion` oraz binarna kolacja `Orders.IdempotencyKey` i `WebhookInbox.ExternalEventId`. |
| `Migrations/*_AddPaymentNeedsReview.cs` (+ `.Designer.cs`) | Kolumna `Payments.NeedsReview`. |
| `Migrations/*_AddStatusHistorySequence.cs` (+ `.Designer.cs`) | Kolumna `OrderStatusHistory.Sequence` z uzupełnieniem istniejących wpisów. |
| `Migrations/AppDbContextModelSnapshot.cs` | Bieżący model EF Core, generowany przez `dotnet-ef`. |

## Hosty

| Plik | Zawartość |
|---|---|
| `src/Hosts/PharmacyReservation.Hosting/ApplicationServiceCollectionExtensions.cs` | `AddPharmacyReservation`: wspólna kompozycja (BuildingBlocks, Persistence, cztery moduły) dla obu hostów. |
| `src/Hosts/PharmacyReservation.Api/Program.cs` | Host HTTP: OpenAPI, ProblemDetails, endpointy modułów, Scalar i endpointy deweloperskie w Development, inicjalizacja bazy. |
| `src/Hosts/PharmacyReservation.Worker/Program.cs` | Host procesorów Inbox/Outbox: czeka na migracje i uruchamia `AddMessageProcessors`. |

## Testy

### `tests/PharmacyReservation.UnitTests`

| Plik | Zawartość |
|---|---|
| `OrderTests.cs` | Maszyna stanów zamówienia: kwoty, historia, `Version`, niedozwolone przejścia. |
| `SecurityTests.cs` | `WebhookSignatureTests` (podpis HMAC webhooka) i `TrackingTokenServiceTests` (deterministyczność, skrót, porównanie tokenu). |
| `InfrastructureTests.cs` | `FakePharmacyClientTests` (atomowość i idempotencja rezerwacji) oraz `ProcessableMessageTests` (harmonogram ponowień i status `Failed`). |
| `ArchitectureTests.cs` | Granice modułów: odwołania między modułami tylko przez `Contracts`, `Domain` i `Contracts` zależą tylko od `SharedKernel`, moduły nie zależą od `Persistence` ani hostów. |
| `BuyerEmailValidationTests.cs` | Walidacja adresu e-mail kupującego: adresy poprawne i błędne. |
| `DeliveryPricingOptionsTests.cs` | Opłata za dostawę: najwyżej dwa miejsca po przecinku. |
| `TestData.cs` | Dane testowe: przykładowe zamówienie i dane osobowe. |

### `tests/PharmacyReservation.IntegrationTests`

| Plik | Zawartość |
|---|---|
| `ApiFactory.cs` | `WebApplicationFactory` uruchamiająca host API z SQL Server w Testcontainers i procesorami Inbox/Outbox w tym samym procesie; metody pomocnicze (składanie zamówienia, webhooki, oczekiwanie na status). |
| `PlaceOrderTests.cs` | `POST /orders`: happy path, idempotencja (także równoległa), 422 przy innej treści, brak towaru, timeout apteki, walidacja. |
| `PaymentWebhookTests.cs` | Webhook płatności: sukces z przekazaniem do apteki, duplikat, błędny podpis, niezgodna kwota, nieudana płatność, endpoint deweloperski. |
| `RetryPaymentTests.cs` | `POST /orders/{id}/payments`: nowa próba po nieudanej, brak nowej płatności przy ponowieniu `POST /orders`, 404 bez tokenu, 409 dla opłaconego zamówienia. |
| `GetOrderTests.cs` | `GET /orders/{id}`: dostęp z tokenem, bez tokenu i z cudzym tokenem. |
| `FailurePathTests.cs` | Ścieżki błędów i współbieżności: sprzeczne zdarzenia płatności, awaria apteki przy `SubmitOrder`, wygasła rezerwacja i token, `[null]` w pozycjach, klucze różniące się wielkością liter, nieaktualna płatność, utrata blokady wpisu, anulowana płatność, płatność po wygaśnięciu rezerwacji, odrzucenie przez aptekę, cena z trzema miejscami po przecinku. |
| `WebhookTimestampTests.cs` | Czas płatności z webhooka: różne zapisy strefy czasowej, brak czasu oraz kolejność historii przy spóźnionej płatności. |
| `OrderConcurrencyTests.cs` | Równoległa zmiana statusu zamówienia — zapisuje się tylko pierwsza (konflikt `Order.Version`). |

## Pliki konfiguracyjne hostów

Każdy host ma plik wspólny i plik dla środowiska. .NET wczytuje najpierw `appsettings.json`, a następnie `appsettings.{Environment}.json`, który nadpisuje wartości wspólne. Zmienne środowiskowe nadpisują oba pliki.

| Plik | Zawartość |
|---|---|
| `appsettings.json` (Api, Worker) | Ustawienia niezależne od środowiska: poziomy logowania, timeout integracji, parametry Inbox/Outbox (Worker), cennik dostawy, czas życia tokenu śledzenia. Bezpieczne wartości domyślne (`ApplyMigrationsOnStartup` i `SeedDemoData` wyłączone). Nie zawiera connection stringa ani sekretów. |
| `appsettings.Development.json` (Api, Worker) | Wartości wyłącznie deweloperskie: connection string do lokalnego SQL Server z `docker compose`, sekret webhooka płatności, sekret tokenów śledzenia; w API włączone migracje i dane demonstracyjne. |

Pliki dla `Staging` i `Production` celowo nie istnieją. Connection string i sekrety tych środowisk nie trafiają do repozytorium — dostarcza je środowisko (zmienne `ConnectionStrings__Database`, `Payments__WebhookSecret`, `TrackingTokens__Secret` lub magazyn sekretów, DesignDoc 9.3). Brak sekretów zatrzymuje aplikację przy starcie (walidacja opcji `ValidateOnStart`), a brak connection stringa kończy się czytelnym błędem przy pierwszym użyciu bazy.
