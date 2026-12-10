# Przykładowa implementacja

Dokument opisuje kod dołączony do projektu systemu ([`DesignDoc.md`](DesignDoc.md)): co obejmuje, jak jest zbudowany, które mechanizmy z projektu realizuje i jakie uproszczenia przyjęto. Numery w nawiasach, np. (4.4), (ADR-003), (NFR-08) lub (założenie 16), wskazują rozdziały `DesignDoc.md`.

Przykładowy kod (.NET 10, ASP.NET Core minimal API, EF Core, SQL Server) obejmuje wycinek procesu od złożenia zamówienia do przekazania opłaconego zamówienia do apteki. Ten fragment zawiera najwięcej decyzji dotyczących spójności: atomową rezerwację, idempotencję, weryfikację płatności oraz Inbox/Outbox. Instrukcja uruchomienia znajduje się w [`README.md`](../README.md), a lista plików z opisami w [`SolutionFiles.md`](SolutionFiles.md).

## Zakres funkcjonalny

| Element | Opis |
|---|---|
| `POST /orders` | Snapshot cen z apteki → zamówienie w stanie `Reserving` → atomowa rezerwacja → `PendingPayment` → inicjowanie płatności, z zasadami ponowienia z 4.2 i 4.4. Adres e-mail kupującego jest sprawdzany składniowo (bez spacji, domena z rozszerzeniem); błędny kończy się odpowiedzią 400. Istnienie skrzynki nie jest weryfikowane. |
| `POST /orders/{id}/payments` | Nowa próba płatności (4.4). Odpowiada 409, jeżeli zamówienie nie jest w `PendingPayment`, rezerwacja wygasła albo płatność czeka na wyjaśnienie. |
| Pole `paymentState` | Odpowiedź `POST /orders` dla zamówienia w `PendingPayment` mówi, co dalej: `Ready`, `ProviderUnavailable` (ponów to samo żądanie), `PreviousAttemptFailed`, `ReservationExpired`, `AlreadyPaid`, `UnderReview`. |
| `POST /webhooks/payments` | Weryfikacja podpisu HMAC i zapis w `WebhookInbox`. |
| Inbox Worker | Weryfikacja kwoty i waluty, `Payment = Succeeded`, `Order = Paid`, wpis Outbox — w jednej transakcji. |
| Outbox Worker | Wiadomość `SubmitOrder`: przekazanie zamówienia do apteki, `Reservation = Consumed`, `Order = SubmittedToPharmacy`. |
| `GET /orders/{id}` | Status, kwoty, pozycje i historia statusów. Wymaga nagłówka `X-Tracking-Token`. |
| `POST /dev/payments/{id}/complete` | Tylko w środowisku Development: symulacja operatora płatności wysyłającego podpisany webhook. |

## Struktura kodu i CQRS

Kod obejmuje cztery moduły z 3.2: Order, Reservation, Payment i Pharmacy (w kodzie: `Orders`, `Reservations`, `Payments`, `Pharmacies`). Modułów Catalog, Cart, Delivery i Notification nie ma; dane produktów potrzebne do snapshotu cen moduł Orders pobiera bezpośrednio przez kontrakt modułu Pharmacies. Każdy moduł składa się z trzech projektów:

| Projekt | Zawartość | Zależności |
|---|---|---|
| `Modules.X.Domain` | Encje, value objecty, maszyna stanów. | Tylko `SharedKernel`. |
| `Modules.X.Contracts` | Publiczne API modułu: interfejsy i DTO (`IOrderPaymentEvents`, `IPaymentService`, `IReservationService`, `IPharmacyGateway`). | Tylko `SharedKernel`. |
| `Modules.X` | Funkcjonalności (komenda/zapytanie + handler + endpoint), implementacje kontraktów, adaptery, konfiguracja EF Core własnych tabel. | Własne `Domain` i `Contracts`, `Contracts` innych modułów, `BuildingBlocks`. |

Pozostałe projekty:

| Projekt | Zawartość |
|---|---|
| `SharedKernel` | Typy bez zależności: `Result`/`Error`, interfejsy CQRS, `Address`, `TransientIntegrationException`. |
| `BuildingBlocks` | Infrastruktura techniczna: rejestracja handlerów, dekorator logujący, mapowanie błędów na HTTP, wywołania z timeoutem, Inbox/Outbox z procesorami. |
| `Persistence` | `AppDbContext`, klucze obce między modułami i migracje. Jedyne miejsce, które zna schemat całej bazy. |
| `Hosting` | Wspólna kompozycja modułów dla obu hostów. |
| `Api` | Host HTTP: endpointy, Scalar, migracje i dane demonstracyjne przy starcie (Development). |
| `Worker` | Host procesorów Inbox/Outbox. Nie migruje bazy — czeka, aż migracje zostaną zastosowane. |

Moduły zależą wyłącznie od bazowego `DbContext` i dostępu do własnych tabel (np. `db.Orders()`), więc nie odwołują się do `Persistence`. Każdy moduł ma własny schemat bazy danych. Granice modułów są sprawdzane testami architektury. Dodanie modułu oznacza: trzy projekty, rejestrację w `Hosting` i `AppDbContext` oraz nową migrację.

CQRS jest zrealizowany bez biblioteki mediatora: komendy i zapytania mają własne interfejsy handlerów (`ICommandHandler`, `IQueryHandler`), które są wstrzykiwane bezpośrednio do endpointów minimal API. Handlery komend są opakowane dekoratorem logującym. Strona odczytu (`GetOrder`) korzysta z projekcji `AsNoTracking` wprost do DTO, bez ładowania agregatu i danych osobowych. Zrezygnowałem z MediatR, ponieważ od wersji 13 wymaga licencji komercyjnej, a mediator nie jest konieczny do rozdzielenia komend od zapytań.

## Odwzorowanie mechanizmów z projektu

| Mechanizm | Realizacja w kodzie |
|---|---|
| Maszyna stanów (4.11) | `Order` — tabela dozwolonych przejść; każde przejście zapisuje `OrderStatusHistory` i zwiększa `Version`. |
| Idempotencja złożenia zamówienia (8.1) | Unikalny indeks na `Order.IdempotencyKey`. Ponowione żądanie kontynuuje proces od przerwanego kroku. `Order.RequestHash` (SHA-256 z kanonicznej postaci komendy) wykrywa ponowienie z inną treścią — 422. |
| Ponowienie a nowa próba płatności (4.4) | `IPaymentService.ResumeAsync` (dla `POST /orders`) wznawia płatność `Pending` lub tworzy pierwszą; `IPaymentService.RetryAsync` (dla `POST /orders/{id}/payments`) może utworzyć kolejną po nieudanej. |
| Timeout ≠ niepowodzenie (8.1) | Po timeoucie zamówienie pozostaje w `Reserving` (HTTP 202). Ponowienie używa tego samego `Reservation.IdempotencyKey`, więc apteka zwraca istniejącą rezerwację. |
| Klucz zapisany przed wywołaniem (8.1) | `Reservation` i `Payment` są zapisywane w bazie przed wywołaniem zewnętrznego API. |
| WebhookInbox (8.2) | Złożony indeks unikalny (`Source`, `ExternalEventId`); przetwarzanie asynchroniczne przez Workera. |
| Transactional Outbox (8.2) | `OutboxMessage` zapisywany w tej samej transakcji co `Order = Paid`. |
| Wiele instancji Workera (10.2) | Wpisy pobierane pojedynczo z `UPDLOCK, READPAST` i blokadą `LockedUntil`, w kilku równoległych pętlach na procesor (`Messaging:Concurrency`, domyślnie 4). `LockedUntil` jest tokenem współbieżności, więc Worker, który utracił blokadę, nie zapisze wyniku. |
| Ponowienia i błędy trwałe (8.5) | Exponential backoff do 5 minut, domyślnie 50 prób (około 3,5 godziny). Wpis, który trafia w `Failed` (wyczerpane próby lub błąd biznesowy), jest logowany jako `Error`. |
| Sprzeczne zdarzenia płatności (5.8) | Sukces po wcześniejszej porażce lub anulowaniu oznacza płatność `NeedsReview` (blokuje nowe próby) i zostawia wpis Inbox jako `Failed` dla operatora; porażka po sukcesie i powtórzenia są ignorowane. |
| Czas płatności (4.4) | `occurredAt` z webhooka to `DateTimeOffset`; przesunięcie strefowe jest uwzględniane, a wartość bez przesunięcia oznacza UTC niezależnie od strefy hosta. Sukces bez `occurredAt` kończy się wpisem Inbox `Failed` (`Webhook.MissingTimestamp`), a nieczytelna wartość odpowiedzią 400. |
| Historia statusów (5.10) | Sortowana po `Sequence` (`Order.Version` po zmianie). |
| Kwoty | Ceny apteki i opłata za dostawę z więcej niż dwoma miejscami po przecinku są odrzucane (422 lub błąd startu), bo baza zaokrągliłaby je, a webhook nie zgodziłby się kwotą. |
| Odrzucenie przez aptekę (4.5, 8.3) | `SubmitOrderResult` rozróżnia przyjęcie i odmowę; odmowa nie jest ponawiana. |
| Współbieżność (4.4) | `Order.Version` i `Payment.RowVersion` jako tokeny współbieżności; konflikt w Workerze to wyjątek, więc wpis Inbox/Outbox jest ponawiany na świeżym stanie. Filtrowany indeks unikalny — jedna płatność `Pending` na zamówienie. |
| Klucze porównywane binarnie | `Order.IdempotencyKey` i `WebhookInbox.ExternalEventId` mają kolację `BIN2`, więc wielkość liter ma znaczenie. |
| Token śledzenia (9.3) | HMAC z identyfikatora zamówienia i klucza idempotencji; w bazie przechowywany jest wyłącznie skrót SHA-256. |
| Adaptery dostawców (ADR-003) | `IPharmacyClient` wybierany po `Pharmacy.Provider` (keyed services) wewnątrz modułu Pharmacies; inne moduły korzystają z `IPharmacyGateway`. Płatności: `IPaymentClient`. |
| API i Worker jako osobne procesy (10.1) | Hosty `Api` i `Worker` korzystają z tych samych modułów i wspólnej bazy; w docker compose działają jako osobne kontenery. |

## Świadome uproszczenia

- Nie ma koszyka — pozycje zamówienia są przekazywane w treści `POST /orders`.
- Nie ma endpointu `POST /orders/{orderId}/cancel` (3.5). Anulowanie wymagałoby zwolnienia rezerwacji w aptece, które nie jest zaimplementowane.
- Model danych nie zawiera snapshotu apteki (`PharmacyName`, `PharmacyAddress`) ani cech produktu (`Strength`, `Form`, `PackageSize`, `Gtin`) z 5.3 i 5.5 — fałszywa apteka ich nie udostępnia.
- Webhook płatności nie jest sprawdzany pod kątem okna czasowego (4.4) — chroni go podpis i unikalność `ExternalEventId`. Nie ma retencji Inbox/Outbox (5.11.3), anulowania płatności `Pending` przy wygaśnięciu ani wykonywania zwrotów.
- Sekret tokenów śledzenia jest w konfiguracji, bez magazynu sekretów i rotacji z okresem przejściowym (9.3).
- Koszt dostawy to jedna stała opłata z konfiguracji (`DeliveryPricing`) zamiast cennika (założenie 16).
- Pharmacy API i Payment Provider API są zastąpione implementacjami w pamięci (`FakePharmacyClient`, `FakePaymentClient`). Timeout wywołań jest zaimplementowany, ale retry z circuit breakerem (8.5) nie — byłby konfigurowany na `HttpClient` rzeczywistych adapterów.
- Poza zakresem pozostają: wygaszanie rezerwacji (8.4), uzgadnianie stanu (8.6), zwroty płatności, dostawa, śledzenie kuriera i SignalR.
- Płatność dokonana po wygaśnięciu rezerwacji i zamówienie odrzucone przez aptekę przechodzą do `Refunding`, ale sam zwrot nie jest zaimplementowany — wymaga operatora. Przy odrzuceniu przez aptekę nie ma ponownej próby rezerwacji (8.3). Płatność dla zamówienia w innym stanie niż `PendingPayment` jest tylko logowana.
- Nie ma rate limitingu ani limitów nieopłaconych zamówień (9.4), więc anonimowe `POST /orders` może zablokować stan magazynowy.
- Nie ma alertów ani narzędzia dla operatora: wpisy `Failed` są widoczne w logach i w bazie, a ich ponowne przetworzenie wymaga ręcznej zmiany statusu.
- Klient może zapłacić dwa razy, jeżeli sukces poprzedniej próby nadejdzie, gdy kolejna jest już otwarta: tej otwartej nie anulujemy u operatora, a nowa próba i potwierdzenie poprzedniej nie są serializowane. Zamówienie jest realizowane na podstawie drugiej płatności, a płatność `NeedsReview` wymaga ręcznego zwrotu. Okno trwa tak długo, jak otwarta jest druga próba.
- Brak uwierzytelniania klientów — dostęp do zamówienia zapewnia wyłącznie token śledzenia. Tokenu nie można unieważnić, bo zamówienie nie przechowuje wersji tokenu (9.3).
- Obserwowalność (NFR-08, 10.3) jest ograniczona do logów: dekorator komend loguje czas i wynik, a `TraceId` jest zapisywany w `OrderStatusHistory` i `OutboxMessage`. Nie ma OpenTelemetry ani metryk, logi nie mają `OrderId` w scope, a Worker nie kontynuuje śladu na podstawie `OutboxMessage.TraceId`.
- Jeden `DbContext` z osobnymi schematami zamiast osobnego kontekstu dla każdego modułu. Dzięki temu zmiany kilku modułów zapisują się w jednej transakcji; klucze obce między modułami są zebrane w jednym miejscu (`Persistence`), więc wydzielenie modułu do osobnej bazy wymaga zmian tylko tam.
- Migracje stosuje host `Api` przy starcie w środowisku Development; docelowo osobny krok wdrożenia.

## Testy

- **Testy jednostkowe** — maszyna stanów zamówienia, weryfikacja podpisu webhooka, token śledzenia, atomowość i idempotencja fałszywej apteki, harmonogram ponowień Inbox/Outbox.
- **Testy architektury** — moduły korzystają z innych modułów wyłącznie przez ich projekty `Contracts`; projekty `Domain` i `Contracts` zależą tylko od `SharedKernel`; moduły nie zależą od `Persistence` ani hostów.
- **Testy integracyjne** — host `Api` z procesorami Inbox/Outbox dołączonymi w tym samym procesie i SQL Server uruchamianym przez Testcontainers: happy path, idempotencja i walidacja `POST /orders`, webhooki płatności (podpis, duplikaty, kwota, czas, sprzeczne zdarzenia), nowe próby płatności, awarie i odmowy apteki, współbieżność oraz dostęp przez token śledzenia. Scenariusze poszczególnych klas opisuje [`SolutionFiles.md`](SolutionFiles.md). Testy nie uruchamiają dwóch procesów Workera jednocześnie.
