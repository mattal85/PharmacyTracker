# Projekt systemu dostawy produktów z apteki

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

1. System obsługuje jedną aptekę w ramach pojedynczego zamówienia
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

Skalowanie powinno być możliwe poprzez uruchamianie kolejnych instancji aplikacji.

#### NFR-04 Spójność

- Operacje rezerwacji, płatności i dostawy muszą być idempotentne.
- System nie może tworzyć duplikatów zamówień ani wielokrotnie przetwarzać tych samych zdarzeń.
- Maksymalny dopuszczalny czas rozbieżności pomiędzy stanem lokalnym a systemami zewnętrznymi wynosi 5 minut.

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
- Wszystkie logi związane z realizacją zamówienia powinny zawierać identyfikator korelacyjny umożliwiający prześledzenie całego procesu.

#### NFR-09 Odzyskiwanie po awarii

- RPO (Recovery Point Objective): 0 minut.
- RTO (Recovery Time Objective): 30 minut.

#### NFR-10 Utrzymywalność

Logika biznesowa powinna być podzielona na niezależne moduły umożliwiające ich rozwój, testowanie oraz ewentualne wydzielenie do osobnych usług w przyszłości.

---

## 3. Architektura wysokiego poziomu

### 3.1. Proponowane rozwiązanie

Proponuję rozpocząć od **modularnego monolitu** opartego na ASP.NET Core.
Na początkowym etapie nie ma wystarczających przesłanek do wprowadzenia architektury mikroserwisowej. Modularny monolit pozwala zachować wyraźne granice odpowiedzialności, jednocześnie ograniczając złożoność wdrożenia, utrzymania i monitorowania systemu.

Aplikacja może składać się z następujących elementów:
- **API** odpowiedzialnego za obsługę zamówień oraz integrację z Pharmacy API, Payment Provider API i Courier API.
- **Background Workera** odpowiedzialnego za wykonywanie zadań asynchronicznych, wygaszanie rezerwacji, przetwarzanie webhooków oraz ponawianie nieudanych operacji integracyjnych.
- **SQL Server** przechowującego dane zamówień, płatności, rezerwacji i dostaw.
- **Redis** przechowującego bieżącą lokalizację kuriera oraz inne dane tymczasowe wymagające szybkiego dostępu.
- **SignalR** wykorzystywanego do przekazywania klientowi aktualizacji statusu zamówienia i lokalizacji kuriera w czasie rzeczywistym.

Operacje tworzenia rezerwacji, inicjowania płatności oraz przetwarzania webhooków powinny wykorzystywać mechanizmy idempotencji, tak aby wielokrotne przetworzenie tego samego żądania nie powodowało utworzenia duplikatów rezerwacji, płatności lub zamówień. W przypadku integracji z Pharmacy API preferowanym rozwiązaniem jest wykorzystanie IdempotencyKey przekazywanego w każdym żądaniu tworzenia rezerwacji.
Dla błędów przejściowych, takich jak problemy sieciowe, chwilowa niedostępność usług zewnętrznych lub timeouty, należy stosować mechanizm retry z wykorzystaniem exponential backoff. Retry powinno być ograniczone do błędów technicznych. Błędy biznesowe, takie jak brak dostępności produktu lub odrzucenie płatności, nie powinny być automatycznie ponawiane.
Timeout podczas wywołania zewnętrznego API nie powinien być interpretowany jako niepowodzenie operacji. W takiej sytuacji system powinien wykorzystać ten sam IdempotencyKey lub sprawdzić status operacji przy użyciu identyfikatora biznesowego przed podjęciem kolejnej próby.

W przypadku gdy Pharmacy API nie wspiera atomowej rezerwacji całego koszyka, proces rezerwacji może zostać zrealizowany jako **Saga**. System rezerwuje produkty pojedynczo, a w przypadku niepowodzenia wykonuje operacje kompensacyjne zwalniające wcześniej utworzone rezerwacje. 
Ze względu na przyjętą architekturę modularnego monolitu koordynacja tego procesu może być realizowana przez warstwę aplikacyjną bez potrzeby stosowania brokera wiadomości.

W przyszłości, wraz ze wzrostem liczby zamówień lub wydzieleniem wybranych modułów do osobnych usług, można rozważyć wykorzystanie brokera wiadomości (np. RabbitMQ) do obsługi komunikacji zdarzeniowej oraz realizacji procesów **Saga** pomiędzy niezależnymi komponentami systemu.

### 3.2. Moduły logiczne


| Moduł | Odpowiedzialność |
|---------|---------|
| Catalog | Pobieranie i udostępnianie informacji o produktach oraz ich dostępności. |
| Cart | Zarządzanie koszykiem klienta przed złożeniem zamówienia. |
| Order | Tworzenie i obsługa zamówień oraz koordynacja procesu realizacji. |
| Reservation | Integracja z Pharmacy API oraz zarządzanie procesem rezerwacji produktów. |
| Payment | Integracja z operatorem płatności, obsługa płatności i webhooków. |
| Delivery | Integracja z operatorem kurierskim, obsługa dostawy oraz śledzenia przesyłki. |
| Notification | Wysyłanie powiadomień związanych ze zmianą stanu zamówienia i dostawy. |

Moduł **Order** pełni rolę koordynatora procesu biznesowego i odpowiada za przejścia pomiędzy kolejnymi etapami realizacji zamówienia.

Poszczególne moduły komunikują się poprzez kontrakty aplikacyjne i zdarzenia domenowe. Moduły nie powinny odwoływać się bezpośrednio do danych należących do innych modułów, nawet jeśli współdzielą tę samą bazę danych.

Takie podejście pozwala zachować wyraźne granice odpowiedzialności oraz ułatwia ewentualne wydzielenie wybranych modułów do osobnych usług w przyszłości.

### 3.3. Integracje zewnętrzne

System komunikuje się z trzema głównymi usługami:

- **Pharmacy API:** katalog, dostępność produktów, rezerwacje i przekazanie zamówienia do realizacji.
- **Payment Provider API:** inicjowanie płatności, odbieranie powiadomień o zmianie statusu płatności.
- **Courier API:** zamawianie kuriera, aktualizacje statusu dostawy i lokalizacja.

Każda integracja powinna być odizolowana za pomocą dedykowanego adaptera, np. `IPharmacyClient`, `IPaymentClient` i `ICourierClient`.

### 3.4. Diagram architektury wysokiego poziomu
```mermaid
    flowchart TB
    Customer["Klient"]

    subgraph System["Pharmacy Ordering System"]
        API["ASP.NET Core API"]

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
        SignalR["SignalR Hub"]

        DB[("SQL Server")]
        Redis[("Redis")]
    end

    Pharmacy["Pharmacy API"]
    PaymentProvider["Payment Provider API"]
    Courier["Courier API"]

    Customer -->|"HTTPS / REST"| API
    API --> Modules

    API -->|"Read / Write"| DB
    Worker -->|"Read / Write"| DB

    API -->|"Cache"| Redis
    Worker -->|"Cache"| Redis

    API -->|"Real-time connection"| SignalR
    SignalR -->|"Status / Location updates"| Customer

    API -->|"Catalog / Reservation / Order"| Pharmacy
    API -->|"Create payment"| PaymentProvider
    API -->|"Create delivery"| Courier

    Pharmacy -->|"Webhook / Events"| API
    PaymentProvider -->|"Payment webhook"| API
    Courier -->|"Status / Location webhook"| API

    Worker -->|"Retry / Reservation expiration"| Pharmacy
    Worker -->|"Retry / Payment operations"| PaymentProvider
    Worker -->|"Retry / Delivery operations"| Courier
```

---

## 4. Przepływ biznesowy


### 4.1. Przeglądanie produktów i koszyk

Klient pobiera katalog produktów z systemu apteki. Dane katalogowe mogą być przechowywane lokalnie jako cache lub read model, aby ograniczyć liczbę zapytań do apteki.

Koszyk przechowuje wybrane produkty i ich ilości. Nie powoduje jednak rezerwacji towarów.

Informacja o dostępności prezentowana klientowi przed checkoutem ma charakter orientacyjny. Ostateczne potwierdzenie dostępności następuje podczas rezerwacji w aptece.

Dla niezalogowanych klientów można wykorzystać `GuestSessionId` — losowy, trudny do odgadnięcia identyfikator sesji.

### 4.2. Składanie zamówienia

Klient przechodzi do checkoutu i podaje:

- dane kupującego;
- dane odbiorcy przesyłki;
- adres dostawy;
- dane kontaktowe;
- opcjonalne dane do faktury.

Kupujący i odbiorca mogą być różnymi osobami.

Po zebraniu danych system oblicza wartość zamówienia i rozpoczyna proces rezerwacji produktów.

### 4.3. Rezerwacja produktów

Apteka jest właścicielem danych magazynowych i odpowiada za poprawność operacji rezerwacji.

Nasza aplikacja nie wykonuje zapytań SQL do bazy apteki. Wszystkie operacje związane z dostępnością i rezerwacją są realizowane przez `Pharmacy API`.

Rezerwacja musi być operacją atomową z punktu widzenia systemu apteki. Nie należy wykonywać osobnego sprawdzenia dostępności, a następnie niezależnej próby rezerwacji, ponieważ równoległe zamówienia mogłyby doprowadzić do sprzedaży większej liczby produktów niż dostępna.

Preferowany kontrakt API powinien umożliwiać rezerwację wszystkich pozycji zamówienia w ramach jednej operacji

**Istotne wymagania wobec Pharmacy API:**

- atomowa rezerwacja wszystkich pozycji zamówienia;
- obsługa `IdempotencyKey`;
- możliwość zwolnienia rezerwacji;
- możliwość sprawdzenia statusu rezerwacji;
- określony czas ważności rezerwacji;
- jednoznaczne identyfikatory rezerwacji.

Jeżeli apteka nie oferuje atomowej rezerwacji całego koszyka, nasza aplikacja może rezerwować produkty pojedynczo, ale musi wtedy obsługiwać kompensację: jeżeli rezerwacja kolejnego produktu się nie powiedzie, wcześniej utworzone rezerwacje powinny zostać zwolnione.

#### Obsługa timeoutów

Timeout podczas wywołania Pharmacy API nie oznacza, że rezerwacja się nie powiodła. Apteka mogła utworzyć rezerwację, ale odpowiedź nie dotarła do naszej aplikacji.

Dlatego ponowienie żądania musi wykorzystywać ten sam `IdempotencyKey`. Alternatywnie system powinien sprawdzić status operacji po `OrderReference` lub identyfikatorze operacji.

Nie należy automatycznie tworzyć kolejnej rezerwacji z nowym identyfikatorem.

### 4.4. Płatność

Po potwierdzeniu rezerwacji system tworzy zamówienie ze statusem `PendingPayment` i inicjuje płatność przez Payment Provider API.

System nie powinien uznawać płatności za zakończoną na podstawie samego przekierowania klienta na stronę operatora. Źródłem informacji o wyniku płatności jest zweryfikowane powiadomienie od operatora.

Po otrzymaniu potwierdzenia system:

1. Weryfikuje podpis powiadomienia.
2. Sprawdza identyfikator płatności i zamówienia.
3. Weryfikuje kwotę i walutę.
4. Sprawdza, czy zdarzenie nie zostało już przetworzone.
5. Aktualizuje status płatności.
6. Aktualizuje status zamówienia.
7. Publikuje zdarzenie `PaymentCompleted`.

W przypadku niepowodzenia płatności system może zwolnić rezerwację i oznaczyć zamówienie jako `PaymentFailed`.

### 4.5. Realizacja zamówienia przez aptekę

Po potwierdzeniu płatności system przekazuje zamówienie do Pharmacy API.

Apteka przygotowuje produkty do odbioru przez kuriera. System oczekuje na potwierdzenie gotowości, np. zdarzenie `OrderReadyForPickup`.

### 4.6. Dostawa

Po otrzymaniu informacji o gotowości zamówienia system zamawia kuriera przez Courier API.

Kurier otrzymuje wyłącznie dane niezbędne do realizacji dostawy:

- adres odbioru;
- adres dostawy;
- dane kontaktowe odbiorcy;
- identyfikator przesyłki lub zamówienia;
- ewentualne instrukcje dostawy.

Kurier nie powinien otrzymywać danych faktury ani szczegółowej listy zakupionych produktów.

Po odebraniu przesyłki przez kuriera system aktualizuje status zamówienia i udostępnia klientowi informacje o dostawie.

### 4.7. Śledzenie lokalizacji

Courier API przekazuje aktualizacje lokalizacji kuriera.

System przechowuje ostatnią znaną lokalizację w Redis, a następnie przekazuje aktualizacje klientowi przez SignalR.

Każda lokalizacja powinna zawierać co najmniej:

- `Latitude`;
- `Longitude`;
- `Timestamp`;
- `DeliveryId`.

System powinien odrzucać lub ignorować nieaktualne pozycje, aby starsze dane nie nadpisywały nowszych.

### 4.8. Zakończenie dostawy

Po otrzymaniu potwierdzenia dostarczenia system aktualizuje status dostawy i zamówienia na `Delivered`.

Klient otrzymuje powiadomienie o zakończeniu realizacji zamówienia.

### 4.9. Anulowanie zamówienia i zwrot płatności

W przypadku anulowania zamówienia lub niepowodzenia realizacji system powinien:
- zwolnić rezerwację w aptece;
- zainicjować zwrot płatności przez operatora;
- zaktualizować status zamówienia i powiadomić klienta.

### 4.10. Diagram stanów zamówienia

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

    Customer->>API: PlaceOrder
    API->>DB: Create Order
    DB-->>API: OrderId

    API->>Pharmacy: ReserveItems(IdempotencyKey)

    alt Rezerwacja udana
        Pharmacy-->>API: ReservationId, ExpiresAt
        API->>DB: Save Reservation
        API->>DB: Set Order = PendingPayment

        API->>Payment: CreatePayment(OrderId, Amount)
        Payment-->>API: PaymentUrl, ExternalPaymentId

        API-->>Customer: PaymentUrl

        Customer->>Payment: Complete payment
        Payment->>API: Payment Webhook

        API->>API: Verify signature and payment data
        API->>DB: Check event idempotency

        alt Payment successful
            API->>DB: Update Payment = Paid
            API->>DB: Update Order = Paid
            API->>DB: Save Outbox event
            API-->>Payment: HTTP 200

            Worker->>DB: Read Outbox
            Worker->>Pharmacy: SubmitOrder
            Pharmacy-->>Worker: OrderAccepted

            Pharmacy->>API: OrderReadyForPickup
            API->>DB: Update Order = ReadyForPickup

            API->>Courier: CreateDelivery
            Courier-->>API: ExternalDeliveryId

            API->>DB: Save Delivery
            API->>DB: Update Order = InDelivery

            Courier->>API: DeliveryStatusUpdate
            API->>DB: Update Delivery and Order

        else Payment failed
            API->>DB: Update Payment = Failed
            API->>DB: Update Order = PaymentFailed
            API->>DB: Save Outbox event
            API-->>Payment: HTTP 200

            Worker->>Pharmacy: ReleaseReservation
            Pharmacy-->>Worker: ReservationReleased
        end

    else Reservation failed
        Pharmacy-->>API: ReservationFailed
        API->>DB: Update Order = Canceled
        API-->>Customer: Order rejected
    end
```

---

## 5. Model danych
Poniższy model przedstawia najważniejsze encje przechowywane w lokalnej bazie danych systemu. Nie obejmuje wewnętrznych tabel apteki, operatora płatności ani przewoźnika. System przechowuje wyłącznie dane niezbędne do obsługi zamówień, płatności, rezerwacji i dostaw oraz lokalne odwzorowania operacji realizowanych przez systemy zewnętrzne.

Model został zaprojektowany z uwzględnieniem możliwości obsługi klientów niezalogowanych, ponawiania operacji integracyjnych, przetwarzania webhooków oraz odtwarzania historii realizacji zamówienia.

### 5.1. Cart

Encja `Cart` reprezentuje koszyk klienta przed złożeniem zamówienia. Koszyk nie powoduje rezerwacji produktów w aptece. Przechowuje jedynie wybrane produkty i ich ilości.

| Pole           | Typ       | Opis                                               |
| -------------- | --------- | -------------------------------------------------- |
| Id             | Guid      | Identyfikator koszyka.                             |
| CustomerId     | Guid?     | Identyfikator zalogowanego klienta, jeśli dotyczy. |
| GuestSessionId | string?   | Identyfikator sesji niezalogowanego klienta.       |
| PharmacyId     | Guid      | Identyfikator wybranej apteki.                     |
| CreatedAt      | DateTime  | Data utworzenia koszyka.                           |
| UpdatedAt      | DateTime  | Data ostatniej aktualizacji.                       |
| ExpiresAt      | DateTime? | Data wygaśnięcia koszyka.                          |

### 5.1.1. CartItem

| Pole        | Typ     | Opis                                      |
| ----------- | ------- | ----------------------------------------- |
| Id          | Guid    | Identyfikator pozycji koszyka.            |
| CartId      | Guid    | Identyfikator koszyka.                    |
| ProductId   | string  | Identyfikator produktu w systemie apteki. |
| ProductName | string  | Nazwa produktu.                           |
| UnitPrice   | decimal | Aktualnie prezentowana cena jednostkowa.  |
| Quantity    | int     | Wybrana ilość.                            |

Dane w koszyku mają charakter tymczasowy. Cena i dostępność produktów muszą zostać ponownie zweryfikowane podczas składania zamówienia. Koszyk nie jest źródłem prawdy o cenach ani dostępności produktów.

W przypadku przechowywania koszyków w Redis encje te mogą być odwzorowane jako struktury danych Redis zamiast tabel SQL Server.

### 5.2. Order

Encja `Order` reprezentuje zamówienie złożone przez klienta i stanowi centralny element modelu danych.

| Pole               | Typ         | Opis                                                                     |
| ------------------ | ----------- | ------------------------------------------------------------------------ |
| Id                 | Guid        | Identyfikator zamówienia.                                                |
| PharmacyId         | Guid        | Identyfikator apteki, w której realizowane jest zamówienie.              |
| CustomerId         | Guid?       | Identyfikator klienta, jeśli jest zalogowany.                            |
| GuestSessionId     | string?     | Identyfikator sesji gościa.                                              |
| Status             | OrderStatus | Aktualny status zamówienia.                                              |
| TotalAmount        | decimal     | Łączna wartość zamówienia.                                               |
| Currency           | string      | Waluta zamówienia.                                                       |
| IdempotencyKey     | string      | Klucz zabezpieczający przed utworzeniem zduplikowanego zamówienia.       |
| Version            | int         | Wersja rekordu wykorzystywana do optymistycznej kontroli współbieżności. |
| CancellationReason | string?     | Przyczyna anulowania zamówienia.                                         |
| CreatedAt          | DateTime    | Data utworzenia zamówienia.                                              |
| UpdatedAt          | DateTime    | Data ostatniej aktualizacji.                                             |

`IdempotencyKey` pozwala rozpoznać ponowione żądanie złożenia tego samego zamówienia. Wartość powinna być unikalna w odpowiednim zakresie, np. dla klienta lub sesji.

`Version` może być wykorzystany do wykrywania równoczesnych zmian statusu zamówienia przez API i Background Workera.

### 5.3. OrderItem

Encja `OrderItem` reprezentuje pojedynczą pozycję zamówienia.

| Pole        | Typ     | Opis                                            |
| ----------- | ------- | ----------------------------------------------- |
| Id          | Guid    | Identyfikator pozycji.                          |
| OrderId     | Guid    | Identyfikator zamówienia.                       |
| ProductId   | string  | Identyfikator produktu w aptece.                |
| ProductName | string  | Snapshot nazwy produktu.                        |
| UnitPrice   | decimal | Cena jednostkowa z chwili składania zamówienia. |
| Quantity    | int     | Zamówiona ilość.                                |
| TotalPrice  | decimal | Łączna cena pozycji.                            |

Dane produktu i cena powinny być zapisywane jako snapshot. Zmiana nazwy lub ceny produktu w katalogu nie może modyfikować historii zamówienia.

`ProductId` jest identyfikatorem zewnętrznym pochodzącym z Pharmacy API. Nie oznacza to, że system powinien posiadać własną kopię całego katalogu produktów.

### 5.4. Reservation

Encja `Reservation` reprezentuje lokalne odwzorowanie operacji rezerwacji wykonanej przez Pharmacy API.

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

Ważne: `Reservation` jest lokalnym odwzorowaniem rezerwacji w systemie apteki. Nie jest źródłem prawdy o dostępności produktów.

W przypadku atomowej rezerwacji całego koszyka jedna encja `Reservation` reprezentuje całą operację. Jeżeli Pharmacy API nie obsługuje atomowej rezerwacji, system może utworzyć kilka rezerwacji dla jednego zamówienia.

### 5.5. ReservationItem

Encja `ReservationItem` reprezentuje produkt objęty konkretną operacją rezerwacji.

| Pole                      | Typ                   | Opis                                             |
| ------------------------- | --------------------- | ------------------------------------------------ |
| Id                        | Guid                  | Identyfikator pozycji rezerwacji.                |
| ReservationId             | Guid                  | Identyfikator lokalnej rezerwacji.               |
| OrderItemId               | Guid                  | Identyfikator pozycji zamówienia.                |
| ExternalReservationItemId | string?               | Identyfikator pozycji rezerwacji w Pharmacy API. |
| Quantity                  | int                   | Liczba zarezerwowanych produktów.                |
| Status                    | ReservationItemStatus | Status rezerwacji danej pozycji.                 |

Rozdzielenie `Reservation` i `ReservationItem` umożliwia obsługę zarówno atomowej rezerwacji całego koszyka, jak i rezerwacji częściowych realizowanych w ramach Sagi.

Pozwala również określić, które pozycje zostały poprawnie zarezerwowane i które wymagają operacji kompensacyjnej.

### 5.6. Payment

Encja `Payment` reprezentuje operację płatniczą realizowaną przez zewnętrznego operatora.

| Pole              | Typ           | Opis                                                            |
| ----------------- | ------------- | --------------------------------------------------------------- |
| Id                | Guid          | Identyfikator płatności.                                        |
| OrderId           | Guid          | Identyfikator zamówienia.                                       |
| ExternalPaymentId | string?       | Identyfikator płatności u operatora.                            |
| IdempotencyKey    | string        | Klucz zabezpieczający przed wielokrotnym utworzeniem płatności. |
| Status            | PaymentStatus | Status płatności.                                               |
| Amount            | decimal       | Kwota płatności.                                                |
| Currency          | string        | Waluta.                                                         |
| CreatedAt         | DateTime      | Data utworzenia.                                                |
| UpdatedAt         | DateTime      | Data aktualizacji.                                              |

Jedno zamówienie może posiadać więcej niż jedną próbę płatności. Pozwala to obsłużyć sytuacje, w których pierwsza próba zakończyła się niepowodzeniem, a klient rozpoczął kolejną.

Dane kart płatniczych nie są przechowywane w systemie.

### 5.7. Delivery

Encja `Delivery` reprezentuje zlecenie dostawy przekazane do zewnętrznego przewoźnika.

| Pole               | Typ            | Opis                                 |
| ------------------ | -------------- | ------------------------------------ |
| Id                 | Guid           | Identyfikator dostawy.               |
| OrderId            | Guid           | Identyfikator zamówienia.            |
| ExternalDeliveryId | string?        | Identyfikator dostawy u przewoźnika. |
| Status             | DeliveryStatus | Status dostawy.                      |
| CourierReference   | string?        | Identyfikator kuriera.               |
| TrackingUrl        | string?        | Link do śledzenia przesyłki.         |
| CreatedAt          | DateTime       | Data utworzenia.                     |
| UpdatedAt          | DateTime       | Data ostatniej aktualizacji.         |

Relacja jeden-do-wielu z `Order` umożliwia obsługę ponownych prób zamówienia kuriera lub utworzenia kolejnego zlecenia dostawy.

Bieżąca lokalizacja kuriera nie musi być przechowywana w SQL Server. Zgodnie z przyjętą architekturą może być przechowywana w Redis.

### 5.8. CustomerDetails

Encja `CustomerDetails` przechowuje snapshot danych osoby składającej zamówienie.

| Pole        | Typ    | Opis                             |
| ----------- | ------ | -------------------------------- |
| Id          | Guid   | Identyfikator danych kupującego. |
| OrderId     | Guid   | Identyfikator zamówienia.        |
| FirstName   | string | Imię kupującego.                 |
| LastName    | string | Nazwisko kupującego.             |
| Email       | string | Adres e-mail.                    |
| PhoneNumber | string | Numer telefonu.                  |

Dane są zapisywane w ramach zamówienia, niezależnie od tego, czy klient posiada konto w systemie.

### 5.9. DeliveryDetails

Encja `DeliveryDetails` przechowuje snapshot danych odbiorcy oraz adres dostawy.

| Pole                 | Typ     | Opis                          |
| -------------------- | ------- | ----------------------------- |
| Id                   | Guid    | Identyfikator danych dostawy. |
| OrderId              | Guid    | Identyfikator zamówienia.     |
| RecipientFirstName   | string  | Imię odbiorcy.                |
| RecipientLastName    | string  | Nazwisko odbiorcy.            |
| PhoneNumber          | string  | Numer telefonu odbiorcy.      |
| Street               | string  | Ulica.                        |
| BuildingNumber       | string  | Numer budynku.                |
| ApartmentNumber      | string? | Numer lokalu.                 |
| PostalCode           | string  | Kod pocztowy.                 |
| City                 | string  | Miejscowość.                  |
| CountryCode          | string  | Kod kraju.                    |
| DeliveryInstructions | string? | Dodatkowe instrukcje dostawy. |

Kupujący i odbiorca mogą być różnymi osobami. Z tego względu dane odbiorcy nie powinny być automatycznie utożsamiane z danymi kupującego.

### 5.10. InvoiceDetails

Encja `InvoiceDetails` przechowuje opcjonalne dane wymagane do wystawienia faktury.

| Pole                    | Typ     | Opis                            |
| ----------------------- | ------- | ------------------------------- |
| Id                      | Guid    | Identyfikator danych faktury.   |
| OrderId                 | Guid    | Identyfikator zamówienia.       |
| CompanyName             | string? | Nazwa firmy.                    |
| TaxIdentificationNumber | string? | Numer identyfikacji podatkowej. |
| Street                  | string  | Ulica.                          |
| BuildingNumber          | string  | Numer budynku.                  |
| ApartmentNumber         | string? | Numer lokalu.                   |
| PostalCode              | string  | Kod pocztowy.                   |
| City                    | string  | Miejscowość.                    |
| CountryCode             | string  | Kod kraju.                      |

Dane faktury są opcjonalne i stanowią snapshot danych podanych podczas składania zamówienia.

### 5.11. OrderStatusHistory

Encja `OrderStatusHistory` przechowuje historię zmian statusu zamówienia.

| Pole           | Typ          | Opis                               |
| -------------- | ------------ | ---------------------------------- |
| Id             | Guid         | Identyfikator wpisu historii.      |
| OrderId        | Guid         | Identyfikator zamówienia.          |
| PreviousStatus | OrderStatus? | Poprzedni status.                  |
| NewStatus      | OrderStatus  | Nowy status.                       |
| ChangedAt      | DateTime     | Data zmiany statusu.               |
| Reason         | string?      | Przyczyna zmiany.                  |
| CorrelationId  | Guid?        | Identyfikator korelacyjny procesu. |

Historia pozwala odtworzyć przebieg realizacji zamówienia, analizować błędy oraz diagnozować sytuacje, w których status zamówienia zmienił się niezgodnie z oczekiwanym przebiegiem procesu.

Wpisy powinny być tworzone razem ze zmianą statusu zamówienia w ramach jednej transakcji bazodanowej.

### 5.12. OutboxMessage

Encja `OutboxMessage` wspiera wzorzec Transactional Outbox.

| Pole          | Typ                 | Opis                                                          |
| ------------- | ------------------- | ------------------------------------------------------------- |
| Id            | Guid                | Identyfikator wiadomości.                                     |
| AggregateId   | Guid                | Identyfikator obiektu biznesowego, którego dotyczy zdarzenie. |
| EventType     | string              | Typ zdarzenia.                                                |
| Payload       | string              | Dane zdarzenia.                                               |
| Status        | OutboxMessageStatus | Status przetwarzania wiadomości.                              |
| CreatedAt     | DateTime            | Data utworzenia.                                              |
| ProcessedAt   | DateTime?           | Data zakończenia przetwarzania.                               |
| NextAttemptAt | DateTime?           | Termin kolejnej próby.                                        |
| RetryCount    | int                 | Liczba prób przetwarzania.                                    |
| LastError     | string?             | Informacja o ostatnim błędzie.                                |
| CorrelationId | Guid?               | Identyfikator korelacyjny.                                    |

Rekord `OutboxMessage` jest zapisywany w tej samej transakcji co zmiana danych biznesowych. Następnie Background Worker pobiera nieprzetworzone wiadomości i wykonuje przypisane do nich operacje.

Wiadomości mogą być przetwarzane więcej niż jeden raz. Odbiorcy muszą zatem zapewniać idempotencję.

### 5.13. WebhookInbox

Encja `WebhookInbox` przechowuje powiadomienia otrzymane z zewnętrznych systemów, takich jak Pharmacy API, Payment Provider API i Courier API.

| Pole            | Typ                     | Opis                                           |
| --------------- | ----------------------- | ---------------------------------------------- |
| Id              | Guid                    | Lokalny identyfikator zdarzenia.               |
| Provider        | string                  | Źródło zdarzenia.                              |
| ExternalEventId | string                  | Identyfikator zdarzenia nadany przez dostawcę. |
| EventType       | string                  | Typ zdarzenia.                                 |
| Payload         | string                  | Oryginalna treść powiadomienia.                |
| Status          | WebhookProcessingStatus | Status przetwarzania.                          |
| ReceivedAt      | DateTime                | Data otrzymania powiadomienia.                 |
| ProcessedAt     | DateTime?               | Data zakończenia przetwarzania.                |
| RetryCount      | int                     | Liczba prób przetwarzania.                     |
| LastError       | string?                 | Informacja o ostatnim błędzie.                 |

Kombinacja `Provider` i `ExternalEventId` powinna posiadać ograniczenie unikalności.

Pozwala to rozpoznać powtórne dostarczenie tego samego webhooka i uniknąć wielokrotnego wykonania operacji biznesowej.

Webhook powinien zostać zweryfikowany pod względem autentyczności przed zaakceptowaniem go do przetwarzania.

### 5.14. Pharmacy

Encja `Pharmacy` pełni rolę lokalnego odwzorowania apteki wykorzystywanego przez system. Nie przechowuje danych magazynowych ani informacji o produktach.

| Pole       | Typ              | Opis                                                              |
| ---------- | ---------------- | ----------------------------------------------------------------- |
| Id         | Guid             | Identyfikator apteki.                                             |
| Name       | string           | Nazwa apteki.                                                     |
| Provider   | PharmacyProvider | Typ lub dostawca integracji wykorzystywany przez aptekę.          |
| ExternalId | string           | Identyfikator apteki w systemie zewnętrznym.                      |
| IsActive   | bool             | Informacja, czy apteka jest aktywna i może przyjmować zamówienia. |

Pole `Provider` służy do wyboru odpowiedniej implementacji interfejsu `IPharmacyClient`, odpowiedzialnego za komunikację z API danej apteki.

Dzięki temu logika biznesowa pozostaje niezależna od szczegółów poszczególnych integracji.

Przykładowo:

- `ProviderA` → `ProviderAPharmacyClient`
- `ProviderB` → `ProviderBPharmacyClient`
- `ProviderC` → `ProviderCPharmacyClient`

## 5.15. Uwagi dotyczące modelu

Przedstawiony model zakłada następujące zasady:

1. Jedno zamówienie jest przypisane do jednej apteki.
2. Dane produktów, cen, kupującego, odbiorcy i faktury są zapisywane jako snapshot.
3. `Reservation` jest lokalnym odwzorowaniem rezerwacji, a nie źródłem prawdy o dostępności.
4. `ReservationItem` umożliwia odwzorowanie rezerwacji częściowych i obsługę kompensacji.
5. Jedno zamówienie może posiadać wiele prób płatności i dostawy.
6. `WebhookInbox` i `OutboxMessage` realizują odrębne zadania: pierwszy obsługuje zdarzenia przychodzące, drugi zdarzenia wychodzące.
7. `OrderStatusHistory` zapewnia audyt zmian statusu zamówienia.
8. Dane tymczasowe, takie jak koszyk i bieżąca lokalizacja kuriera, mogą być przechowywane w Redis, jeżeli nie wymagają trwałego przechowywania w SQL Server.

W przyszłości, w przypadku obsługi jednego zamówienia realizowanego przez wiele aptek, model będzie wymagał wprowadzenia encji pośredniej, np. `OrderFulfillment`, reprezentującej część zamówienia realizowaną przez konkretną aptekę.

# **6. Diagram ERD – model danych**

Poniższy diagram odpowiada nowej strukturze. Umieściłem na nim wszystkie najważniejsze encje, ale pominąłem pola mniej istotne dla czytelności.

Kod jest gotowy do wklejenia do Markdown:

```mermaid
erDiagram
    Pharmacy ||--o{ Order : otrzymuje

    Cart ||--|{ CartItem : zawiera

    Order ||--|{ OrderItem : zawiera
    Order ||--o{ Reservation : ma
    Order ||--o{ Payment : ma
    Order ||--o{ Delivery : ma

    Reservation ||--|{ ReservationItem : zawiera
    OrderItem ||--o{ ReservationItem : zarezerwowane_jako

    Order ||--|| CustomerDetails : ma
    Order ||--|| DeliveryDetails : ma
    Order ||--o| InvoiceDetails : ma

    Order ||--o{ OrderStatusHistory : zapisuje  

    Pharmacy {
        Guid Id PK
        string Name
        string Provider
        string ExternalId
        bool IsActive
    }

    Cart {
        Guid Id PK
        Guid CustomerId
        string GuestSessionId
        Guid PharmacyId
        datetime CreatedAt
        datetime ExpiresAt
    }

    CartItem {
        Guid Id PK
        Guid CartId FK
        string ProductId
        string ProductName
        decimal UnitPrice
        int Quantity
    }

    Order {
        Guid Id PK
        Guid PharmacyId FK
        Guid CustomerId
        string GuestSessionId
        string Status
        decimal TotalAmount
        string Currency
        string IdempotencyKey
        int Version
        datetime CreatedAt
    }

    OrderItem {
        Guid Id PK
        Guid OrderId FK
        string ProductId
        string ProductName
        decimal UnitPrice
        int Quantity
        decimal TotalPrice
    }

    Reservation {
        Guid Id PK
        Guid OrderId FK
        string ExternalReservationId
        string IdempotencyKey
        string Status
        datetime ExpiresAt
    }

    ReservationItem {
        Guid Id PK
        Guid ReservationId FK
        Guid OrderItemId FK
        string ExternalReservationItemId
        int Quantity
        string Status
    }

    Payment {
        Guid Id PK
        Guid OrderId FK
        string ExternalPaymentId
        string IdempotencyKey
        string Status
        decimal Amount
        string Currency
    }

    Delivery {
        Guid Id PK
        Guid OrderId FK
        string ExternalDeliveryId
        string Status
        string CourierReference
        string TrackingUrl
    }

    CustomerDetails {
        Guid Id PK
        Guid OrderId FK
        string FirstName
        string LastName
        string Email
        string PhoneNumber
    }

    DeliveryDetails {
        Guid Id PK
        Guid OrderId FK
        string RecipientFirstName
        string RecipientLastName
        string PhoneNumber
        string Street
        string BuildingNumber
        string PostalCode
        string City
        string CountryCode
    }

    InvoiceDetails {
        Guid Id PK
        Guid OrderId FK
        string CompanyName
        string TaxIdentificationNumber
        string Street
        string PostalCode
        string City
        string CountryCode
    }

    OrderStatusHistory {
        Guid Id PK
        Guid OrderId FK
        string PreviousStatus
        string NewStatus
        datetime ChangedAt
        string Reason
        Guid CorrelationId
    }

    OutboxMessage {
        Guid Id PK
        Guid AggregateId
        string EventType
        string Payload
        string Status
        datetime CreatedAt
        datetime NextAttemptAt
        int RetryCount
    }

    WebhookInbox {
        Guid Id PK
        string Provider
        string ExternalEventId
        string EventType
        string Payload
        string Status
        datetime ReceivedAt
        datetime ProcessedAt
        int RetryCount
    }
```

## **Kilka uwag do diagramu**

**1. OutboxMessage i WebhookInbox nie mają bezpośredniej relacji z Order.**
`OutboxMessage` wykorzystuje `AggregateId`, który może wskazywać różne obiekty biznesowe. `WebhookInbox` przechowuje zdarzenia zewnętrzne i nie zawsze można przypisać je do zamówienia już w momencie otrzymania.

**2. ReservationItem jest istotny.**
Pozwala odwzorować zarówno jedną atomową rezerwację całego koszyka, jak i kilka rezerwacji częściowych. To bezpośrednio wspiera scenariusz Sagi.

**3. Dane adresowe są snapshotami.**
Zmiana adresu klienta nie może wpływać na wcześniej złożone zamówienia.

**4. Cart nie jest powiązany bezpośrednio z Order.**
Koszyk jest strukturą tymczasową, a zamówienie otrzymuje własny zestaw pozycji i snapshot danych. Nie ma potrzeby utrzymywania zależności od koszyka po złożeniu zamówienia.

**5. CustomerId nie wskazuje na encję Customer.**
W tym projekcie nie definiujemy zarządzania kontami klientów. Identyfikator może pochodzić z zewnętrznego mechanizmu uwierzytelniania.

## 6. Integracje zewnętrzne

### 6.1. Pharmacy API

Odpowiada za:

- udostępnianie katalogu produktów;
- przekazywanie informacji o dostępności;
- atomową rezerwację produktów;
- zwalnianie rezerwacji;
- sprawdzanie statusu rezerwacji;
- przekazanie zamówienia do realizacji;
- potwierdzenie gotowości zamówienia do odbioru.

Dostępność może być cache'owana w naszej aplikacji, ale ostateczna decyzja o rezerwacji należy do apteki.

### 6.2. Payment Provider API

Odpowiada za:

- inicjowanie płatności;
- przekierowanie klienta do operatora;
- przekazywanie informacji o wyniku płatności;
- obsługę zwrotów.

Powiadomienia webhook muszą być weryfikowane pod względem autentyczności i poprawności danych.

### 6.3. Courier API

Odpowiada za:

- zamawianie kuriera;
- anulowanie zlecenia dostawy;
- przekazywanie statusów dostawy;
- przekazywanie lokalizacji kuriera;
- potwierdzanie odbioru i dostarczenia przesyłki.

---

## 7. Niezawodność i obsługa błędów

### 7.1. Idempotency

Integracje zewnętrzne mogą ponawiać żądania lub wysyłać wielokrotnie te same powiadomienia.
Operacje takie jak tworzenie rezerwacji, inicjowanie płatności i przetwarzanie webhooków powinny być idempotentne.
Dla webhooków warto przechowywać identyfikator zdarzenia operatora i wymusić jego unikalność w bazie danych.

### 7.2. Transactional Outbox

W przypadku operacji wymagających jednoczesnej aktualizacji danych biznesowych i publikacji zdarzeń istnieje ryzyko, że zapis do bazy danych zakończy się powodzeniem, natomiast publikacja zdarzenia nie zostanie wykonana.
Wzorzec Transactional Outbox eliminuje ten problem.
W jednej transakcji SQL zapisywana jest zarówno zmiana biznesowa, jak i rekord OutboxMessage. Następnie osobny Background Worker odczytuje nieprzetworzone wpisy Outbox i publikuje odpowiadające im zdarzenia, oznaczając je jako przetworzone po pomyślnym wykonaniu operacji.
Takie podejście pozwala zagwarantować, że żadne zdarzenie wynikające z zatwierdzonej transakcji biznesowej nie zostanie utracone.
Odbiorcy zdarzeń powinni być odporni na ich wielokrotne dostarczenie i przetwarzanie.

### 7.3. Saga i kompensacja

Proces zamówienia obejmuje kilka niezależnych systemów. Nie można zastosować jednej transakcji ACID obejmującej naszą bazę, aptekę, operatora płatności i przewoźnika.

Należy zastosować podejście oparte na Saga i operacjach kompensacyjnych.

Przykłady:

| Problem | Działanie kompensacyjne |
|---|---|
| Rezerwacja nie powiodła się | Zamówienie nie przechodzi do płatności. Jeżeli API nie wspiera grupowej rezerwacji, system powinien anulować rezwerację produktów które już zostały zarezerwowane w obrębie tego zamówienia. |
| Płatność nie powiodła się | Zwolnienie rezerwacji. |
| Płatność powiodła się, ale rezerwacja wygasła | Ponowna próba rezerwacji; jeśli niemożliwa, rozpoczęcie zwrotu. |
| Apteka nie przygotowała zamówienia | Anulowanie realizacji i ewentualny zwrot płatności. |
| Nie udało się zamówić kuriera | Ponowienie próby lub obsługa ręczna. |
| Dostawa została anulowana | Obsługa zwrotu do apteki i decyzja o zwrocie płatności. |

### 7.4. Wygaśnięcie rezerwacji

Rezerwacje powinny mieć ograniczony czas ważności.
Background Worker okresowo sprawdza zamówienia, których rezerwacje wygasły. W przypadku nieopłaconych zamówień system powinien zwolnić rezerwację przez Pharmacy API i zaktualizować lokalny status.
Operacja musi być idempotentna. System nie może zakładać, że lokalny status automatycznie odzwierciedla aktualny stan po stronie apteki.

### 7.5. Retry i Circuit Breaker

Dla integracji zewnętrznych należy zastosować:

- timeouty;
- ponawianie przejściowych błędów z exponential backoff;
- Circuit Breaker;
- ograniczenie liczby prób;
- oznaczanie trwale nieprzetwarzalnych operacji jako błędnych oraz generowanie alertów wymagających interwencji operatora.
- 
Nie należy ponawiać wszystkich błędów bezwarunkowo. Błędy walidacji lub odrzucenia biznesowe zwykle wymagają innej obsługi niż błędy sieciowe.

---

## 8. Bezpieczeństwo i prywatność

### 8.1. Dane klientów

System powinien ograniczać zakres zbieranych danych do informacji niezbędnych do realizacji zamówienia.

Dane kupującego, odbiorcy i faktury powinny być przechowywane oddzielnie. Dostęp do nich powinien być kontrolowany na poziomie aplikacji.

Szczególną uwagę należy zwrócić na dane dotyczące produktów leczniczych, ponieważ historia zakupów może ujawniać informacje o zdrowiu klienta.

### 8.2. Dostęp kuriera

Kurier powinien otrzymywać wyłącznie dane niezbędne do wykonania dostawy.

Nie powinien mieć dostępu do:

- danych faktury;
- danych płatności;
- pełnej historii zamówień klienta;
- szczegółowej listy produktów, jeśli nie jest to konieczne do realizacji dostawy.

### 8.3. Śledzenie zamówienia

Dla niezalogowanych klientów można udostępnić śledzenie zamówienia za pomocą losowego tokenu.

Token powinien:

- mieć odpowiednią entropię;
- być trudny do odgadnięcia;
- mieć ograniczony zakres uprawnień;
- być możliwy do unieważnienia;
- mieć określony czas ważności.

Nie należy używać samego `OrderId` jako sekretu umożliwiającego dostęp do danych zamówienia.

### 8.4. Płatności

System nie powinien przechowywać danych kart płatniczych. Obsługę danych płatniczych należy pozostawić operatorowi spełniającemu odpowiednie wymagania bezpieczeństwa.

Webhooki powinny być weryfikowane za pomocą mechanizmu podpisu udostępnionego przez operatora.

---

## 9. Wdrożenie i obserwowalność

### 9.1. Wdrożenie

Proponowany zestaw technologii:

| Element | Technologia |
|---|---|
| Backend | ASP.NET Core |
| Baza danych | SQL Server |
| ORM | Entity Framework Core |
| Cache i dane tymczasowe | Redis |
| Aktualizacje w czasie rzeczywistym | SignalR |
| Konteneryzacja | Docker |
| Monitoring | OpenTelemetry + system monitoringu/logowania |

Na początkowym etapie API i Background Worker mogą być wdrażane jako osobne procesy, ale korzystać z tego samego kodu i wspólnej bazy danych.

Kubernetes może być rozważony w przypadku większych wymagań dotyczących skalowania i dostępności. Nie jest konieczny jako warunek rozpoczęcia projektu.

### 9.2. Monitoring

Należy monitorować m.in.:

- liczbę utworzonych zamówień;
- liczbę nieudanych rezerwacji;
- czas odpowiedzi Pharmacy API;
- liczbę nieudanych płatności;
- czas od opłacenia zamówienia do przygotowania go przez aptekę;
- liczbę nieudanych zleceń kurierskich;
- liczbę nieprzetworzonych wpisów Outbox;
- liczbę nieudanych prób przetworzenia wpisów Outbox;
- czas oczekiwania wpisów Outbox na przetworzenie;
- błędy przetwarzania webhooków.

Wszystkie logi i zdarzenia powinny zawierać identyfikatory korelacyjne, np. `OrderId`, aby umożliwić prześledzenie całego procesu.

---

## 10. Ryzyka i kompromisy architektoniczne

| Ryzyko | Proponowane rozwiązanie |
|---|---|
| Pharmacy API nie obsługuje atomowej rezerwacji | Wymagać takiego kontraktu lub stosować rezerwacje częściowe z kompensacją. |
| Timeout podczas rezerwacji | Idempotency key i możliwość sprawdzenia statusu rezerwacji. |
| Nieaktualna informacja o dostępności | Ostateczna walidacja podczas rezerwacji w aptece. |
| Opóźnione powiadomienie o płatności | Idempotentne webhooki i kontrola statusu rezerwacji. |
| Wygaśnięcie rezerwacji podczas płatności | Odpowiednia długość TTL i obsługa późnych potwierdzeń płatności. |
| Awaria operatora kurierskiego | Retry, Circuit Breaker i możliwość ręcznej obsługi. |
| Utrata wiadomości między bazą a brokerem | Transactional Outbox. |
| Wielokrotne przetworzenie zdarzenia | Idempotentni konsumenci i unikalne identyfikatory zdarzeń. |
| Ujawnienie danych klienta | Minimalizacja danych i kontrola dostępu. |

---

## 11. Decyzje architektoniczne (ADR)

### ADR-001: Modularny monolit zamiast mikroserwisów

**Decyzja**
System zostanie zaimplementowany jako modularny monolit oparty na ASP.NET Core.

**Uzasadnienie**
Proces biznesowy jest stosunkowo spójny i nie wymaga niezależnego wdrażania poszczególnych obszarów funkcjonalnych. Modularny monolit pozwala ograniczyć złożoność operacyjną, uprościć wdrożenie oraz zmniejszyć koszty utrzymania przy zachowaniu wyraźnego podziału odpowiedzialności między modułami.

---

### ADR-002: Pharmacy API jako źródło prawdy dla dostępności i rezerwacji

**Decyzja**
System nie posiada bezpośredniego dostępu do bazy danych apteki i komunikuje się wyłącznie poprzez Pharmacy API.

**Uzasadnienie**
Apteka odpowiada za zarządzanie stanami magazynowymi i realizację rezerwacji. Dzięki temu unikamy powielania logiki biznesowej i problemów związanych z synchronizacją danych pomiędzy systemami.

---

### ADR-003: Adaptery integracyjne dla systemów zewnętrznych

**Decyzja**
Integracje z systemami aptek, operatorów płatności i przewoźników są realizowane przez dedykowane adaptery (`IPharmacyClient`, `IPaymentClient`, `ICourierClient`).

**Uzasadnienie**
Oddzielenie logiki biznesowej od szczegółów technicznych integracji upraszcza rozwój systemu oraz umożliwia łatwiejszą wymianę lub dodawanie nowych dostawców usług w przyszłości.

---

### ADR-004: Saga i operacje kompensacyjne dla rezerwacji produktów

**Decyzja**
Jeżeli Pharmacy API nie wspiera atomowej rezerwacji całego koszyka, proces rezerwacji jest realizowany jako Saga z operacjami kompensacyjnymi.

**Uzasadnienie**
W przypadku niepowodzenia rezerwacji jednego z produktów system musi zwolnić wcześniej utworzone rezerwacje, aby nie blokować zasobów i zachować spójność procesu biznesowego.

---

### ADR-005: Idempotencja dla operacji integracyjnych

**Decyzja**
Operacje rezerwacji produktów, inicjowania płatności oraz przetwarzania webhooków muszą być idempotentne.

**Uzasadnienie**
Systemy zewnętrzne mogą wielokrotnie dostarczać te same żądania lub powiadomienia. Idempotencja pozwala uniknąć duplikacji rezerwacji, płatności i zmian statusów.

---

### ADR-006: Retry dla błędów przejściowych

**Decyzja**
Integracje zewnętrzne wykorzystują mechanizmy retry z exponential backoff dla błędów technicznych i problemów sieciowych.

**Uzasadnienie**
Większość błędów integracyjnych ma charakter przejściowy. Automatyczne ponowienie operacji zwiększa niezawodność systemu bez angażowania użytkownika lub operatora.

---

### ADR-007: Redis i SignalR do śledzenia dostawy

**Decyzja**
Bieżąca lokalizacja kuriera jest przechowywana w Redis i udostępniana klientowi za pomocą SignalR.

**Uzasadnienie**
Rozwiązanie pozwala na szybkie odczytywanie aktualnej pozycji kuriera oraz efektywne przekazywanie aktualizacji w czasie rzeczywistym bez konieczności ciągłego odpytywania systemu.

---

### ADR-008: Przechowywanie danych zamówienia jako snapshot

**Decyzja**
Dane produktów, adresów, odbiorcy oraz danych rozliczeniowych są zapisywane w zamówieniu jako snapshot.

**Uzasadnienie**
Zmiany danych w katalogu, profilu klienta lub systemie aptecznym nie powinny wpływać na historyczne zamówienia i możliwość ich późniejszego odtworzenia.

---

## 12. Zakres przykładowej implementacji

TODO

---

## 13. Możliwe rozszerzenia

W kolejnych etapach system można rozbudować o:

- obsługę wielu aptek w jednym zamówieniu;
- obsługę recept elektronicznych (z uwagi na ustawodawstwo bez opcji dostawy do domu);
- obsługę zwrotów i reklamacji;