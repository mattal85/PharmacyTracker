# Projekt systemu dostawy produktów z apteki

## Podsumowanie

- **Architektura:** modularny monolit w ASP.NET Core (API + Background Worker), SQL Server, Redis, SignalR (rozdz. 3, ADR-001).
- **Apteka jest źródłem prawdy** o dostępności. Rezerwacja odbywa się atomowo przez Pharmacy API, a gdy to niemożliwe — jako Saga z kompensacją (4.3, 8.3).
- **Płatność jest potwierdzana wyłącznie zweryfikowanym webhookiem** operatora, nigdy przekierowaniem klienta (4.4).
- **Spójność z systemami zewnętrznymi** zapewniają idempotencja, Transactional Outbox, WebhookInbox oraz okresowe uzgadnianie stanu (rozdz. 8).
- **Proces zamówienia** jest opisany maszyną stanów od `Reserving` do `Delivered`, z obsługą wygaśnięcia, anulowania i zwrotu (4.11).
- **Śledzenie na żywo:** lokalizacja kuriera trafia do Redis i jest wysyłana klientowi przez SignalR (4.7, ADR-007).
- **Dowolny przewoźnik:** integracja przez adapter `ICourierClient`, z obsługą przewoźników bez webhooków i bez lokalizacji (1.3, 4.7).
- **Prywatność:** minimalizacja danych, dane osobowe w osobnej tabeli, kurier dostaje tylko dane potrzebne do doręczenia (rozdz. 9).
- **Założenia** są zebrane w 1.3, a **ryzyka** w rozdziale 11.

## 1. Wprowadzenie

### 1.1. Cel dokumentu

Celem dokumentu jest przedstawienie propozycji architektury systemu umożliwiającego klientom zamawianie produktów z aptek, dokonywanie płatności online oraz śledzenie realizacji dostawy.

Dokument opisuje główne komponenty systemu, przepływ biznesowy, model danych, integracje zewnętrzne oraz sposób obsługi błędów i sytuacji wyjątkowych.

### 1.2. Zakres systemu

System powinien umożliwiać:

- dodawanie produktów do koszyka;
- podanie danych kupującego i odbiorcy;
- opcjonalne podanie danych do faktury;
- rezerwację produktów w aptece;
- dokonanie płatności online;
- przekazanie zamówienia do realizacji;
- zamówienie kuriera i przekazanie mu danych niezbędnych do odbioru;
- śledzenie statusu zamówienia oraz lokalizacji kuriera;
- potwierdzenie dostarczenia zamówienia.

### 1.3. Założenia

Na potrzeby projektu przyjmuję następujące założenia:

1. System obsługuje jedną aptekę w ramach pojedynczego zamówienia.
2. Apteka jest zewnętrznym systemem i udostępnia API do pobierania informacji o produktach, dostępności oraz rezerwowania towarów.
3. Apteki mogą mieć różne wersje API i różne modele danych.
4. System nie ma bezpośredniego dostępu do bazy danych apteki.
5. Apteka jest źródłem prawdy w zakresie stanów magazynowych i rezerwacji.
6. Płatności są realizowane przez zewnętrznego operatora płatności.
7. Dostawa jest realizowana przez zewnętrznego operatora kurierskiego.
8. Koszyk nie rezerwuje produktów. Rezerwacja następuje dopiero podczas procesu składania zamówienia.
9. Klient może rozpocząć korzystanie z systemu bez zakładania konta.
10. Interfejs użytkownika nie jest częścią zakresu projektu.
11. Szczegóły integracji z apteką, operatorem płatności i przewoźnikiem zależą od udostępnianych przez nich kontraktów API.
12. System obsługuje wyłącznie produkty dostępne bez recepty, które mogą zostać legalnie dostarczane przez kuriera do domu.
13. Ceny produktów są cenami brutto. Stawka VAT jest przekazywana przez Pharmacy API dla każdego produktu.
14. Proces opisany w zadaniu dotyczy jednego produktu. Rozwiązanie uogólnia go na zamówienie z wieloma pozycjami z jednej apteki.
15. Rezerwacja w aptece jest ważna 15 minut (wartość konfigurowalna). Ten czas wyznacza okno na dokonanie płatności.
16. Koszt dostawy jest ustalany podczas checkoutu na podstawie konfigurowalnego cennika.
17. Przewoźnik nie jest narzucony. Zakładam, że udostępnia API do zamawiania i anulowania kuriera oraz webhooki ze statusem i lokalizacją. Sposób postępowania z przewoźnikiem, który tego nie zapewnia, opisuje 4.7.
18. Wydanie przesyłki odbiorcy jest potwierdzane kodem odbioru, jeżeli przewoźnik to obsługuje. W przeciwnym razie źródłem prawdy jest potwierdzenie doręczenia od przewoźnika.
19. Ograniczenia prawne sprzedaży leków bez recepty (np. limity ilościowe wybranych substancji na transakcję) weryfikuje apteka podczas rezerwacji. Odrzucenie z tego powodu jest traktowane jak brak dostępności.
20. Wartości liczbowe w wymaganiach niefunkcjonalnych (rozdz. 2.2) są szacunkami przyjętymi na potrzeby projektu.

---

## 2. Wymagania

### 2.1. Wymagania funkcjonalne

| ID | Wymaganie |
|---|---|
| FR-01 | Klient może dodawać i usuwać produkty z koszyka. |
| FR-02 | Klient może złożyć zamówienie bez posiadania konta. |
| FR-03 | Klient może podać dane kupującego i odbiorcy dostawy. |
| FR-04 | Klient może opcjonalnie podać dane do faktury. |
| FR-05 | System weryfikuje dostępność produktów i rezerwuje je w aptece. |
| FR-06 | System umożliwia dokonanie płatności online. |
| FR-07 | System przekazuje opłacone zamówienie do realizacji. |
| FR-08 | System zamawia kuriera. |
| FR-09 | System udostępnia klientowi aktualny status zamówienia. |
| FR-10 | System umożliwia śledzenie lokalizacji kuriera. |
| FR-11 | System potwierdza zakończenie dostawy. |
| FR-12 | System obsługuje anulowanie zamówienia i zwrot płatności w uzasadnionych przypadkach. |

### 2.2. Wymagania niefunkcjonalne

Zadanie nie określa skali ani poziomu usług. Poniższe wartości są założeniami, które należy potwierdzić z biznesem.

#### NFR-01 Niezawodność

- Dostępność systemu powinna wynosić co najmniej 99,9% w skali miesiąca.
- System nie może utracić zaakceptowanego zamówienia ani potwierdzonej płatności.
- Wszystkie operacje biznesowe powinny być możliwe do odtworzenia na podstawie danych zapisanych w bazie danych oraz logów.

#### NFR-02 Wydajność

Dla 95 percentyla czas odpowiedzi nie powinien przekraczać:
- 300 ms dla pobierania statusu zamówienia,
- 300 ms dla śledzenia dostawy,
- 200 ms dla operacji na koszyku,
- 1 s dla rozpoczęcia procesu składania zamówienia.

Pojedyncze wywołanie zewnętrznego API nie powinno oczekiwać na odpowiedź dłużej niż 5 sekund.

#### NFR-03 Skalowalność

System powinien umożliwiać obsługę co najmniej:
- 100 zamówień na minutę,
- 1000 równocześnie aktywnych użytkowników,
- 10 000 aktywnych połączeń SignalR.

Skalowanie powinno być możliwe poprzez uruchamianie kolejnych instancji aplikacji (patrz 10.2).

#### NFR-04 Spójność

- Operacje rezerwacji, płatności i dostawy muszą być idempotentne.
- System nie może tworzyć duplikatów zamówień ani wielokrotnie przetwarzać tych samych zdarzeń.
- Maksymalny dopuszczalny czas rozbieżności pomiędzy stanem lokalnym a systemami zewnętrznymi wynosi 5 minut. Wymaganie jest realizowane przez okresowe uzgadnianie stanu (patrz 8.6).

#### NFR-05 Bezpieczeństwo

- Wszystkie połączenia muszą wykorzystywać TLS 1.2 lub nowszy.
- Dane wrażliwe muszą być chronione podczas transmisji i przechowywania.
- Wszystkie webhooki muszą być podpisywane i weryfikowane.
- Dane klientów powinny być udostępniane wyłącznie podmiotom niezbędnym do realizacji zamówienia.

#### NFR-06 Ochrona prywatności

System powinien przechowywać i przekazywać wyłącznie dane niezbędne do realizacji zamówienia, zgodnie z zasadą minimalizacji danych.

#### NFR-07 Aktualność danych dostawy

- Lokalizacja kuriera powinna być aktualizowana nie częściej niż co 10 sekund i nie rzadziej niż co 30 sekund.
- Nowa pozycja kuriera powinna zostać udostępniona klientowi w czasie krótszym niż 5 sekund od jej otrzymania przez system.

#### NFR-08 Obserwowalność

- System powinien udostępniać logi, metryki i ślady umożliwiające monitorowanie działania oraz diagnozowanie problemów.
- Wszystkie logi związane z realizacją zamówienia powinny zawierać `OrderId` jako biznesowy identyfikator korelacyjny oraz identyfikator śladu technicznego (`TraceId`).

#### NFR-09 Odzyskiwanie po awarii

- RPO (Recovery Point Objective): 0 minut dla danych w SQL Server. Wymaga to synchronicznej replikacji bazy danych.
- RTO (Recovery Time Objective): 30 minut.
- Dane przechowywane w Redis (koszyk, bieżąca lokalizacja kuriera) nie są objęte wymaganiem RPO. Ich utrata nie powoduje utraty zamówienia ani płatności.

#### NFR-10 Utrzymywalność

Logika biznesowa powinna być podzielona na niezależne moduły umożliwiające ich rozwój, testowanie oraz ewentualne wydzielenie do osobnych usług w przyszłości.

---

## 3. Architektura wysokiego poziomu

### 3.1. Proponowane rozwiązanie

Proponuję rozpocząć od **modularnego monolitu** opartego na ASP.NET Core.
Na początkowym etapie nie ma wystarczających przesłanek do wprowadzenia architektury mikroserwisowej. Modularny monolit pozwala zachować wyraźne granice odpowiedzialności, jednocześnie ograniczając złożoność wdrożenia, utrzymania i monitorowania systemu.

Aplikacja składa się z następujących elementów:
- **API** odpowiedzialnego za obsługę żądań klientów, przyjmowanie webhooków oraz synchroniczne wywołania Pharmacy API i Payment Provider API podczas składania zamówienia.
- **Background Workera** odpowiedzialnego za przetwarzanie wpisów Outbox i WebhookInbox, wygaszanie rezerwacji, ponawianie nieudanych operacji integracyjnych oraz uzgadnianie stanu z systemami zewnętrznymi.
- **SQL Server** przechowującego dane zamówień, płatności, rezerwacji i dostaw.
- **Redis** przechowującego koszyki, bieżącą lokalizację kuriera oraz pełniącego rolę backplane'u dla SignalR.
- **SignalR** (hub uruchomiony w procesie API) wykorzystywanego do przekazywania klientowi aktualizacji statusu zamówienia i lokalizacji kuriera w czasie rzeczywistym.

Mechanizmy zapewniające spójność — idempotencja, Transactional Outbox, WebhookInbox, Saga oraz retry — są opisane w rozdziale 8.

Na obecnym etapie koordynacja procesu odbywa się w warstwie aplikacyjnej, bez brokera wiadomości. W przyszłości, wraz ze wzrostem liczby zamówień lub wydzieleniem modułów do osobnych usług, można rozważyć wykorzystanie brokera (np. RabbitMQ) do komunikacji zdarzeniowej pomiędzy niezależnymi komponentami.

### 3.2. Moduły logiczne

| Moduł | Odpowiedzialność |
|---------|---------|
| Catalog | Pobieranie i udostępnianie informacji o produktach oraz ich dostępności. |
| Cart | Zarządzanie koszykiem klienta przed złożeniem zamówienia (dane w Redis). |
| Order | Tworzenie i obsługa zamówień oraz koordynacja procesu realizacji. |
| Reservation | Integracja z Pharmacy API oraz zarządzanie procesem rezerwacji produktów. |
| Payment | Integracja z operatorem płatności, obsługa płatności, zwrotów i webhooków. |
| Delivery | Integracja z operatorem kurierskim, obsługa dostawy oraz śledzenia przesyłki. |
| Notification | Wysyłanie powiadomień związanych ze zmianą stanu zamówienia i dostawy. |

Moduł **Order** pełni rolę koordynatora procesu biznesowego i odpowiada za przejścia pomiędzy kolejnymi stanami zamówienia (patrz 4.11).

Poszczególne moduły komunikują się poprzez kontrakty aplikacyjne i zdarzenia domenowe. Moduły nie powinny odwoływać się bezpośrednio do danych należących do innych modułów, nawet jeśli współdzielą tę samą bazę danych.

Takie podejście pozwala zachować wyraźne granice odpowiedzialności oraz ułatwia ewentualne wydzielenie wybranych modułów do osobnych usług w przyszłości.

### 3.3. Integracje zewnętrzne

System komunikuje się z trzema zewnętrznymi usługami: Pharmacy API, Payment Provider API i Courier API (szczegóły w rozdziale 7).

Każda integracja jest odizolowana za pomocą dedykowanego adaptera: `IPharmacyClient`, `IPaymentClient` i `ICourierClient`.

### 3.4. Diagram architektury wysokiego poziomu

```mermaid
flowchart TB
    Customer["Klient"]

    subgraph System["Pharmacy Ordering System"]
        subgraph ApiProcess["Proces API"]
            API["ASP.NET Core API"]
            SignalR["SignalR Hub"]
        end

        subgraph Modules["Moduły logiczne"]
            Catalog["Catalog"]
            Cart["Cart"]
            Order["Order"]
            Reservation["Reservation"]
            Payment["Payment"]
            Delivery["Delivery"]
            Notification["Notification"]
        end

        Worker["Background Worker"]

        DB[("SQL Server")]
        Redis[("Redis")]
    end

    Pharmacy["Pharmacy API"]
    PaymentProvider["Payment Provider API"]
    Courier["Courier API"]

    Customer -->|"HTTPS / REST"| API
    SignalR -->|"Status / Location updates"| Customer
    API --> Modules
    Worker --> Modules

    API -->|"Read / Write"| DB
    Worker -->|"Outbox / Inbox / Read / Write"| DB

    API -->|"Koszyk / Lokalizacja / Backplane"| Redis
    Worker -->|"Publikacja przez backplane"| Redis

    API -->|"Reservation"| Pharmacy
    API -->|"Create payment"| PaymentProvider

    Pharmacy -->|"Webhook"| API
    PaymentProvider -->|"Payment webhook"| API
    Courier -->|"Status / Location webhook"| API

    Worker -->|"SubmitOrder / ReleaseReservation / Reconciliation"| Pharmacy
    Worker -->|"Refund / Reconciliation"| PaymentProvider
    Worker -->|"CreateDelivery / CancelDelivery"| Courier
```

### 3.5. Kontrakt API

Główne endpointy udostępniane klientowi:

| Metoda i ścieżka | Opis |
|---|---|
| `GET /pharmacies/{pharmacyId}/products` | Katalog produktów apteki z orientacyjną dostępnością. |
| `GET /cart` | Zawartość koszyka. |
| `PUT /cart/items/{productId}` | Dodanie produktu lub zmiana ilości. |
| `DELETE /cart/items/{productId}` | Usunięcie produktu z koszyka. |
| `POST /orders` | Złożenie zamówienia. Wymaga nagłówka `Idempotency-Key` (zapisywanego jako `Order.IdempotencyKey`, patrz 8.1). Zwraca `OrderId`, `PaymentUrl` i token śledzenia. |
| `POST /orders/{orderId}/payments` | Ponowna próba płatności, dopóki zamówienie jest w stanie `PendingPayment`. |
| `POST /orders/{orderId}/cancel` | Anulowanie zamówienia przez klienta. |
| `GET /orders/{orderId}` | Status zamówienia i dostawy. Wymaga uwierzytelnienia lub tokenu śledzenia. |

Endpointy webhooków (`POST /webhooks/payments`, `POST /webhooks/pharmacies/{provider}`, `POST /webhooks/couriers/{provider}`) są dostępne wyłącznie dla dostawców i wymagają poprawnego podpisu.

Hub SignalR `/hubs/tracking`: klient dołącza do grupy swojego zamówienia (po weryfikacji uwierzytelnienia lub tokenu śledzenia) i otrzymuje zdarzenia `OrderStatusChanged` oraz `CourierLocationUpdated`.

---

## 4. Przepływ biznesowy

### 4.1. Przeglądanie produktów i koszyk

Klient pobiera katalog produktów z systemu apteki. Dane katalogowe mogą być przechowywane lokalnie jako cache lub read model, aby ograniczyć liczbę zapytań do apteki.

Koszyk jest przechowywany wyłącznie w Redis i zawiera jedynie identyfikatory produktów oraz ich ilości. Nazwy, ceny i orientacyjna dostępność są pobierane z katalogu przy każdym wyświetleniu koszyka. Koszyk nie powoduje rezerwacji towarów.

Informacja o dostępności prezentowana klientowi przed checkoutem ma charakter orientacyjny. Ostateczne potwierdzenie dostępności następuje podczas rezerwacji w aptece.

Dla niezalogowanych klientów koszyk jest identyfikowany przez `GuestSessionId` — losowy, trudny do odgadnięcia identyfikator sesji.

### 4.2. Składanie zamówienia

Klient przechodzi do checkoutu i podaje:

- dane kupującego;
- dane odbiorcy przesyłki;
- adres dostawy;
- dane kontaktowe;
- opcjonalne dane do faktury.

Kupujący i odbiorca mogą być różnymi osobami.

Po zebraniu danych system pobiera aktualne ceny produktów, oblicza wartość produktów i koszt dostawy, a następnie tworzy zamówienie w stanie `Reserving` i rozpoczyna proces rezerwacji. Żądanie złożenia zamówienia zawiera nagłówek `Idempotency-Key` generowany przez klienta (zapisywany jako `Order.IdempotencyKey`), co zapobiega utworzeniu duplikatu przy ponowieniu żądania.

Przy utworzeniu zamówienia generowany jest token śledzenia (patrz 9.3), zwracany klientowi jednorazowo.

### 4.3. Rezerwacja produktów

Apteka jest właścicielem danych magazynowych i odpowiada za poprawność operacji rezerwacji. Wszystkie operacje związane z dostępnością i rezerwacją są realizowane przez `Pharmacy API`.

Rezerwacja musi być operacją atomową z punktu widzenia systemu apteki. Nie należy wykonywać osobnego sprawdzenia dostępności, a następnie niezależnej próby rezerwacji, ponieważ równoległe zamówienia mogłyby doprowadzić do sprzedaży większej liczby produktów niż dostępna.

**Wymagania wobec Pharmacy API:**

- atomowa rezerwacja wszystkich pozycji zamówienia (preferowane);
- obsługa klucza idempotencji (`Idempotency-Key`);
- możliwość zwolnienia rezerwacji;
- możliwość sprawdzenia statusu rezerwacji;
- określony czas ważności rezerwacji;
- jednoznaczne identyfikatory rezerwacji.

Jeżeli apteka nie oferuje atomowej rezerwacji całego koszyka, rezerwacja jest realizowana jako Saga (patrz 8.3).

Po udanej rezerwacji zamówienie przechodzi do stanu `PendingPayment`. Jeżeli rezerwacja się nie powiedzie, zamówienie przechodzi do stanu `Canceled`, a klient otrzymuje informację o niedostępności produktów.

Timeout podczas rezerwacji jest obsługiwany zgodnie z 8.1.

### 4.4. Płatność

Po potwierdzeniu rezerwacji system zapisuje rekord `Payment` ze statusem `Pending` i własnym kluczem idempotencji (`Payment.IdempotencyKey`), a następnie inicjuje płatność przez Payment Provider API. Klient otrzymuje adres strony płatności.

System nie uznaje płatności za zakończoną na podstawie samego przekierowania klienta na stronę operatora. Źródłem informacji o wyniku płatności jest zweryfikowany webhook operatora.

Przetwarzanie webhooka płatności:

1. API weryfikuje podpis powiadomienia.
2. API zapisuje zdarzenie w `WebhookInbox` (duplikaty są odrzucane przez ograniczenie unikalności) i odpowiada HTTP 200.
3. Background Worker sprawdza identyfikator płatności i zamówienia.
4. Background Worker weryfikuje kwotę i walutę.
5. W jednej transakcji aktualizuje status płatności, status zamówienia, zapisuje wpis `OrderStatusHistory` oraz wiadomość Outbox `SubmitOrder`.

Nieudana próba płatności zmienia jedynie status rekordu `Payment` na `Failed`. Zamówienie pozostaje w stanie `PendingPayment`, a klient może podjąć kolejną próbę płatności, dopóki rezerwacja jest ważna. Jeżeli rezerwacja wygaśnie bez opłacenia zamówienia, zamówienie przechodzi do stanu `Expired` (patrz 8.4).

### 4.5. Realizacja zamówienia przez aptekę

Po potwierdzeniu płatności Background Worker przekazuje zamówienie do Pharmacy API (wiadomość Outbox `SubmitOrder`). Po akceptacji zamówienie przechodzi do stanu `SubmittedToPharmacy`.

Apteka przygotowuje produkty do odbioru przez kuriera i wysyła zdarzenie `OrderReadyForPickup`, które jest przyjmowane przez `WebhookInbox`.

### 4.6. Dostawa

Po otrzymaniu informacji o gotowości zamówienia system przechodzi do stanu `ReadyForPickup`, tworzy rekord `Delivery` oraz wiadomość Outbox `CreateDelivery`. Background Worker zamawia kuriera przez Courier API.

Kurier otrzymuje wyłącznie dane niezbędne do realizacji dostawy:

- adres odbioru (adres apteki);
- adres dostawy;
- dane kontaktowe odbiorcy;
- identyfikator przesyłki lub zamówienia;
- ewentualne instrukcje dostawy;
- kod odbioru, jeżeli przewoźnik obsługuje taką weryfikację.

Kurier nie otrzymuje danych faktury, danych płatności ani listy zakupionych produktów.

Po odebraniu przesyłki przez kuriera zamówienie przechodzi do stanu `InDelivery`.

### 4.7. Śledzenie lokalizacji

Courier API przekazuje aktualizacje lokalizacji kuriera.

Ze względu na częstotliwość aktualizacji lokalizacje nie przechodzą przez `WebhookInbox`. Po weryfikacji podpisu API zapisuje ostatnią znaną lokalizację w Redis i publikuje ją klientowi przez SignalR.

Każda lokalizacja powinna zawierać co najmniej:

- `Latitude`;
- `Longitude`;
- `Timestamp`;
- `DeliveryId`.

System odrzuca pozycje o `Timestamp` starszym niż zapisany w Redis, aby nieaktualne dane nie nadpisywały nowszych. Dzięki temu operacja jest idempotentna.

Lokalizacja jest udostępniana klientowi tylko od odbioru przesyłki z apteki do zakończenia dostawy.

Przewoźnik nie jest narzucony, dlatego adapter `ICourierClient` obsługuje również mniej rozbudowane integracje:
- jeżeli przewoźnik nie wysyła webhooków, Background Worker cyklicznie odpytuje jego API o status i lokalizację (zgodnie z NFR-07 — co 10–30 sekund dla aktywnych dostaw);
- jeżeli przewoźnik nie udostępnia lokalizacji, klient widzi wyłącznie status dostawy oraz link `TrackingUrl` do strony przewoźnika.

### 4.8. Zakończenie dostawy

Przy wydaniu przesyłki odbiorca podaje kurierowi kod odbioru, prezentowany mu w widoku śledzenia zamówienia. Kod potwierdza, że przesyłka trafiła do właściwej osoby.

Po otrzymaniu potwierdzenia dostarczenia system aktualizuje status dostawy i zamówienia na `Delivered`. Na tym proces się kończy.

Klient otrzymuje powiadomienie o zakończeniu realizacji zamówienia.

**Nieudane doręczenie.** Jeżeli odbiorca jest nieobecny, kurier ponawia próbę zgodnie z polityką przewoźnika. Jeśli doręczenie nadal się nie uda, przesyłka wraca do apteki, dostawa otrzymuje status `Failed`, a po potwierdzeniu zwrotu towaru przez aptekę zamówienie przechodzi do `Refunding`. Decyzja o ponownej wysyłce zamiast zwrotu płatności może zostać dodana w kolejnym etapie.

### 4.9. Anulowanie zamówienia i zwrot płatności

W przypadku anulowania zamówienia lub niepowodzenia realizacji system:
- zwalnia rezerwację w aptece, jeżeli nadal jest aktywna;
- anuluje zlecenie dostawy, jeżeli zostało utworzone;
- jeżeli zamówienie zostało opłacone — przechodzi do stanu `Refunding` i tworzy rekord `Payment` typu `Refund` powiązany z pierwotną płatnością;
- po potwierdzeniu zwrotu przez operatora przechodzi do stanu `Refunded` i powiadamia klienta.

### 4.10. Diagram sekwencji

```mermaid
sequenceDiagram
    autonumber

    actor Customer as Klient
    participant API as ASP.NET Core API
    participant DB as SQL Server
    participant Pharmacy as Pharmacy API
    participant Payment as Payment Provider API
    participant Worker as Background Worker
    participant Courier as Courier API

    Customer->>API: POST /orders (Idempotency-Key)
    API->>DB: Create Order = Reserving, Reservation = Pending (IdempotencyKey)
    API->>Pharmacy: ReserveItems (Idempotency-Key)

    alt Rezerwacja udana
        Pharmacy-->>API: ReservationId, ExpiresAt
        API->>DB: Reservation = Confirmed, Order = PendingPayment
        API->>DB: Create Payment = Pending (IdempotencyKey)
        API->>Payment: CreatePayment(PaymentId, Amount) (Idempotency-Key)
        Payment-->>API: PaymentUrl, ExternalPaymentId
        API->>DB: Save ExternalPaymentId
        API-->>Customer: PaymentUrl, TrackingToken

        Customer->>Payment: Complete payment
        Payment->>API: Payment webhook
        API->>API: Verify signature
        API->>DB: Insert WebhookInbox (Source, ExternalEventId)
        API-->>Payment: HTTP 200

        Worker->>DB: Claim WebhookInbox
        Worker->>Worker: Verify payment ID, amount, currency

        alt Płatność udana
            Worker->>DB: Payment = Succeeded, Order = Paid, Outbox SubmitOrder (1 transakcja)
            Worker->>DB: Claim Outbox
            Worker->>Pharmacy: SubmitOrder
            Pharmacy-->>Worker: OrderAccepted
            Worker->>DB: Order = SubmittedToPharmacy

            Pharmacy->>API: OrderReadyForPickup webhook
            API->>DB: Insert WebhookInbox
            Worker->>DB: Order = ReadyForPickup, Delivery = Requested, Outbox CreateDelivery
            Worker->>Courier: CreateDelivery (Idempotency-Key)
            Courier-->>Worker: ExternalDeliveryId
            Worker->>DB: Delivery = Assigned

            Courier->>API: Status webhooks (PickedUp, Delivered)
            API->>DB: Insert WebhookInbox
            Worker->>DB: Order = InDelivery, then Delivered

        else Płatność nieudana
            Worker->>DB: Payment = Failed (Order pozostaje PendingPayment)
        end

    else Rezerwacja nieudana
        Pharmacy-->>API: ReservationFailed
        API->>DB: Reservation = Failed, Order = Canceled
        API-->>Customer: Order rejected
    end

    Note over Worker,Pharmacy: Rezerwacja wygasła bez płatności - ReleaseReservation, Order = Expired
```

### 4.11. Diagram stanów zamówienia

```mermaid
stateDiagram-v2
    [*] --> Reserving

    Reserving --> PendingPayment : rezerwacja potwierdzona
    Reserving --> Canceled : rezerwacja nieudana

    PendingPayment --> Paid : płatność potwierdzona
    PendingPayment --> Expired : rezerwacja wygasła bez płatności
    PendingPayment --> Canceled : anulowanie przez klienta

    Paid --> SubmittedToPharmacy : apteka przyjęła zamówienie
    SubmittedToPharmacy --> ReadyForPickup : zamówienie przygotowane
    ReadyForPickup --> InDelivery : kurier odebrał przesyłkę
    InDelivery --> Delivered : dostarczono

    Expired --> Refunding : spóźniona płatność
    Paid --> Refunding : nie udało się ponowić rezerwacji
    SubmittedToPharmacy --> Refunding : apteka nie zrealizowała zamówienia
    ReadyForPickup --> Refunding : nie udało się zamówić kuriera
    InDelivery --> Refunding : doręczenie nieudane lub dostawa anulowana

    Refunding --> Refunded : zwrot potwierdzony

    Delivered --> [*]
    Canceled --> [*]
    Expired --> [*]
    Refunded --> [*]
```

| Status | Znaczenie |
|---|---|
| `Reserving` | Zamówienie utworzone, trwa rezerwacja w aptece. |
| `PendingPayment` | Produkty zarezerwowane, oczekiwanie na płatność. Możliwe wielokrotne próby płatności. |
| `Paid` | Płatność potwierdzona webhookiem. |
| `SubmittedToPharmacy` | Apteka przyjęła zamówienie do realizacji. |
| `ReadyForPickup` | Zamówienie gotowe do odbioru, zamawianie kuriera. |
| `InDelivery` | Kurier odebrał przesyłkę. |
| `Delivered` | Zamówienie dostarczone (stan końcowy). |
| `Canceled` | Zamówienie anulowane przed płatnością (stan końcowy). |
| `Expired` | Rezerwacja wygasła bez płatności (stan końcowy, chyba że nadejdzie spóźniona płatność). |
| `Refunding` | Trwa zwrot płatności. |
| `Refunded` | Płatność zwrócona (stan końcowy). |

Przejście `ReadyForPickup → Refunding` następuje dopiero po wyczerpaniu ponowień lub decyzji operatora (patrz 8.3).

---

## 5. Model danych

Poniższy model przedstawia dane przechowywane w lokalnej bazie SQL Server. Nie obejmuje wewnętrznych danych apteki, operatora płatności ani przewoźnika.

### 5.1. Zasady modelu

1. Jedno zamówienie jest przypisane do jednej apteki.
2. Dane produktów, cen, kupującego, odbiorcy i faktury są zapisywane jako snapshot. Zmiany w katalogu lub danych klienta nie wpływają na historyczne zamówienia.
3. Dane kupującego, odbiorcy i faktury są modelowane jako **value objects** (bez własnych identyfikatorów) i przechowywane w osobnej tabeli `OrderPersonalData` (patrz 5.4).
4. `Reservation` jest lokalnym odwzorowaniem rezerwacji, a nie źródłem prawdy o dostępności.
5. Jedno zamówienie może posiadać wiele prób płatności, zwrotów i zleceń dostawy.
6. Każda zmiana statusu zamówienia jest zapisywana w `OrderStatusHistory` w tej samej transakcji. `Order.Version` służy do optymistycznej kontroli współbieżności pomiędzy API i Background Workerem.
7. `WebhookInbox` obsługuje zdarzenia przychodzące, a `OutboxMessage` zdarzenia wychodzące. Tabele te nie mają relacji z encjami domenowymi.
8. Dane tymczasowe — koszyk i bieżąca lokalizacja kuriera — są przechowywane wyłącznie w Redis (patrz 5.12).
9. `CustomerId` nie wskazuje na lokalną encję klienta. Identyfikator pochodzi z zewnętrznego mechanizmu uwierzytelniania.
10. Wartości pochodne na poziomie pozycji (`OrderItem`) nie są przechowywane — wartość pozycji wynika z `UnitPrice * Quantity`. Na poziomie zamówienia (`Order`) przechowywane są kwoty `ItemsAmount`, `DeliveryFee` i `TotalAmount`, ponieważ są to kwoty zatwierdzone przez klienta i wymagane do weryfikacji kwoty w webhooku płatności.

### 5.2. Pharmacy

Lokalne odwzorowanie apteki. Nie przechowuje danych magazynowych ani informacji o produktach.

| Pole          | Typ              | Opis                                                              |
| ------------- | ---------------- | ----------------------------------------------------------------- |
| Id            | Guid             | Identyfikator apteki.                                             |
| Name          | string           | Nazwa apteki.                                                     |
| Provider      | PharmacyProvider | Typ integracji, określa implementację `IPharmacyClient`.          |
| ExternalId    | string           | Identyfikator apteki w systemie zewnętrznym.                      |
| PickupAddress | Address          | Adres odbioru przesyłek przez kuriera.                            |
| IsActive      | bool             | Informacja, czy apteka jest aktywna i może przyjmować zamówienia. |

Pole `Provider` służy do wyboru implementacji interfejsu `IPharmacyClient`, np.:

- `ProviderA` → `ProviderAPharmacyClient`
- `ProviderB` → `ProviderBPharmacyClient`

Dzięki temu logika biznesowa pozostaje niezależna od szczegółów poszczególnych integracji.

### 5.3. Order

Centralna encja modelu.

| Pole                   | Typ         | Opis                                                                    |
| ---------------------- | ----------- | ----------------------------------------------------------------------- |
| Id                     | Guid        | Identyfikator zamówienia. Pełni rolę biznesowego identyfikatora korelacyjnego. |
| PharmacyId             | Guid        | Identyfikator apteki realizującej zamówienie.                           |
| CustomerId             | Guid?       | Identyfikator zalogowanego klienta, jeśli dotyczy.                      |
| Status                 | OrderStatus | Aktualny status zamówienia (patrz 4.11).                                |
| ItemsAmount            | decimal     | Wartość produktów brutto.                                               |
| DeliveryFee            | decimal     | Koszt dostawy brutto.                                                   |
| TotalAmount            | decimal     | Łączna kwota do zapłaty (`ItemsAmount + DeliveryFee`).                  |
| Currency               | string      | Waluta zamówienia (ISO 4217).                                           |
| IdempotencyKey         | string      | Wartość nagłówka `Idempotency-Key` z żądania `POST /orders`. Unikalny.  |
| TrackingTokenHash      | string      | Skrót tokenu śledzenia zamówienia (patrz 9.3).                          |
| TrackingTokenExpiresAt | DateTime    | Data wygaśnięcia tokenu śledzenia.                                      |
| CancellationReason     | string?     | Przyczyna anulowania, wygaśnięcia lub zwrotu.                           |
| Version                | int         | Wersja rekordu (optymistyczna kontrola współbieżności).                 |
| CreatedAt              | DateTime    | Data utworzenia.                                                        |
| UpdatedAt              | DateTime    | Data ostatniej aktualizacji.                                            |

`TotalAmount` jest przechowywany mimo możliwości wyliczenia, ponieważ stanowi kwotę zatwierdzoną przez klienta i weryfikowaną w webhooku płatności.

### 5.4. OrderPersonalData

Dane osobowe związane z zamówieniem, wydzielone z tabeli `Order` w celu kontroli dostępu i łatwej anonimizacji. Relacja 1:1 z `Order`, kluczem głównym jest `OrderId`. W EF Core tabela jest mapowana jako owned types encji `Order`.

| Pole      | Typ              | Opis                                 |
| --------- | ---------------- | ------------------------------------ |
| OrderId   | Guid             | Identyfikator zamówienia (PK, FK).   |
| Buyer     | CustomerDetails  | Dane kupującego.                     |
| Recipient | DeliveryDetails  | Dane odbiorcy i adres dostawy.       |
| Invoice   | InvoiceDetails?  | Opcjonalne dane do faktury.          |

#### 5.4.1. Value objects

**Address**

| Pole            | Typ     | Opis              |
| --------------- | ------- | ----------------- |
| Street          | string  | Ulica.            |
| BuildingNumber  | string  | Numer budynku.    |
| ApartmentNumber | string? | Numer lokalu.     |
| PostalCode      | string  | Kod pocztowy.     |
| City            | string  | Miejscowość.      |
| CountryCode     | string  | Kod kraju.        |

**CustomerDetails** (kupujący)

| Pole        | Typ    | Opis            |
| ----------- | ------ | --------------- |
| FirstName   | string | Imię.           |
| LastName    | string | Nazwisko.       |
| Email       | string | Adres e-mail.   |
| PhoneNumber | string | Numer telefonu. |

**DeliveryDetails** (odbiorca)

| Pole                 | Typ     | Opis                          |
| -------------------- | ------- | ----------------------------- |
| FirstName            | string  | Imię odbiorcy.                |
| LastName             | string  | Nazwisko odbiorcy.            |
| PhoneNumber          | string  | Numer telefonu odbiorcy.      |
| Address              | Address | Adres dostawy.                |
| DeliveryInstructions | string? | Dodatkowe instrukcje dostawy. |

Kupujący i odbiorca mogą być różnymi osobami, dlatego dane odbiorcy nie są automatycznie utożsamiane z danymi kupującego.

**InvoiceDetails**

| Pole                    | Typ     | Opis                                   |
| ----------------------- | ------- | -------------------------------------- |
| FirstName               | string? | Imię (faktura na osobę prywatną).      |
| LastName                | string? | Nazwisko (faktura na osobę prywatną).  |
| CompanyName             | string? | Nazwa firmy.                           |
| TaxIdentificationNumber | string? | Numer identyfikacji podatkowej.        |
| Address                 | Address | Adres do faktury.                      |

Wymagane jest podanie `CompanyName` i `TaxIdentificationNumber` (faktura na firmę) albo `FirstName` i `LastName` (faktura na osobę prywatną).

### 5.5. OrderItem

| Pole        | Typ     | Opis                                                 |
| ----------- | ------- | ---------------------------------------------------- |
| Id          | Guid    | Identyfikator pozycji.                               |
| OrderId     | Guid    | Identyfikator zamówienia.                            |
| ProductId   | string  | Identyfikator produktu w Pharmacy API.               |
| ProductName | string  | Snapshot nazwy produktu.                             |
| UnitPrice   | decimal | Cena jednostkowa brutto z chwili składania zamówienia. |
| VatRate     | decimal | Stawka VAT produktu (wymagana do faktury).           |
| Quantity    | int     | Zamówiona ilość.                                     |

Wartość pozycji jest wyliczana jako `UnitPrice * Quantity`.

`ProductId` jest identyfikatorem zewnętrznym. System nie przechowuje własnej kopii katalogu produktów.

### 5.6. Reservation

Lokalne odwzorowanie operacji rezerwacji wykonanej przez Pharmacy API.

| Pole                  | Typ               | Opis                                                             |
| --------------------- | ----------------- | ---------------------------------------------------------------- |
| Id                    | Guid              | Lokalny identyfikator rezerwacji.                                |
| OrderId               | Guid              | Identyfikator zamówienia.                                        |
| ExternalReservationId | string?           | Identyfikator rezerwacji zwrócony przez Pharmacy API.            |
| IdempotencyKey        | string            | Klucz zabezpieczający przed wielokrotnym utworzeniem rezerwacji. |
| Status                | ReservationStatus | Lokalnie odwzorowany status rezerwacji.                          |
| ExpiresAt             | DateTime?         | Czas wygaśnięcia rezerwacji.                                     |
| CreatedAt             | DateTime          | Data utworzenia.                                                 |
| UpdatedAt             | DateTime          | Data ostatniej aktualizacji.                                     |

Przy atomowej rezerwacji całego koszyka jedna encja `Reservation` reprezentuje całą operację. Jeżeli Pharmacy API nie obsługuje atomowej rezerwacji, system może utworzyć kilka rezerwacji dla jednego zamówienia.

### 5.7. ReservationItem

Pozycja zamówienia objęta konkretną operacją rezerwacji. Rezerwacja zawsze obejmuje pełną ilość z `OrderItem`.

| Pole                      | Typ                   | Opis                                             |
| ------------------------- | --------------------- | ------------------------------------------------ |
| Id                        | Guid                  | Identyfikator pozycji rezerwacji.                |
| ReservationId             | Guid                  | Identyfikator lokalnej rezerwacji.               |
| OrderItemId               | Guid                  | Identyfikator pozycji zamówienia.                |
| ExternalReservationItemId | string?               | Identyfikator pozycji rezerwacji w Pharmacy API. |
| Status                    | ReservationItemStatus | Status rezerwacji danej pozycji.                 |

Rozdzielenie `Reservation` i `ReservationItem` umożliwia obsługę zarówno atomowej rezerwacji całego koszyka, jak i rezerwacji pojedynczych pozycji w ramach Sagi. Pozwala określić, które pozycje zostały zarezerwowane i wymagają operacji kompensacyjnej.

### 5.8. Payment

Operacja płatnicza lub zwrot realizowany przez zewnętrznego operatora.

| Pole              | Typ           | Opis                                                            |
| ----------------- | ------------- | --------------------------------------------------------------- |
| Id                | Guid          | Identyfikator operacji.                                         |
| OrderId           | Guid          | Identyfikator zamówienia.                                       |
| Type              | PaymentType   | `Payment` lub `Refund`.                                         |
| ParentPaymentId   | Guid?         | Dla zwrotu: identyfikator zwracanej płatności.                  |
| ExternalPaymentId | string?       | Identyfikator operacji u operatora.                             |
| IdempotencyKey    | string        | Klucz zabezpieczający przed wielokrotnym utworzeniem operacji.  |
| Status            | PaymentStatus | Status operacji.                                                |
| Amount            | decimal       | Kwota.                                                          |
| Currency          | string        | Waluta.                                                         |
| FailureReason     | string?       | Przyczyna niepowodzenia zwrócona przez operatora.               |
| CreatedAt         | DateTime      | Data utworzenia.                                                |
| UpdatedAt         | DateTime      | Data aktualizacji.                                              |

Jedno zamówienie może posiadać wiele prób płatności (np. po nieudanej pierwszej próbie) oraz zwroty.

Dane kart płatniczych nie są przechowywane w systemie.

### 5.9. Delivery

Zlecenie dostawy przekazane do zewnętrznego przewoźnika.

| Pole               | Typ            | Opis                                                       |
| ------------------ | -------------- | ---------------------------------------------------------- |
| Id                 | Guid           | Identyfikator dostawy.                                     |
| OrderId            | Guid           | Identyfikator zamówienia.                                  |
| ExternalDeliveryId | string?        | Identyfikator dostawy u przewoźnika.                       |
| IdempotencyKey     | string         | Klucz zabezpieczający przed wielokrotnym zamówieniem kuriera. |
| Status             | DeliveryStatus | Status dostawy.                                            |
| CourierReference   | string?        | Identyfikator kuriera u przewoźnika.                       |
| TrackingUrl        | string?        | Link do śledzenia przesyłki.                               |
| HandoverCode       | string?        | Kod odbioru przekazywany odbiorcy i przewoźnikowi.         |
| PickedUpAt         | DateTime?      | Data odbioru przesyłki z apteki.                           |
| DeliveredAt        | DateTime?      | Data dostarczenia.                                         |
| CreatedAt          | DateTime       | Data utworzenia.                                           |
| UpdatedAt          | DateTime       | Data ostatniej aktualizacji.                               |

Relacja jeden-do-wielu z `Order` umożliwia ponowne zamówienie kuriera po nieudanym zleceniu.

### 5.10. OrderStatusHistory

Historia zmian statusu zamówienia, tworzona w tej samej transakcji co zmiana statusu.

| Pole           | Typ          | Opis                                   |
| -------------- | ------------ | -------------------------------------- |
| Id             | Guid         | Identyfikator wpisu historii.          |
| OrderId        | Guid         | Identyfikator zamówienia.              |
| PreviousStatus | OrderStatus? | Poprzedni status.                      |
| NewStatus      | OrderStatus  | Nowy status.                           |
| ChangedAt      | DateTime     | Data zmiany statusu.                   |
| Reason         | string?      | Przyczyna zmiany.                      |
| TraceId        | string?      | Identyfikator śladu technicznego.      |

Historia pozwala odtworzyć przebieg realizacji zamówienia i diagnozować nieoczekiwane przejścia stanów.

### 5.11. Tabele infrastrukturalne

#### 5.11.1. OutboxMessage

Wspiera wzorzec Transactional Outbox (patrz 8.2).

| Pole          | Typ                 | Opis                                                          |
| ------------- | ------------------- | ------------------------------------------------------------- |
| Id            | Guid                | Identyfikator wiadomości.                                     |
| AggregateId   | Guid                | Identyfikator obiektu biznesowego, którego dotyczy zdarzenie. |
| EventType     | string              | Typ zdarzenia.                                                |
| Payload       | string              | Dane zdarzenia.                                               |
| Status        | ProcessingStatus    | Status przetwarzania.                                         |
| CreatedAt     | DateTime            | Data utworzenia.                                              |
| ProcessedAt   | DateTime?           | Data zakończenia przetwarzania.                               |
| NextAttemptAt | DateTime?           | Termin kolejnej próby.                                        |
| LockedUntil   | DateTime?           | Czas blokady wiadomości przez instancję Workera.              |
| RetryCount    | int                 | Liczba prób przetwarzania.                                    |
| LastError     | string?             | Informacja o ostatnim błędzie.                                |
| TraceId       | string?             | Identyfikator śladu technicznego (kontynuacja śladu w Workerze). |

#### 5.11.2. WebhookInbox

Powiadomienia otrzymane z Pharmacy API, Payment Provider API i Courier API (z wyjątkiem lokalizacji kuriera, patrz 4.7).

| Pole            | Typ              | Opis                                           |
| --------------- | ---------------- | ---------------------------------------------- |
| Id              | Guid             | Lokalny identyfikator zdarzenia.               |
| Source          | string           | System, z którego pochodzi zdarzenie.          |
| ExternalEventId | string           | Identyfikator zdarzenia nadany przez dostawcę. |
| EventType       | string           | Typ zdarzenia.                                 |
| Payload         | string           | Oryginalna treść powiadomienia.                |
| Status          | ProcessingStatus | Status przetwarzania.                          |
| ReceivedAt      | DateTime         | Data otrzymania powiadomienia.                 |
| ProcessedAt     | DateTime?        | Data zakończenia przetwarzania.                |
| NextAttemptAt   | DateTime?        | Termin kolejnej próby.                         |
| LockedUntil     | DateTime?        | Czas blokady wpisu przez instancję Workera.    |
| RetryCount      | int              | Liczba prób przetwarzania.                     |
| LastError       | string?          | Informacja o ostatnim błędzie.                 |

Kombinacja `Source` i `ExternalEventId` posiada ograniczenie unikalności, co pozwala odrzucić powtórnie dostarczone zdarzenia. Webhook jest zapisywany dopiero po weryfikacji podpisu.

`OutboxMessage` i `WebhookInbox` nie mają relacji z `Order`: `AggregateId` może wskazywać różne obiekty biznesowe, a zdarzenia przychodzące nie zawsze można przypisać do zamówienia w momencie otrzymania.

### 5.12. Dane w Redis

| Klucz | Zawartość | Czas życia |
|---|---|---|
| `cart:{CustomerId lub GuestSessionId}` | `PharmacyId` oraz lista par `ProductId` → `Quantity`. | TTL odnawiany przy każdej modyfikacji. |
| `courier-location:{DeliveryId}` | `Latitude`, `Longitude`, `Timestamp`. | Do zakończenia dostawy. |

### 5.13. Typy wyliczeniowe

| Typ | Wartości |
|---|---|
| `OrderStatus` | `Reserving`, `PendingPayment`, `Paid`, `SubmittedToPharmacy`, `ReadyForPickup`, `InDelivery`, `Delivered`, `Canceled`, `Expired`, `Refunding`, `Refunded` |
| `ReservationStatus` | `Pending`, `Confirmed`, `Failed`, `Released`, `Expired`, `Consumed` |
| `ReservationItemStatus` | `Pending`, `Reserved`, `Failed`, `Released` |
| `PaymentType` | `Payment`, `Refund` |
| `PaymentStatus` | `Pending`, `Succeeded`, `Failed`, `Canceled` |
| `DeliveryStatus` | `Requested`, `Assigned`, `PickedUp`, `Delivered`, `Failed`, `Canceled` |
| `ProcessingStatus` | `Pending`, `Processing`, `Processed`, `Failed` |
| `PharmacyProvider` | Lista obsługiwanych integracji, np. `ProviderA`, `ProviderB` |

`ReservationStatus.Consumed` oznacza, że rezerwacja została wykorzystana do realizacji zamówienia przez aptekę. `ProcessingStatus.Failed` oznacza wpis, który przekroczył limit prób i wymaga interwencji operatora.

W przyszłości, w przypadku obsługi jednego zamówienia realizowanego przez wiele aptek, model będzie wymagał wprowadzenia encji pośredniej, np. `OrderFulfillment`, reprezentującej część zamówienia realizowaną przez konkretną aptekę.

---

## 6. Diagram ERD

### 6.1. Encje domenowe

Typ `Address` oznacza grupę kolumn: `Street`, `BuildingNumber`, `ApartmentNumber`, `PostalCode`, `City`, `CountryCode`. Value objects w `OrderPersonalData` są przedstawione jako grupy kolumn z prefiksem.

```mermaid
erDiagram
    Pharmacy ||--o{ Order : realizuje

    Order ||--|{ OrderItem : zawiera
    Order ||--|| OrderPersonalData : ma
    Order ||--o{ Reservation : ma
    Order ||--o{ Payment : ma
    Order ||--o{ Delivery : ma
    Order ||--o{ OrderStatusHistory : zapisuje

    Reservation ||--|{ ReservationItem : zawiera
    OrderItem ||--o{ ReservationItem : zarezerwowane_jako

    Payment ||--o{ Payment : zwrot

    Pharmacy {
        Guid Id PK
        string Name
        string Provider
        string ExternalId
        Address PickupAddress
        bool IsActive
    }

    Order {
        Guid Id PK
        Guid PharmacyId FK
        Guid CustomerId
        string Status
        decimal ItemsAmount
        decimal DeliveryFee
        decimal TotalAmount
        string Currency
        string IdempotencyKey UK
        string TrackingTokenHash
        DateTime TrackingTokenExpiresAt
        string CancellationReason
        int Version
        DateTime CreatedAt
        DateTime UpdatedAt
    }

    OrderPersonalData {
        Guid OrderId PK, FK
        string Buyer_FirstName
        string Buyer_LastName
        string Buyer_Email
        string Buyer_PhoneNumber
        string Recipient_FirstName
        string Recipient_LastName
        string Recipient_PhoneNumber
        Address Recipient_Address
        string Recipient_DeliveryInstructions
        string Invoice_FirstName
        string Invoice_LastName
        string Invoice_CompanyName
        string Invoice_TaxIdentificationNumber
        Address Invoice_Address
    }

    OrderItem {
        Guid Id PK
        Guid OrderId FK
        string ProductId
        string ProductName
        decimal UnitPrice
        decimal VatRate
        int Quantity
    }

    Reservation {
        Guid Id PK
        Guid OrderId FK
        string ExternalReservationId
        string IdempotencyKey UK
        string Status
        DateTime ExpiresAt
        DateTime CreatedAt
        DateTime UpdatedAt
    }

    ReservationItem {
        Guid Id PK
        Guid ReservationId FK
        Guid OrderItemId FK
        string ExternalReservationItemId
        string Status
    }

    Payment {
        Guid Id PK
        Guid OrderId FK
        string Type
        Guid ParentPaymentId FK
        string ExternalPaymentId
        string IdempotencyKey UK
        string Status
        decimal Amount
        string Currency
        string FailureReason
        DateTime CreatedAt
        DateTime UpdatedAt
    }

    Delivery {
        Guid Id PK
        Guid OrderId FK
        string ExternalDeliveryId
        string IdempotencyKey UK
        string Status
        string CourierReference
        string TrackingUrl
        string HandoverCode
        DateTime PickedUpAt
        DateTime DeliveredAt
        DateTime CreatedAt
        DateTime UpdatedAt
    }

    OrderStatusHistory {
        Guid Id PK
        Guid OrderId FK
        string PreviousStatus
        string NewStatus
        DateTime ChangedAt
        string Reason
        string TraceId
    }
```

### 6.2. Tabele infrastrukturalne

```mermaid
erDiagram
    OutboxMessage {
        Guid Id PK
        Guid AggregateId
        string EventType
        string Payload
        string Status
        DateTime CreatedAt
        DateTime ProcessedAt
        DateTime NextAttemptAt
        DateTime LockedUntil
        int RetryCount
        string LastError
        string TraceId
    }

    WebhookInbox {
        Guid Id PK
        string Source "UK złożony (Source, ExternalEventId)"
        string ExternalEventId "UK złożony (Source, ExternalEventId)"
        string EventType
        string Payload
        string Status
        DateTime ReceivedAt
        DateTime ProcessedAt
        DateTime NextAttemptAt
        DateTime LockedUntil
        int RetryCount
        string LastError
    }
```

Para `Source` + `ExternalEventId` stanowi jeden złożony klucz unikalny.

---

## 7. Integracje zewnętrzne

### 7.1. Pharmacy API

Odpowiada za:

- udostępnianie katalogu produktów, cen i stawek VAT;
- przekazywanie informacji o dostępności;
- atomową rezerwację produktów;
- zwalnianie rezerwacji;
- sprawdzanie statusu rezerwacji;
- przyjęcie zamówienia do realizacji;
- potwierdzenie gotowości zamówienia do odbioru.

Dostępność może być cache'owana w naszej aplikacji, ale ostateczna decyzja o rezerwacji należy do apteki.

### 7.2. Payment Provider API

Odpowiada za:

- inicjowanie płatności;
- przekierowanie klienta do operatora;
- przekazywanie informacji o wyniku płatności;
- obsługę zwrotów;
- udostępnianie statusu płatności (wykorzystywane przy uzgadnianiu stanu).

### 7.3. Courier API

Odpowiada za:

- zamawianie kuriera;
- anulowanie zlecenia dostawy;
- przekazywanie statusów dostawy;
- przekazywanie lokalizacji kuriera;
- potwierdzanie odbioru i dostarczenia przesyłki.

Wszystkie powiadomienia od dostawców muszą być weryfikowane pod względem autentyczności (podpis) i poprawności danych.

---

## 8. Niezawodność i obsługa błędów

### 8.1. Idempotencja

Integracje zewnętrzne mogą ponawiać żądania lub wysyłać wielokrotnie te same powiadomienia. Idempotentne muszą być:

- złożenie zamówienia — `Order.IdempotencyKey` z żądania klienta;
- rezerwacja — `Reservation.IdempotencyKey` przekazywany do Pharmacy API;
- inicjowanie płatności i zwrotu — `Payment.IdempotencyKey`;
- zamówienie kuriera — `Delivery.IdempotencyKey`;
- przetwarzanie webhooków — unikalność `Source` + `ExternalEventId` w `WebhookInbox`;
- przetwarzanie wiadomości Outbox — odbiorcy muszą tolerować wielokrotne dostarczenie.

**Nazewnictwo klucza idempotencji:**

| Kontekst | Nazwa | Przykład |
|---|---|---|
| Nagłówek HTTP (nasze API i wywołania zewnętrznych API) | `Idempotency-Key` | `POST /orders` z nagłówkiem `Idempotency-Key: 7f3c…` |
| Pole w modelu i kolumna w bazie danych | `IdempotencyKey` | `Order.IdempotencyKey`, `Payment.IdempotencyKey` |

- Dla `POST /orders` wartość nagłówka `Idempotency-Key` generuje klient, a system zapisuje ją w `Order.IdempotencyKey`.
- Dla wywołań zewnętrznych API wartość generuje system i zapisuje ją w polu `IdempotencyKey` odpowiedniej encji (`Reservation`, `Payment`, `Delivery`). Adapter przekazuje ją w nagłówku `Idempotency-Key` albo w mechanizmie wymaganym przez kontrakt dostawcy.

Klucz idempotencji jest zapisywany w bazie **przed** wywołaniem zewnętrznego API.

**Timeout nie oznacza niepowodzenia.** Operacja mogła zostać wykonana, a odpowiedź nie dotarła. Ponowienie musi wykorzystywać ten sam klucz idempotencji albo poprzedzać je sprawdzenie statusu operacji po identyfikatorze biznesowym. Nie wolno tworzyć kolejnej operacji z nowym kluczem.

### 8.2. Transactional Outbox i WebhookInbox

W przypadku operacji wymagających jednoczesnej aktualizacji danych biznesowych i wywołania systemu zewnętrznego istnieje ryzyko, że zapis do bazy zakończy się powodzeniem, a wywołanie nie zostanie wykonane.

Wzorzec Transactional Outbox eliminuje ten problem. W jednej transakcji SQL zapisywana jest zmiana biznesowa oraz rekord `OutboxMessage`. Background Worker odczytuje nieprzetworzone wpisy, wykonuje przypisane operacje i oznacza je jako przetworzone.

Analogicznie zdarzenia przychodzące są najpierw zapisywane w `WebhookInbox` (po weryfikacji podpisu), a API natychmiast odpowiada HTTP 200. Właściwe przetwarzanie wykonuje Background Worker. Dzięki temu czas odpowiedzi na webhook nie zależy od logiki biznesowej, a błędy przetwarzania mogą być ponawiane.

Przy wielu instancjach Workera wpisy są pobierane z blokadą (`LockedUntil` lub `UPDLOCK, READPAST`), aby ten sam wpis nie był przetwarzany równolegle. Gwarancja dostarczenia to *at-least-once*, dlatego odbiorcy muszą być idempotentni.

### 8.3. Saga i kompensacja

Proces zamówienia obejmuje kilka niezależnych systemów. Nie można zastosować jednej transakcji ACID obejmującej naszą bazę, aptekę, operatora płatności i przewoźnika. Stosowane jest podejście Saga z operacjami kompensacyjnymi, koordynowane przez moduł Order.

Jeżeli Pharmacy API nie wspiera atomowej rezerwacji całego koszyka, system rezerwuje pozycje pojedynczo (`ReservationItem`), a w przypadku niepowodzenia zwalnia wcześniej zarezerwowane pozycje.

| Problem | Działanie kompensacyjne |
|---|---|
| Rezerwacja nie powiodła się | Zamówienie przechodzi do `Canceled`. Przy rezerwacji pojedynczych pozycji system zwalnia pozycje już zarezerwowane w obrębie zamówienia. |
| Płatność nie powiodła się | Zamówienie pozostaje w `PendingPayment`. Klient może ponowić płatność do czasu wygaśnięcia rezerwacji. |
| Rezerwacja wygasła bez płatności | Zwolnienie rezerwacji, zamówienie przechodzi do `Expired`. |
| Płatność dotarła po wygaśnięciu rezerwacji | Ponowna próba rezerwacji. Jeśli niemożliwa — zwrot płatności (`Refunding`). |
| Apteka nie przygotowała zamówienia | Anulowanie realizacji i zwrot płatności. |
| Nie udało się zamówić kuriera | Ponowienie próby. Po wyczerpaniu prób — obsługa ręczna lub zwrot płatności. |
| Doręczenie nieudane lub dostawa anulowana | Zwrot towaru do apteki i zwrot płatności (patrz 4.8). |

### 8.4. Wygaśnięcie rezerwacji

Rezerwacje mają ograniczony czas ważności.

Background Worker okresowo wyszukuje zamówienia w stanie `PendingPayment`, których rezerwacje wygasły. System zwalnia rezerwację przez Pharmacy API, oznacza ją jako `Expired` i przenosi zamówienie do stanu `Expired`.

Operacja musi być idempotentna. System nie może zakładać, że lokalny status automatycznie odzwierciedla stan po stronie apteki.

### 8.5. Retry i Circuit Breaker

Dla integracji zewnętrznych stosowane są:

- timeouty (maksymalnie 5 s na wywołanie);
- ponawianie błędów przejściowych z exponential backoff;
- Circuit Breaker;
- ograniczenie liczby prób;
- oznaczanie trwale nieprzetwarzalnych operacji jako `Failed` oraz generowanie alertów wymagających interwencji operatora.

Ponawiane są wyłącznie błędy techniczne (problemy sieciowe, timeouty, chwilowa niedostępność usługi). Błędy biznesowe — brak dostępności produktu, odrzucenie płatności, błędy walidacji — nie są ponawiane automatycznie.

### 8.6. Uzgadnianie stanu

Aby spełnić wymaganie NFR-04, Background Worker okresowo (np. co minutę) wyszukuje operacje, które pozostają w stanie przejściowym dłużej niż oczekiwano — rezerwacje `Pending`, płatności `Pending`, zamówienia `SubmittedToPharmacy` lub dostawy `Requested` — i odpytuje odpowiednie API o ich aktualny status. Pozwala to wykryć zgubione webhooki oraz operacje, których wynik nie dotarł z powodu timeoutu.

---

## 9. Bezpieczeństwo i prywatność

### 9.1. Dane klientów

System ogranicza zakres zbieranych danych do informacji niezbędnych do realizacji zamówienia.

Dane osobowe kupującego, odbiorcy i faktury są przechowywane w tabeli `OrderPersonalData`, oddzielnie od danych zamówienia. Dostęp do nich jest kontrolowany na poziomie aplikacji, a wydzielenie ułatwia anonimizację po upływie okresu przechowywania.

Szczególną uwagę należy zwrócić na dane dotyczące produktów leczniczych, ponieważ historia zakupów może ujawniać informacje o zdrowiu klienta.

### 9.2. Dostęp kuriera

Kurier otrzymuje wyłącznie dane niezbędne do wykonania dostawy (patrz 4.6). Nie ma dostępu do:

- danych faktury;
- danych płatności;
- historii zamówień klienta;
- listy zakupionych produktów.

### 9.3. Śledzenie zamówienia

Dla niezalogowanych klientów śledzenie zamówienia jest dostępne za pomocą losowego tokenu, generowanego przy utworzeniu zamówienia i przekazywanego klientowi w linku do śledzenia. W bazie przechowywany jest wyłącznie skrót tokenu (`Order.TrackingTokenHash`).

Token:

- ma odpowiednią entropię (co najmniej 128 bitów);
- jest trudny do odgadnięcia;
- uprawnia wyłącznie do odczytu statusu zamówienia i lokalizacji kuriera;
- może zostać unieważniony przez wygenerowanie nowego tokenu;
- ma określony czas ważności (`TrackingTokenExpiresAt`).

Samo `OrderId` nie jest sekretem umożliwiającym dostęp do danych zamówienia.

### 9.4. Płatności

System nie przechowuje danych kart płatniczych. Obsługa danych płatniczych należy do operatora spełniającego odpowiednie wymagania bezpieczeństwa.

---

## 10. Wdrożenie i obserwowalność

### 10.1. Wdrożenie

Proponowany zestaw technologii:

| Element | Technologia |
|---|---|
| Backend | ASP.NET Core |
| Baza danych | SQL Server |
| ORM | Entity Framework Core |
| Koszyk, lokalizacja kuriera, SignalR backplane | Redis |
| Aktualizacje w czasie rzeczywistym | SignalR |
| Konteneryzacja | Docker |
| Monitoring | OpenTelemetry + system monitoringu/logowania |

API i Background Worker są wdrażane jako osobne procesy, korzystające z tego samego kodu i wspólnej bazy danych.

Kubernetes może być rozważony w przypadku większych wymagań dotyczących skalowania i dostępności. Nie jest konieczny jako warunek rozpoczęcia projektu.

### 10.2. Skalowanie

- Instancje API są bezstanowe i mogą być skalowane horyzontalnie.
- SignalR wykorzystuje Redis jako backplane, dzięki czemu komunikat opublikowany przez dowolną instancję API lub Workera trafia do klienta połączonego z inną instancją.
- Wiele instancji Background Workera może działać równolegle dzięki blokowaniu wpisów Outbox i WebhookInbox (patrz 8.2).

### 10.3. Monitoring

Należy monitorować m.in.:

- liczbę utworzonych zamówień;
- liczbę nieudanych rezerwacji;
- czas odpowiedzi Pharmacy API;
- liczbę nieudanych płatności;
- liczbę zamówień, które przeszły do stanu `Expired` lub `Refunding`;
- czas od opłacenia zamówienia do przygotowania go przez aptekę;
- liczbę nieudanych zleceń kurierskich;
- liczbę i czas oczekiwania nieprzetworzonych wpisów Outbox i WebhookInbox;
- liczbę wpisów w stanie `Failed`;
- liczbę rozbieżności wykrytych przez proces uzgadniania stanu.

Wszystkie logi zawierają `OrderId` (jeśli jest znane) oraz `TraceId`, co umożliwia prześledzenie całego procesu.

---

## 11. Ryzyka i kompromisy architektoniczne

| Ryzyko | Proponowane rozwiązanie |
|---|---|
| Pharmacy API nie obsługuje atomowej rezerwacji | Wymagać takiego kontraktu lub stosować rezerwacje pojedynczych pozycji z kompensacją. |
| Timeout podczas wywołania zewnętrznego API | Ponowienie z tym samym kluczem idempotencji i sprawdzenie statusu operacji. |
| Nieaktualna informacja o dostępności | Ostateczna walidacja podczas rezerwacji w aptece. |
| Zgubiony lub opóźniony webhook | WebhookInbox, idempotentne przetwarzanie i uzgadnianie stanu. |
| Wygaśnięcie rezerwacji podczas płatności | Odpowiednia długość TTL, stan `Expired` i obsługa spóźnionych płatności. |
| Awaria operatora kurierskiego | Retry, Circuit Breaker i możliwość ręcznej obsługi. |
| Utrata zdarzenia pomiędzy zapisem w bazie a wywołaniem zewnętrznym | Transactional Outbox. |
| Wielokrotne przetworzenie zdarzenia | Idempotentni konsumenci i unikalne identyfikatory zdarzeń. |
| Ujawnienie danych klienta | Minimalizacja danych, wydzielona tabela danych osobowych i kontrola dostępu. |
| Przewoźnik nie udostępnia webhooków lub lokalizacji na żywo | Odpytywanie API przez Workera; w ostateczności tylko status i `TrackingUrl` (4.7). |
| Nieobecność odbiorcy | Ponowna próba doręczenia, a następnie zwrot do apteki i zwrot płatności (4.8). |
| Wydanie przesyłki niewłaściwej osobie | Kod odbioru weryfikowany przez kuriera (4.8). |
| Ograniczenia prawne sprzedaży leków bez recepty | Weryfikacja limitów przez aptekę podczas rezerwacji (założenie 19). |

---

## 12. Decyzje architektoniczne (ADR)

### ADR-001: Modularny monolit zamiast mikroserwisów

**Decyzja**
System zostanie zaimplementowany jako modularny monolit oparty na ASP.NET Core.

**Uzasadnienie**
Proces biznesowy jest stosunkowo spójny i nie wymaga niezależnego wdrażania poszczególnych obszarów funkcjonalnych. Modularny monolit pozwala ograniczyć złożoność operacyjną i koszty utrzymania przy zachowaniu wyraźnego podziału odpowiedzialności między modułami.

**Rozważane alternatywy**
Mikroserwisy — odrzucone ze względu na koszt operacyjny (wdrożenia, komunikacja sieciowa, rozproszone transakcje) nieuzasadniony obecną skalą. Granice modułów pozwalają na ich późniejsze wydzielenie.

---

### ADR-002: Pharmacy API jako źródło prawdy dla dostępności i rezerwacji

**Decyzja**
System nie posiada bezpośredniego dostępu do bazy danych apteki i komunikuje się wyłącznie poprzez Pharmacy API.

**Uzasadnienie**
Apteka odpowiada za stany magazynowe i rezerwacje. Unikamy powielania logiki biznesowej i problemów z synchronizacją danych.

**Rozważane alternatywy**
Lokalna kopia stanów magazynowych synchronizowana z apteką — odrzucona, ponieważ każde opóźnienie synchronizacji grozi sprzedażą niedostępnego towaru. Lokalny cache służy wyłącznie do prezentacji orientacyjnej dostępności.

---

### ADR-003: Adaptery integracyjne dla systemów zewnętrznych

**Decyzja**
Integracje są realizowane przez dedykowane adaptery (`IPharmacyClient`, `IPaymentClient`, `ICourierClient`).

**Uzasadnienie**
Oddzielenie logiki biznesowej od szczegółów integracji ułatwia dodawanie i wymianę dostawców. Ma to szczególne znaczenie, ponieważ przewoźnik nie jest narzucony, a apteki mogą mieć różne API.

**Rozważane alternatywy**
Bezpośrednie użycie SDK dostawców w logice biznesowej — odrzucone, ponieważ wiąże model domenowy z konkretnym dostawcą i utrudnia testowanie.

---

### ADR-004: Saga i operacje kompensacyjne

**Decyzja**
Proces zamówienia jest realizowany jako Saga koordynowana przez moduł Order (patrz 8.3).

**Uzasadnienie**
Nie istnieje transakcja obejmująca wszystkie systemy zewnętrzne. Kompensacje pozwalają zachować spójność procesu biznesowego.

**Rozważane alternatywy**
Transakcje rozproszone (2PC) — niemożliwe, bo systemy zewnętrzne ich nie wspierają. Saga oparta na brokerze wiadomości (choreografia) — odłożona do czasu wydzielenia modułów, ponieważ w monolicie orkiestracja przez moduł Order jest prostsza i łatwiejsza do śledzenia.

---

### ADR-005: Idempotencja operacji integracyjnych

**Decyzja**
Wszystkie operacje tworzące zasoby w systemach zewnętrznych oraz przetwarzanie zdarzeń są idempotentne (patrz 8.1).

**Uzasadnienie**
Systemy zewnętrzne mogą wielokrotnie dostarczać te same żądania lub powiadomienia.

**Rozważane alternatywy**
Gwarancja *exactly-once* — w praktyce nieosiągalna w komunikacji z systemami zewnętrznymi. *At-least-once* w połączeniu z idempotencją daje ten sam efekt biznesowy.

---

### ADR-006: Retry wyłącznie dla błędów przejściowych

**Decyzja**
Integracje wykorzystują retry z exponential backoff wyłącznie dla błędów technicznych (patrz 8.5).

**Uzasadnienie**
Większość błędów integracyjnych ma charakter przejściowy, natomiast ponawianie błędów biznesowych nie zmieni ich wyniku.

**Rozważane alternatywy**
Brak automatycznych ponowień (zwracanie błędu klientowi) — odrzucone, bo przenosi problem na klienta i obniża konwersję. Bezwarunkowe ponawianie wszystkich błędów — odrzucone, bo zwiększa obciążenie dostawców i opóźnia informację o błędzie biznesowym.

---

### ADR-007: Redis i SignalR do śledzenia dostawy

**Decyzja**
Bieżąca lokalizacja kuriera jest przechowywana w Redis i udostępniana klientowi przez SignalR z backplane'em Redis.

**Uzasadnienie**
Szybki odczyt aktualnej pozycji i przekazywanie aktualizacji w czasie rzeczywistym bez odpytywania systemu, przy zachowaniu możliwości skalowania horyzontalnego.

**Rozważane alternatywy**
Polling przez klienta — prostszy, ale przy 10 000 aktywnych klientów i odświeżaniu co kilka sekund generuje duży ruch i nie spełnia NFR-07. Server-Sent Events — wystarczające (komunikacja jednokierunkowa), ale SignalR zapewnia automatyczny wybór transportu, backplane Redis i grupy klientów bez dodatkowej implementacji. Zapis lokalizacji w SQL Server — zbędny, bo wartość ma tylko ostatnia pozycja.

---

### ADR-008: Dane zamówienia jako snapshot w postaci value objects

**Decyzja**
Dane produktów, kupującego, odbiorcy i faktury są zapisywane w zamówieniu jako snapshot. Dane osobowe są modelowane jako value objects i przechowywane w tabeli `OrderPersonalData`.

**Uzasadnienie**
Zmiany w katalogu lub danych klienta nie mogą wpływać na historyczne zamówienia. Value objects eliminują zbędne encje z własnymi identyfikatorami, a wydzielona tabela upraszcza kontrolę dostępu i anonimizację.

**Rozważane alternatywy**
Referencje do profilu klienta i katalogu zamiast snapshotu — odrzucone, bo zmiana danych źródłowych zmieniałaby historię zamówień. Osobne encje z identyfikatorami dla każdej grupy danych — odrzucone jako zbędna złożoność dla danych w relacji 1:1.

---

### ADR-009: Koszyk wyłącznie w Redis

**Decyzja**
Koszyk jest przechowywany w Redis i zawiera jedynie identyfikatory produktów oraz ilości.

**Uzasadnienie**
Koszyk jest danymi tymczasowymi i nie jest źródłem prawdy o cenach ani dostępności. Przechowywanie go w SQL Server nie daje korzyści, a zwiększa obciążenie bazy.

**Rozważane alternatywy**
Koszyk w SQL Server — trwały, ale niepotrzebnie obciąża bazę transakcyjną. Koszyk wyłącznie po stronie klienta (local storage) — prostszy, ale uniemożliwia kontynuację na innym urządzeniu po zalogowaniu.

---

### ADR-010: Asynchroniczne przetwarzanie webhooków

**Decyzja**
Webhooki (z wyjątkiem lokalizacji kuriera) są po weryfikacji podpisu zapisywane w `WebhookInbox` i przetwarzane przez Background Worker.

**Uzasadnienie**
Szybka odpowiedź dla dostawcy, odporność na duplikaty i możliwość ponawiania przetwarzania bez utraty zdarzeń.

**Rozważane alternatywy**
Synchroniczne przetwarzanie w żądaniu webhooka — prostsze, ale błąd lub długie przetwarzanie powoduje timeout po stronie dostawcy i ponowne dostarczenia, a niepowodzenie nie zostawia śladu umożliwiającego ponowienie.

---

## 13. Zakres przykładowej implementacji

TODO

---

## 14. Możliwe rozszerzenia

W kolejnych etapach system można rozbudować o:

- obsługę wielu aptek w jednym zamówieniu;
- obsługę recept elektronicznych (z uwagi na ustawodawstwo bez opcji dostawy do domu);
- obsługę zwrotów i reklamacji.
