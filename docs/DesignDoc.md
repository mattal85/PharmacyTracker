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
- **Podział wywołań:** to, czego klient potrzebuje od razu (rezerwacja, `PaymentUrl`), jest synchroniczne i idempotentne; to, co wynika z zatwierdzonej zmiany stanu, idzie przez Outbox (3.6).
- **Odpowiedzialność prawna:** sprzedawcą jest apteka, platforma pośredniczy (założenie 21).
- **Założenia** są zebrane w 1.3, a **ryzyka** w rozdziale 11.
- **Przykładowy kod** (.NET 10, minimal API, CQRS) obejmuje złożenie zamówienia i płatność; zakres i uproszczenia opisuje rozdział 13.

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
8. Koszyk nie rezerwuje produktów. Rezerwacja następuje dopiero podczas procesu składania zamówienia. Koszyk jest przypisany do jednej apteki (patrz 4.1).
9. Klient może rozpocząć korzystanie z systemu bez zakładania konta.
10. Interfejs użytkownika nie jest częścią zakresu projektu.
11. Szczegóły integracji z apteką, operatorem płatności i przewoźnikiem zależą od udostępnianych przez nich kontraktów API.
12. System obsługuje wyłącznie produkty dostępne bez recepty, które mogą zostać legalnie dostarczane przez kuriera do domu.
13. Ceny produktów są cenami brutto z dokładnością do dwóch miejsc po przecinku; dokładniejsze są odrzucane, a nie zaokrąglane. Stawka VAT jest przekazywana przez Pharmacy API dla każdego produktu.
14. Proces opisany w zadaniu dotyczy jednego produktu. Rozwiązanie uogólnia go na zamówienie z wieloma pozycjami z jednej apteki.
15. Rezerwacja w aptece jest ważna 15 minut (wartość konfigurowalna). Ten czas wyznacza okno na dokonanie płatności.
16. Koszt dostawy jest ustalany podczas checkoutu na podstawie konfigurowalnego cennika.
17. Przewoźnik nie jest narzucony. Zakładam, że udostępnia API do zamawiania i anulowania kuriera oraz webhooki ze statusem i lokalizacją. Sposób postępowania z przewoźnikiem, który tego nie zapewnia, opisuje 4.7.
18. Wydanie przesyłki odbiorcy jest potwierdzane kodem odbioru, jeżeli przewoźnik to obsługuje. W przeciwnym razie źródłem prawdy jest potwierdzenie doręczenia od przewoźnika.
19. Ograniczenia prawne sprzedaży leków bez recepty (np. limity ilościowe wybranych substancji na transakcję) weryfikuje apteka podczas rezerwacji. Odrzucenie z tego powodu jest traktowane jak brak dostępności.
20. Wartości liczbowe w wymaganiach niefunkcjonalnych (rozdz. 2.2) są szacunkami przyjętymi na potrzeby projektu.
21. **Podział odpowiedzialności prawnej.** Sprzedawcą produktów jest apteka. To ona odpowiada za dopuszczalność sprzedaży wysyłkowej danego produktu, kompletowanie i pakowanie przesyłki, warunki przechowywania do chwili wydania kurierowi, dokumentację sprzedaży oraz wystawienie dokumentu sprzedaży (paragonu lub faktury, na podstawie przekazanych danych). Platforma pośredniczy: przyjmuje zamówienie i płatność, organizuje dostawę i udostępnia jej śledzenie. Przewoźnik odpowiada za warunki transportu uzgodnione z apteką (np. zakres temperatur). Szczegółowe obowiązki wynikające z prawa farmaceutycznego (m.in. warunki wysyłkowej sprzedaży produktów leczniczych, okresy przechowywania dokumentacji) wymagają weryfikacji prawnej przed wdrożeniem. Dokument ich nie przesądza i nie powołuje konkretnych przepisów.
22. Rozliczenia finansowe pomiędzy platformą a apteką (prowizje, przekazywanie środków) są poza zakresem dokumentu.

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

Wymaganie rozróżnia rodzaje awarii, ponieważ replikacja chroni tylko przed częścią z nich:

| Rodzaj awarii | RPO | Mechanizm |
|---|---|---|
| Awaria serwera bazy lub strefy dostępności | 0 | Replika z synchronicznym zatwierdzaniem (np. Always On Availability Group w trybie synchronous commit lub baza zarządzana z redundancją strefową) i automatyczny failover. |
| Błąd logiczny (błędna migracja, omyłkowe usunięcie danych, błąd aplikacji) | do 15 minut | Kopie zapasowe z odtwarzaniem do punktu w czasie (PITR), np. kopie logu transakcyjnego co 5–15 minut. Replikacja nie pomaga, bo natychmiast przenosi błąd na replikę. |
| Utrata całego regionu | sekundy (asynchronicznie) | Opcjonalna replika geograficzna. Synchroniczna replikacja między regionami wydłużałaby każdy zapis. |

- RPO 0 dotyczy więc awarii infrastruktury, a nie błędów logicznych. Zdarzenia utracone przy odtworzeniu z kopii (np. potwierdzenia płatności z ostatnich minut) zostaną odzyskane przez uzgadnianie stanu z systemami zewnętrznymi (8.6).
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
| Pharmacy | Rejestr aptek (adres odbioru, typ integracji, aktywność) oraz adaptery Pharmacy API. Udostępnia pozostałym modułom operacje na systemie apteki: dane produktów, rezerwację, przekazanie zamówienia. |
| Catalog | Udostępnianie informacji o produktach oraz ich orientacyjnej dostępności (dane pobierane przez moduł Pharmacy). |
| Cart | Zarządzanie koszykiem klienta przed złożeniem zamówienia (dane w Redis). |
| Order | Tworzenie i obsługa zamówień oraz koordynacja procesu realizacji. |
| Reservation | Zarządzanie procesem rezerwacji produktów i jej lokalnym odwzorowaniem; rezerwuje przez moduł Pharmacy. |
| Payment | Integracja z operatorem płatności, obsługa płatności, zwrotów i webhooków. |
| Delivery | Integracja z operatorem kurierskim, obsługa dostawy oraz śledzenia przesyłki. |
| Notification | Wysyłanie powiadomień związanych ze zmianą stanu zamówienia i dostawy. |

Moduł **Order** pełni rolę koordynatora procesu biznesowego i odpowiada za przejścia pomiędzy kolejnymi stanami zamówienia (patrz 4.11).

Poszczególne moduły komunikują się poprzez kontrakty aplikacyjne i zdarzenia domenowe. Moduły nie powinny odwoływać się bezpośrednio do danych należących do innych modułów, nawet jeśli współdzielą tę samą bazę danych.

Takie podejście pozwala zachować wyraźne granice odpowiedzialności oraz ułatwia ewentualne wydzielenie wybranych modułów do osobnych usług w przyszłości.

### 3.3. Integracje zewnętrzne

System komunikuje się z trzema zewnętrznymi usługami: Pharmacy API, Payment Provider API i Courier API (szczegóły w rozdziale 7).

Każda integracja jest odizolowana za pomocą dedykowanego adaptera: `IPharmacyClient`, `IPaymentClient` i `ICourierClient`.

Adaptery aptek są wewnętrzną częścią modułu Pharmacy. Pozostałe moduły korzystają z jego kontraktu (`IPharmacyGateway`), który wybiera adapter właściwy dla apteki (`Pharmacy.Provider`) i stosuje timeout wywołania.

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
            PharmacyModule["Pharmacy"]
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
| `POST /orders` | Złożenie zamówienia. Wymaga nagłówka `Idempotency-Key` (zapisywanego jako `Order.IdempotencyKey`, patrz 8.1). Zwraca `OrderId`, `PaymentUrl` i token śledzenia. Ponowienie z tym samym kluczem zwraca to samo zamówienie i wznawia przerwany krok, ale nigdy nie rozpoczyna nowej próby płatności. Ponowienie z tym samym kluczem i inną treścią zwraca 422. |
| `POST /orders/{orderId}/payments` | Nowa próba płatności po nieudanej poprzedniej, dopóki zamówienie jest w stanie `PendingPayment`. Wymaga tokenu śledzenia. Jeżeli istnieje płatność `Pending`, zwraca jej adres zamiast tworzyć nową, więc ponowienie żądania jest bezpieczne. |
| `POST /orders/{orderId}/cancel` | Anulowanie zamówienia przez klienta. |
| `GET /orders/{orderId}` | Status zamówienia i dostawy. Wymaga uwierzytelnienia lub tokenu śledzenia (nagłówek `X-Tracking-Token`). |

Endpointy webhooków (`POST /webhooks/payments`, `POST /webhooks/pharmacies/{provider}`, `POST /webhooks/couriers/{provider}`) są dostępne wyłącznie dla dostawców i wymagają poprawnego podpisu.

Hub SignalR `/hubs/tracking`: klient dołącza do grupy swojego zamówienia (po weryfikacji uwierzytelnienia lub tokenu śledzenia) i otrzymuje zdarzenia `OrderStatusChanged` oraz `CourierLocationUpdated`.

SignalR nie gwarantuje dostarczenia: zdarzenia wysłane, gdy klient był rozłączony, przepadają. Dlatego:

- SignalR służy wyłącznie do powiadamiania, a źródłem stanu jest REST. Po każdym połączeniu i ponownym połączeniu klient najpierw dołącza do grupy, a następnie pobiera bieżący stan przez `GET /orders/{orderId}` (w tej kolejności, aby nie zgubić zmiany pomiędzy odczytem a dołączeniem).
- `OrderStatusChanged` zawiera `Version` zamówienia, a `CourierLocationUpdated` znacznik czasu pozycji. Klient ignoruje zdarzenia starsze niż posiadany stan, więc kolejność dostarczenia nie ma znaczenia.

### 3.6. Wywołania synchroniczne i asynchroniczne

Zasada podziału:

- **Synchronicznie (API, w żądaniu klienta):** operacje, których wyniku klient potrzebuje od razu, aby kontynuować. Są zabezpieczone idempotencją, możliwością ponowienia żądania przez klienta i uzgadnianiem stanu (8.6).
- **Asynchronicznie (Worker, przez Outbox):** operacje wynikające z już zatwierdzonej zmiany stanu, które muszą się wykonać niezależnie od tego, czy klient jest nadal połączony.

| Operacja | Wykonawca | Tryb | Uzasadnienie |
|---|---|---|---|
| Pobranie cen (snapshot) | API | synchronicznie | Klient zatwierdza kwotę. |
| Rezerwacja w aptece | API | synchronicznie | Klient musi wiedzieć, czy towar jest dostępny. Timeout kończy się odpowiedzią 202 i ponowieniem (8.1). |
| Utworzenie płatności | API | synchronicznie | Klient potrzebuje `PaymentUrl`, aby zapłacić. |
| Nowa próba płatności | API | synchronicznie | Jak wyżej. |
| Przekazanie zamówienia do apteki (`SubmitOrder`) | Worker | Outbox | Pieniądze zostały pobrane, więc operacja musi się wykonać. |
| Zwolnienie rezerwacji, anulowanie płatności `Pending` | Worker | Outbox / zadanie okresowe | Wynik wygaśnięcia lub anulowania zamówienia (8.4). |
| Zwrot płatności | Worker | Outbox | Wynik przejścia do `Refunding`. |
| Zamówienie i anulowanie kuriera | Worker | Outbox | Wynik zdarzenia apteki lub anulowania. |
| Przetwarzanie webhooków | Worker | WebhookInbox | ADR-010. |
| Lokalizacja kuriera | API | synchronicznie (Redis + SignalR) | Duża częstotliwość, wartość ma tylko ostatnia pozycja (4.7). |
| Uzgadnianie stanu | Worker | zadanie okresowe | 8.6. |

**Dlaczego utworzenie płatności nie idzie przez Outbox.** Outbox jest potrzebny tam, gdzie utrata wywołania po zatwierdzeniu zmiany stanu prowadzi do niespójności, której nikt nie naprawi, np. pieniądze pobrane, a zamówienie nieprzekazane do apteki. Przy tworzeniu płatności taka awaria jest nieszkodliwa:

- Jeżeli klient nie otrzymał `PaymentUrl`, nie zapłacił, więc żadne środki nie zmieniły właściciela.
- Rekord `Payment` z kluczem idempotencji jest zapisywany przed wywołaniem operatora. Ponowienie `POST /orders` wznawia tę samą płatność z tym samym kluczem, więc operator zwraca tę samą transakcję zamiast tworzyć drugą.
- Jeżeli operator utworzył płatność, a odpowiedź nie dotarła, webhook i tak zostanie przypisany: płatność jest odnajdywana po naszym identyfikatorze przekazanym operatorowi, a brakujący `ExternalPaymentId` jest uzupełniany przy przetwarzaniu webhooka.
- Płatności `Pending` bez rozstrzygnięcia są objęte uzgadnianiem stanu (8.6) i anulowane przy wygaśnięciu zamówienia (8.4).

Przeniesienie tej operacji do Workera oznaczałoby odpowiedź 202 i odpytywanie o `PaymentUrl` w miejscu, w którym klient i tak czeka na przekierowanie do płatności. Pogarsza to doświadczenie klienta i nie zwiększa spójności.

---

## 4. Przepływ biznesowy

### 4.1. Przeglądanie produktów i koszyk

Klient pobiera katalog produktów z systemu apteki. Dane katalogowe mogą być przechowywane lokalnie jako cache lub read model, aby ograniczyć liczbę zapytań do apteki.

Koszyk jest przechowywany wyłącznie w Redis i zawiera jedynie identyfikatory produktów oraz ich ilości. Nazwy, ceny i orientacyjna dostępność są pobierane z katalogu przy każdym wyświetleniu koszyka. Koszyk nie powoduje rezerwacji towarów.

Informacja o dostępności prezentowana klientowi przed checkoutem ma charakter orientacyjny. Ostateczne potwierdzenie dostępności następuje podczas rezerwacji w aptece.

Dla niezalogowanych klientów koszyk jest identyfikowany przez `GuestSessionId` — losowy, trudny do odgadnięcia identyfikator sesji.

**Koszyk a apteka.** Klient wybiera aptekę przed dodaniem pierwszego produktu (np. na podstawie adresu dostawy). Koszyk zapamiętuje `PharmacyId` i przyjmuje wyłącznie produkty z tej apteki. Próba dodania produktu z innej apteki wymaga potwierdzenia zmiany apteki, co opróżnia koszyk. Dzięki temu zamówienie zawsze dotyczy jednej apteki (założenie 1) i nie trzeba go dzielić przy checkoucie.

**Scalanie koszyków po zalogowaniu.** Gdy gość zaloguje się, mając niepusty koszyk:

- jeżeli klient nie ma zapisanego koszyka, koszyk gościa staje się jego koszykiem;
- jeżeli oba koszyki dotyczą tej samej apteki, pozycje są sumowane, a ilości ograniczane do limitów produktu;
- jeżeli dotyczą różnych aptek, zachowywany jest koszyk gościa, czyli ten, nad którym klient właśnie pracował. Klient otrzymuje informację o zastąpieniu wcześniejszego koszyka.

Po scaleniu klucz `cart:{GuestSessionId}` jest usuwany.

### 4.2. Składanie zamówienia

Klient przechodzi do checkoutu i podaje:

- dane kupującego;
- dane odbiorcy przesyłki;
- adres dostawy;
- dane kontaktowe;
- opcjonalne dane do faktury.

Kupujący i odbiorca mogą być różnymi osobami.

Po zebraniu danych system pobiera aktualne ceny produktów, oblicza wartość produktów i koszt dostawy, a następnie tworzy zamówienie w stanie `Reserving` i rozpoczyna proces rezerwacji. Żądanie złożenia zamówienia zawiera nagłówek `Idempotency-Key` generowany przez klienta (zapisywany jako `Order.IdempotencyKey`), co zapobiega utworzeniu duplikatu przy ponowieniu żądania.

Wraz z kluczem zapisywany jest skrót SHA-256 treści żądania (`Order.RequestHash`). Ponowienie z tym samym kluczem, ale inną treścią (np. inną ilością), jest błędem klienta i kończy się odpowiedzią 422. Bez tego sprawdzenia klient dostałby pierwotne zamówienie i mógłby uznać, że złożył zmienione.

Ceny są pobierane z apteki w chwili składania zamówienia, więc mogą różnić się od pokazanych w koszyku. Kwota do zapłaty jest zwracana w odpowiedzi i widoczna na stronie płatności. Ewentualne rozszerzenie: klient przesyła oczekiwaną kwotę, a system odrzuca zamówienie, jeżeli różnica przekracza próg.

Przy utworzeniu zamówienia generowany jest token śledzenia (patrz 9.3), zwracany w odpowiedzi na złożenie zamówienia. Ponowienie żądania z tym samym `Idempotency-Key` zwraca ten sam token, dzięki czemu klient, który nie otrzymał pierwszej odpowiedzi, nie traci dostępu do zamówienia.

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

**Niedostępność apteki** jest obsługiwana zależnie od etapu:

| Sytuacja | Zachowanie |
|---|---|
| Apteka nieaktywna w rejestrze (`IsActive = false`) | Odrzucenie zamówienia przed utworzeniem (404). |
| System apteki nie odpowiada przy pobieraniu cen | Zamówienie nie jest tworzone, odpowiedź 503. Klient może ponowić żądanie. |
| Timeout rezerwacji | Zamówienie pozostaje w `Reserving` (202). Ponowienie z tym samym kluczem lub uzgadnianie stanu rozstrzyga wynik (8.1, 8.6). |
| Apteka odrzuca rezerwację (brak towaru, limity prawne) | `Canceled` z przyczyną. |
| Apteka niedostępna po opłaceniu zamówienia | `SubmitOrder` jest ponawiany przez Outbox z exponential backoff. Po wyczerpaniu prób następuje alert i decyzja operatora, a w razie potrzeby `Refunding`. |

### 4.4. Płatność

Po potwierdzeniu rezerwacji system zapisuje rekord `Payment` ze statusem `Pending` i własnym kluczem idempotencji (`Payment.IdempotencyKey`), a następnie inicjuje płatność przez Payment Provider API. Klient otrzymuje adres strony płatności.

System nie uznaje płatności za zakończoną na podstawie samego przekierowania klienta na stronę operatora. Źródłem informacji o wyniku płatności jest zweryfikowany webhook operatora.

Przetwarzanie webhooka płatności:

1. API weryfikuje podpis powiadomienia oraz jego znacznik czasu. Powiadomienia starsze niż okno tolerancji (np. 5 minut) są odrzucane, co chroni przed odtworzeniem przechwyconego żądania także po usunięciu starych wpisów z `WebhookInbox` (5.11).
2. API zapisuje zdarzenie w `WebhookInbox` (duplikaty są odrzucane przez ograniczenie unikalności) i odpowiada HTTP 200.
3. Background Worker odnajduje płatność po naszym identyfikatorze przekazanym operatorowi i sprawdza zgodność identyfikatora operacji u operatora. Zamówienie jest wyznaczane przez płatność, a nie przez dane z webhooka.
4. Background Worker weryfikuje kwotę i walutę. Dla zdarzeń zmieniających stan finansowy (sukces płatności, zwrot) może dodatkowo potwierdzić status w API operatora, jeżeli kontrakt operatora tego wymaga lub podpis nie obejmuje całej treści.
5. W jednej transakcji aktualizuje status płatności, status zamówienia, zapisuje wpis `OrderStatusHistory` oraz wiadomość Outbox `SubmitOrder`.

**Czas płatności.** O tym, czy płatność zdążyła przed wygaśnięciem rezerwacji, decyduje czas zdarzenia u operatora (`occurredAt`), a nie czas dostarczenia webhooka. Czas jest porównywany w UTC: przesunięcie strefowe z wartości jest uwzględniane, a wartość bez przesunięcia oznacza UTC, niezależnie od strefy hosta. Zdarzenie sukcesu bez tego pola nie zmienia płatności ani zamówienia — wpis Inbox dostaje status `Failed` i czeka na operatora.

**Kolejna próba płatności.** Nieudana próba płatności zmienia jedynie status rekordu `Payment` na `Failed`. Zamówienie pozostaje w stanie `PendingPayment`, a klient może podjąć kolejną próbę przez `POST /orders/{orderId}/payments`, dopóki rezerwacja jest ważna. Kolejna próba tworzy nowy rekord `Payment` z nowym kluczem idempotencji. Jeżeli istnieje płatność `Pending`, endpoint zwraca jej adres, więc powtórzenie żądania nie tworzy drugiej płatności. Gwarantuje to filtrowany indeks unikalny (5.8).

Ponowienie `POST /orders` z tym samym `Idempotency-Key` służy wyłącznie dokończeniu przerwanego żądania (8.1). Wznawia płatność `Pending` albo tworzy pierwszą, jeżeli żądanie zostało przerwane przed jej utworzeniem, ale nigdy nie tworzy nowej próby po nieudanej. Rozdzielenie tych operacji sprawia, że ponowienie żądania po utracie odpowiedzi nie może samo zainicjować kolejnego obciążenia klienta.

Jeżeli rezerwacja wygaśnie bez opłacenia zamówienia, zamówienie przechodzi do stanu `Expired` (patrz 8.4).

**Statusy płatności a statusy zamówienia.** Maszyny stanów `Payment` i `Order` są niezależne. Operator jest źródłem prawdy o płatności, tak jak apteka o stanach magazynowych. Adapter `IPaymentClient` mapuje statusy operatora na lokalne:

- stany pośrednie (oczekiwanie na 3-D Secure, autoryzacja, przetwarzanie przez bank) to `Pending`; obsługuje je operator na swojej stronie;
- lokalnie istotne są tylko wyniki końcowe: `Succeeded`, `Failed`, `Canceled`;
- zwroty są osobnymi rekordami `Payment` typu `Refund` z własnym statusem, a częściowy zwrot to zwrot z kwotą mniejszą od kwoty płatności.

Zamówienie zmienia status wyłącznie w reakcji na wynik końcowy płatności (`Succeeded` → `Paid`; zakończony zwrot → `Refunded`).

**Wyścig płatności z wygaśnięciem.** Webhook potwierdzający płatność i zadanie wygaszające rezerwację mogą równocześnie zmieniać to samo zamówienie w stanie `PendingPayment`. Rozstrzyga to optymistyczna kontrola współbieżności:

- `Order.Version` jest tokenem współbieżności zwiększanym przy każdym przejściu stanu. Z dwóch równoległych zapisów udaje się tylko pierwszy, a drugi otrzymuje konflikt (`DbUpdateConcurrencyException`) i jego transakcja jest wycofywana w całości, razem ze statusem płatności i wpisem Outbox.
- Worker traktuje konflikt jak błąd przejściowy: wpis Inbox lub zadanie są ponawiane i za drugim razem widzą aktualny stan zamówienia.
- Jeżeli wygrało wygaśnięcie, ponowione przetworzenie webhooka zastaje zamówienie `Expired`. Płatność jest oznaczana jako `Succeeded`, a zamówienie przechodzi do `Refunding` z wiadomością Outbox zwrotu. Przejście `Expired → Paid` nie istnieje, więc wygasłe zamówienie nie trafi do apteki z nieważną rezerwacją.
- Jeżeli wygrała płatność, zadanie wygaszające zastaje zamówienie `Paid` i je pomija.

Przebieg pokazuje diagram 4.12. Zmniejszeniu liczby takich przypadków służy też czas ważności płatności u operatora krótszy od ważności rezerwacji (8.4).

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

**Mapowanie statusów dostawy na status zamówienia.** Status zamówienia zmienia tylko część zdarzeń dostawy:

| Status dostawy (`Delivery.Status`) | Wpływ na zamówienie |
|---|---|
| `Requested`, `Assigned` | Bez zmiany (`ReadyForPickup`). |
| `Failed` (przewoźnik odrzucił zlecenie lub nie przydzielił kuriera) | Bez zmiany. Worker tworzy nowe zlecenie (nowy rekord `Delivery`). Po wyczerpaniu prób następuje decyzja operatora lub `ReadyForPickup → Refunding`. |
| `Canceled` przed odbiorem | Jak `Failed`. |
| `PickedUp` | `ReadyForPickup → InDelivery`. |
| `Delivered` | `InDelivery → Delivered`. |
| `Returning` (doręczenie nieudane, przesyłka wraca) | Bez zmiany (`InDelivery`). Klient otrzymuje powiadomienie. |
| `ReturnedToPharmacy` (apteka potwierdziła przyjęcie zwrotu) | `InDelivery → Refunding`. |

**Kolejność zdarzeń przewoźnika.** Webhooki mogą przychodzić w innej kolejności, niż zaszły zdarzenia, np. `PickedUp` po `Delivered`. Statusy dostawy są uporządkowane (`Requested` < `Assigned` < `PickedUp` < `Returning` / `Delivered` < `ReturnedToPharmacy`), a każde zdarzenie niesie znacznik czasu przewoźnika. Przyjęte zasady:

- Zdarzenie, które cofnęłoby status, jest ignorowane i logowane, a wpis Inbox oznaczany jako przetworzony. Ponawianie nic by nie zmieniło, a blokowałoby kolejkę.
- Zdarzenie, które przeskakuje stan pośredni (`Delivered`, gdy brak jeszcze `PickedUp`), wykonuje brakujące przejścia zamówienia (`ReadyForPickup → InDelivery → Delivered`). Historia statusów odnotowuje, że stan pośredni został uzupełniony.
- Daty biznesowe (`PickedUpAt`, `DeliveredAt`) pochodzą ze znacznika czasu przewoźnika, a nie z czasu przetworzenia.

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

Przy wydaniu przesyłki odbiorca podaje kurierowi kod odbioru. Kod potwierdza, że przesyłka trafiła do właściwej osoby.

**Kod odbioru trafia wyłącznie do odbiorcy.** Jest wysyłany SMS-em na numer odbiorcy (`DeliveryDetails.PhoneNumber`), gdy kurier odbierze przesyłkę z apteki. Nie jest zwracany przez `GET /orders/{orderId}` ani wysyłany przez SignalR. Powody:

- odbiorca może być inną osobą niż kupujący i nie mieć dostępu do linku śledzenia;
- token śledzenia jest przekazywany w linku, który może zostać przesłany dalej lub wycieknąć. Gdyby widok śledzenia pokazywał kod, wyciek tokenu pozwalałby odebrać cudzą przesyłkę.

Jeżeli przewoźnik sam generuje kod (np. PIN w swojej aplikacji) i sam dostarcza go odbiorcy, system korzysta z jego mechanizmu i nie przechowuje kodu (`Delivery.HandoverCode` pozostaje pusty).

Po otrzymaniu potwierdzenia dostarczenia system aktualizuje status dostawy i zamówienia na `Delivered`. Na tym proces się kończy.

Klient otrzymuje powiadomienie o zakończeniu realizacji zamówienia.

**Nieudane doręczenie.** Jeżeli odbiorca jest nieobecny, kurier ponawia próbę zgodnie z polityką przewoźnika. Jeśli doręczenie nadal się nie uda:

1. Przesyłka wraca do apteki, a dostawa przechodzi do `Returning`. Zamówienie pozostaje w `InDelivery`, a klient otrzymuje powiadomienie.
2. Apteka potwierdza przyjęcie zwrotu, dostawa przechodzi do `ReturnedToPharmacy`, a zamówienie do `Refunding`.
3. O dalszym postępowaniu ze zwróconym towarem decyduje apteka zgodnie z przepisami (założenie 21).

Zwrot pieniędzy następuje dopiero po potwierdzeniu zwrotu towaru, a nie w chwili nieudanego doręczenia, ponieważ przesyłka może jeszcze zostać doręczona przy kolejnej próbie przewoźnika. Alternatywa do decyzji biznesowej: zamiast zwrotu pieniędzy ponowna wysyłka (nowy rekord `Delivery`, zamówienie wraca do `ReadyForPickup`). Wymaga ona dodatkowego przejścia stanu i ustalenia, kto ponosi koszt ponownej dostawy.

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
    InDelivery --> Refunding : przesyłka zwrócona do apteki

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

Każde przejście zwiększa `Order.Version`. Równoległe próby zmiany stanu tego samego zamówienia są rozstrzygane przez optymistyczną kontrolę współbieżności (4.4, 5.1). Nie istnieje przejście `Expired → Paid`: płatność, która dotrze po wygaśnięciu, jest zwracana.

### 4.12. Diagram sekwencji — scenariusze błędów

Diagram 4.10 przedstawia ścieżkę poprawną. Poniżej trzy najważniejsze scenariusze błędów: timeout rezerwacji, wyścig płatności z wygaśnięciem i spóźniona płatność.

```mermaid
sequenceDiagram
    autonumber

    actor Customer as Klient
    participant API as ASP.NET Core API
    participant DB as SQL Server
    participant Pharmacy as Pharmacy API
    participant Payment as Payment Provider API
    participant Worker as Background Worker

    Note over Customer,Worker: A. Timeout rezerwacji - wynik nieznany
    Customer->>API: POST /orders (Idempotency-Key K)
    API->>DB: Order = Reserving, Reservation = Pending (klucz R)
    API->>Pharmacy: ReserveItems (Idempotency-Key R)
    Note over API,Pharmacy: Brak odpowiedzi w 5 s - rezerwacja mogła się udać
    API-->>Customer: 202 Accepted (Order = Reserving)
    Customer->>API: POST /orders (K) - ponowienie
    API->>Pharmacy: ReserveItems (R) - ten sam klucz
    Pharmacy-->>API: Istniejąca rezerwacja (bez drugiej rezerwacji)
    API->>DB: Reservation = Confirmed, Order = PendingPayment
    API-->>Customer: PaymentUrl

    Note over Customer,Worker: B. Płatność i wygaśnięcie w tej samej chwili (Order.Version = 2)
    par Zadanie wygaszające
        Worker->>DB: Order = Expired (Version 2 -> 3)
    and Przetwarzanie webhooka płatności
        Worker->>DB: Payment = Succeeded, Order = Paid (Version 2 -> 3)
    end
    Note over DB: Zapisuje się tylko pierwsza transakcja, druga dostaje konflikt współbieżności i jest wycofana
    Worker->>DB: Ponowienie przegranej operacji na aktualnym stanie

    Note over Customer,Worker: C. Płatność dociera po wygaśnięciu (wygrało wygaśnięcie)
    Worker->>DB: Claim WebhookInbox (Order = Expired)
    Worker->>DB: Payment = Succeeded, Order = Refunding, Outbox RefundPayment (1 transakcja)
    Worker->>Payment: Refund (Idempotency-Key)
    Payment-->>Worker: RefundAccepted
    Payment->>API: Refund webhook
    API->>DB: Insert WebhookInbox
    Worker->>DB: Refund = Succeeded, Order = Refunded
```

---

## 5. Model danych

Poniższy model przedstawia dane przechowywane w lokalnej bazie SQL Server. Nie obejmuje wewnętrznych danych apteki, operatora płatności ani przewoźnika.

### 5.1. Zasady modelu

1. Jedno zamówienie jest przypisane do jednej apteki.
2. Dane produktów, cen, kupującego, odbiorcy i faktury są zapisywane jako snapshot. Zmiany w katalogu lub danych klienta nie wpływają na historyczne zamówienia.
3. Dane kupującego, odbiorcy i faktury są modelowane jako **value objects** (bez własnych identyfikatorów) i przechowywane w osobnej tabeli `OrderPersonalData` (patrz 5.4).
4. `Reservation` jest lokalnym odwzorowaniem rezerwacji, a nie źródłem prawdy o dostępności.
5. Jedno zamówienie może posiadać wiele prób płatności, zwrotów i zleceń dostawy.
6. Każda zmiana statusu zamówienia jest zapisywana w `OrderStatusHistory` w tej samej transakcji. `Order.Version` służy do optymistycznej kontroli współbieżności pomiędzy API i Background Workerem. Jest to liczba całkowita zwiększana przez model domenowy przy każdym przejściu stanu, a nie techniczny `rowversion`. Wersja ma znaczenie biznesowe (rośnie tylko przy zmianie stanu), więc może służyć klientowi do porządkowania zdarzeń SignalR (3.5) i jako ETag.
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
| PharmacyName           | string      | Snapshot nazwy apteki (sprzedawcy) z chwili złożenia zamówienia.        |
| PharmacyAddress        | Address     | Snapshot adresu apteki (sprzedawcy).                                    |
| CustomerId             | Guid?       | Identyfikator zalogowanego klienta, jeśli dotyczy.                      |
| Status                 | OrderStatus | Aktualny status zamówienia (patrz 4.11).                                |
| ItemsAmount            | decimal     | Wartość produktów brutto.                                               |
| DeliveryFee            | decimal     | Koszt dostawy brutto.                                                   |
| TotalAmount            | decimal     | Łączna kwota do zapłaty (`ItemsAmount + DeliveryFee`).                  |
| Currency               | string      | Waluta zamówienia (ISO 4217).                                           |
| IdempotencyKey         | string      | Wartość nagłówka `Idempotency-Key` z żądania `POST /orders`. Unikalny.  |
| RequestHash            | string      | Skrót SHA-256 treści żądania `POST /orders` (wykrywanie ponowień z inną treścią, 4.2). |
| TrackingTokenHash      | string      | Skrót tokenu śledzenia zamówienia (patrz 9.3).                          |
| TrackingTokenExpiresAt | DateTime    | Data wygaśnięcia tokenu śledzenia.                                      |
| CancellationReason     | string?     | Przyczyna anulowania, wygaśnięcia lub zwrotu.                           |
| Version                | int         | Wersja rekordu (optymistyczna kontrola współbieżności).                 |
| CreatedAt              | DateTime    | Data utworzenia.                                                        |
| UpdatedAt              | DateTime    | Data ostatniej aktualizacji.                                            |

`TotalAmount` jest przechowywany mimo możliwości wyliczenia, ponieważ stanowi kwotę zatwierdzoną przez klienta i weryfikowaną w webhooku płatności.

`PharmacyName` i `PharmacyAddress` są snapshotem, ponieważ apteka jest sprzedawcą (założenie 21). Potwierdzenie zamówienia i dokumenty muszą wskazywać sprzedawcę z chwili zakupu, nawet jeśli dane apteki w rejestrze później się zmienią.

### 5.4. OrderPersonalData

Dane osobowe związane z zamówieniem, wydzielone z tabeli `Order` w celu kontroli dostępu i anonimizacji po upływie okresu przechowywania (9.1). Relacja 1:1 z `Order`, kluczem głównym jest `OrderId`. W EF Core tabela jest mapowana jako owned types encji `Order`.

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

| Pole                    | Typ         | Opis                                   |
| ----------------------- | ----------- | -------------------------------------- |
| Type                    | InvoiceType | `Person` lub `Company`.                |
| FirstName               | string?     | Imię (faktura na osobę prywatną).      |
| LastName                | string? | Nazwisko (faktura na osobę prywatną).  |
| CompanyName             | string? | Nazwa firmy.                           |
| TaxIdentificationNumber | string? | Numer identyfikacji podatkowej.        |
| Address                 | Address | Adres do faktury.                      |

Wymagane jest podanie `CompanyName` i `TaxIdentificationNumber` (faktura na firmę) albo `FirstName` i `LastName` (faktura na osobę prywatną). Niepuste pole `Type` pozwala jednoznacznie odróżnić brak faktury od faktury z pustymi polami opcjonalnymi.

### 5.5. OrderItem

| Pole        | Typ     | Opis                                                 |
| ----------- | ------- | ---------------------------------------------------- |
| Id          | Guid    | Identyfikator pozycji.                               |
| OrderId     | Guid    | Identyfikator zamówienia.                            |
| ProductId   | string  | Identyfikator produktu w Pharmacy API.               |
| ProductName | string  | Snapshot nazwy produktu.                             |
| Strength    | string? | Snapshot dawki lub mocy (np. „500 mg”).              |
| Form        | string? | Snapshot postaci (np. „tabletki powlekane”).         |
| PackageSize | string? | Snapshot wielkości opakowania (np. „24 szt.”).       |
| Gtin        | string? | Kod GTIN/EAN opakowania, jeżeli apteka go udostępnia. |
| UnitPrice   | decimal | Cena jednostkowa brutto z chwili składania zamówienia. |
| VatRate     | decimal | Stawka VAT produktu (wymagana do faktury).           |
| Quantity    | int     | Zamówiona ilość.                                     |

Wartość pozycji jest wyliczana jako `UnitPrice * Quantity`.

Sama nazwa handlowa nie identyfikuje jednoznacznie produktu leczniczego: ten sam lek występuje w różnych dawkach, postaciach i opakowaniach. Snapshot tych cech pozwala ustalić, co dokładnie zostało sprzedane (reklamacja, korekta dokumentu sprzedaży, kontakt z klientem po wycofaniu produktu z obrotu), nawet gdy katalog apteki się zmieni. Pola są opcjonalne, bo zależą od danych udostępnianych przez Pharmacy API.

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
| NeedsReview       | bool          | Sprzeczne zdarzenia od operatora; do wyjaśnienia nie powstają nowe próby płatności. |
| CreatedAt         | DateTime      | Data utworzenia.                                                |
| UpdatedAt         | DateTime      | Data aktualizacji.                                              |

Jedno zamówienie może posiadać wiele prób płatności (np. po nieudanej pierwszej próbie) oraz zwroty. W danym momencie może jednak istnieć tylko jedna płatność w stanie `Pending` — zapewnia to filtrowany indeks unikalny na `OrderId`, który chroni przed utworzeniem dwóch płatności przy równoległych ponowieniach tego samego żądania.

Nowa próba powstaje dopiero wtedy, gdy poprzednia ma status końcowy `Failed` lub `Canceled` i żadna płatność zamówienia nie zakończyła się sukcesem. Ponawianie żądań nie prowadzi więc do dwóch płatności w toku. Operator może jednak, wbrew wcześniejszej odmowie, potwierdzić płatność, którą uznaliśmy za nieudaną. Takiego zdarzenia nie wolno zgubić ani rozstrzygać automatycznie (klient może właśnie płacić ponownie): płatność dostaje znacznik `NeedsReview`, który blokuje kolejne próby, wpis `WebhookInbox` otrzymuje status `Failed`, powstaje alert, a operator systemu uzgadnia stan z operatorem płatności i w razie potrzeby zwraca środki. Płatność potwierdzona dla zamówienia już opłaconego lub zamkniętego jest zapisywana jako `Succeeded` i zwracana (8.3).

Rekordy `Payment` są chronione przed równoległym nadpisaniem przez techniczny token współbieżności (`rowversion`): dwa różne zdarzenia tej samej płatności przetwarzane jednocześnie nie mogą oba się zapisać.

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
| HandoverCode       | string?        | Kod odbioru przekazywany przewoźnikowi oraz odbiorcy SMS-em (4.8). Pusty, gdy kod generuje przewoźnik. Nie jest udostępniany w widoku śledzenia. |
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
| Sequence       | int          | `Order.Version` po zmianie; porządkuje historię. |
| PreviousStatus | OrderStatus? | Poprzedni status.                      |
| NewStatus      | OrderStatus  | Nowy status.                           |
| ChangedAt      | DateTime     | Data zmiany statusu.                   |
| Reason         | string?      | Przyczyna zmiany.                      |
| TraceId        | string?      | Identyfikator śladu technicznego.      |

Historia pozwala odtworzyć przebieg realizacji zamówienia i diagnozować nieoczekiwane przejścia stanów. Jest porządkowana po `Sequence`, a nie po `ChangedAt`: jedna transakcja może wykonać dwa przejścia (np. `Expired → Refunding`) z tym samym czasem.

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

#### 5.11.3. Retencja tabel infrastrukturalnych

Obie tabele rosną z każdym zamówieniem, a przetworzone wpisy służą już tylko diagnostyce. Zadanie okresowe Workera usuwa je partiami, aby nie blokować tabel:

| Wpisy | Okres przechowywania | Uzasadnienie |
|---|---|---|
| `Processed` | 30 dni (konfigurowalne) | Diagnostyka i analiza incydentów. Dłużej nie są potrzebne, bo skutki zdarzeń są zapisane w encjach domenowych i `OrderStatusHistory`. |
| `Failed` | Do rozwiązania przez operatora, potem jak `Processed` | Wymagają interwencji (8.5). |
| `Pending`, `Processing` | Nie są usuwane | Czekają na przetworzenie. |

Okres przechowywania `WebhookInbox` musi być dłuższy niż okres, w którym dostawcy ponawiają dostarczenie powiadomień, inaczej usunięcie wpisu pozwoliłoby przetworzyć duplikat. Przed odtworzeniem starszych powiadomień chroni dodatkowo okno czasowe znacznika czasu (4.4). `WebhookInbox.Payload` może zawierać dane osobowe (np. dane odbiorcy w zdarzeniach przewoźnika), więc retencja ogranicza też ich przechowywanie.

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
| `DeliveryStatus` | `Requested`, `Assigned`, `PickedUp`, `Delivered`, `Returning`, `ReturnedToPharmacy`, `Failed`, `Canceled` |
| `ProcessingStatus` | `Pending`, `Processing`, `Processed`, `Failed` |
| `InvoiceType` | `Person`, `Company` |
| `PharmacyProvider` | Lista obsługiwanych integracji, np. `ProviderA`, `ProviderB` |

`ReservationStatus.Consumed` oznacza, że rezerwacja została wykorzystana do realizacji zamówienia przez aptekę. `ProcessingStatus.Failed` oznacza wpis, który przekroczył limit prób albo zakończył się błędem biznesowym i wymaga interwencji operatora. `DeliveryStatus.Failed` oznacza, że zlecenie nie zostało zrealizowane przed odbiorem przesyłki (przewoźnik je odrzucił lub nie przydzielił kuriera). Nieudane doręczenie po odbiorze to `Returning` i `ReturnedToPharmacy` (4.8).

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
        string PharmacyName
        Address PharmacyAddress
        Guid CustomerId
        string Status
        decimal ItemsAmount
        decimal DeliveryFee
        decimal TotalAmount
        string Currency
        string IdempotencyKey UK
        string RequestHash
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
        string Invoice_Type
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
        string Strength
        string Form
        string PackageSize
        string Gtin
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
        bool NeedsReview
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
        int Sequence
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
| Płatność nie powiodła się | Zamówienie pozostaje w `PendingPayment`. Klient może ponowić płatność (`POST /orders/{orderId}/payments`) do czasu wygaśnięcia rezerwacji. |
| Rezerwacja wygasła bez płatności | Zwolnienie rezerwacji, anulowanie płatności `Pending` u operatora, zamówienie przechodzi do `Expired` (8.4). |
| Płatność dotarła po wygaśnięciu rezerwacji | Zwrot płatności (`Expired → Refunding`). System nie próbuje ponownie rezerwować: wymagałoby to przejścia `Expired → Paid`, a towar mógł już zostać sprzedany. Klient może złożyć nowe zamówienie. |
| Płatność potwierdzona dla zamówienia już opłaconego lub zamkniętego | Zwrot tej płatności. Status zamówienia się nie zmienia, chyba że zamówienie jest `Expired` (wtedy `Refunding`). |
| Apteka odrzuciła opłacone zamówienie (np. rezerwacja wygasła po jej stronie) | Ponowna próba rezerwacji z nowym kluczem. Jeśli niemożliwa — `Paid → Refunding`. |
| Apteka nie przygotowała zamówienia | Anulowanie realizacji i zwrot płatności. |
| Nie udało się zamówić kuriera | Ponowienie próby. Po wyczerpaniu prób — obsługa ręczna lub zwrot płatności. |
| Doręczenie nieudane | Zwrot towaru do apteki, a po jego potwierdzeniu zwrot płatności (4.8). |

### 8.4. Wygaśnięcie rezerwacji

Rezerwacje mają ograniczony czas ważności.

Background Worker okresowo wyszukuje zamówienia w stanie `PendingPayment`, których rezerwacje wygasły. W jednej transakcji oznacza rezerwację jako `Expired`, przenosi zamówienie do stanu `Expired` i zapisuje wiadomości Outbox:

- `ReleaseReservation` — zwolnienie rezerwacji przez Pharmacy API;
- `CancelPayment` — anulowanie płatności `Pending` u operatora, aby klient nie mógł jej dokończyć.

Operacja musi być idempotentna. System nie może zakładać, że lokalny status automatycznie odzwierciedla stan po stronie apteki.

Zmiana stanu zamówienia podlega kontroli współbieżności (`Order.Version`). Jeżeli w tym samym czasie webhook potwierdził płatność, wygaśnięcie przegrywa i jest pomijane przy ponowieniu (4.4).

Anulowanie płatności u operatora może się nie udać, bo klient właśnie ją zakończył. Wtedy nadejdzie webhook sukcesu, a płatność zostanie zwrócona (8.3).

Aby takie przypadki były rzadkie:

- płatność jest tworzona z czasem ważności u operatora (jeżeli operator to obsługuje) krótszym od pozostałego czasu rezerwacji, z marginesem na dostarczenie webhooka (np. 2 minuty);
- zamówienie wygasa lokalnie dopiero po upływie tego marginesu, a nie dokładnie w chwili `Reservation.ExpiresAt`.

### 8.5. Retry i Circuit Breaker

Dla integracji zewnętrznych stosowane są:

- timeouty (maksymalnie 5 s na wywołanie);
- ponawianie błędów przejściowych z exponential backoff;
- Circuit Breaker;
- ograniczenie liczby prób, dobrane tak, by przetrwać wielogodzinną awarię dostawcy (przy backoffie ograniczonym do 5 minut np. 50 prób to około 3,5 godziny);
- oznaczanie trwale nieprzetwarzalnych operacji jako `Failed` oraz generowanie alertów wymagających interwencji operatora.

Ponawiane są wyłącznie błędy techniczne (problemy sieciowe, timeouty, chwilowa niedostępność usługi). Błędy biznesowe — brak dostępności produktu, odrzucenie płatności, błędy walidacji — nie są ponawiane automatycznie.

### 8.6. Uzgadnianie stanu

Aby spełnić wymaganie NFR-04, Background Worker okresowo (np. co minutę) wyszukuje operacje, które pozostają w stanie przejściowym dłużej niż oczekiwano — rezerwacje `Pending`, płatności `Pending`, zamówienia `SubmittedToPharmacy` lub dostawy `Requested` — i odpytuje odpowiednie API o ich aktualny status. Pozwala to wykryć zgubione webhooki oraz operacje, których wynik nie dotarł z powodu timeoutu.

---

## 9. Bezpieczeństwo i prywatność

### 9.1. Dane klientów

System ogranicza zakres zbieranych danych do informacji niezbędnych do realizacji zamówienia.

Dane osobowe kupującego, odbiorcy i faktury są przechowywane w tabeli `OrderPersonalData`, oddzielnie od danych zamówienia. Dostęp do nich jest kontrolowany na poziomie aplikacji.

Szczególną uwagę należy zwrócić na dane dotyczące produktów leczniczych, ponieważ historia zakupów może ujawniać informacje o zdrowiu klienta.

**Retencja danych osobowych.** Dane zamówienia nie mogą zostać zanonimizowane od razu po dostawie, ponieważ są potrzebne m.in. do:

- dokumentacji księgowej i podatkowej (dane do faktury);
- obsługi reklamacji i roszczeń;
- dokumentacji sprzedaży wysyłkowej prowadzonej przez aptekę.

Okresy przechowywania wynikają z tych obowiązków i muszą zostać ustalone z działem prawnym (założenie 21). Dokument nie przyjmuje konkretnych wartości.

Po upływie najdłuższego z nich zadanie okresowe anonimizuje `OrderPersonalData` (nadpisuje dane osobowe), a zamówienie z pozycjami pozostaje do celów statystycznych. Wydzielenie tabeli sprawia, że anonimizacja dotyczy jednego miejsca.

Pozostałe dane:

- wpisy `WebhookInbox` są usuwane zgodnie z 5.11.3;
- lokalizacja kuriera w Redis jest usuwana po zakończeniu dostawy (5.12);
- logi nie zawierają danych osobowych, a jedynie identyfikatory (`OrderId`, `TraceId`).

### 9.2. Dostęp kuriera

Kurier otrzymuje wyłącznie dane niezbędne do wykonania dostawy (patrz 4.6). Nie ma dostępu do:

- danych faktury;
- danych płatności;
- historii zamówień klienta;
- listy zakupionych produktów.

### 9.3. Śledzenie zamówienia

Dla niezalogowanych klientów śledzenie zamówienia jest dostępne za pomocą nieprzewidywalnego tokenu, generowanego przy utworzeniu zamówienia i przekazywanego klientowi w linku do śledzenia. Aplikacja kliencka przesyła token w nagłówku `X-Tracking-Token`, a nie w adresie URL, aby nie trafiał do logów serwerów pośredniczących. W bazie przechowywany jest wyłącznie skrót tokenu (`Order.TrackingTokenHash`).

Token jest wyliczany jako HMAC-SHA256 z identyfikatora zamówienia i klucza idempotencji, z użyciem sekretu znanego tylko serwerowi. Dzięki temu ponowienie `POST /orders` z tym samym kluczem zwraca ten sam token bez przechowywania tokenu w postaci jawnej.

**Skąd bierze się nieprzewidywalność.** Bezpieczeństwo tokenu opiera się na sekrecie, a nie na danych wejściowych. `OrderId` i klucz idempotencji mogą być znane atakującemu, a mimo to bez sekretu nie da się wyliczyć ani odgadnąć wyniku HMAC. Wymaganie entropii dotyczy więc sekretu: co najmniej 256 bitów z kryptograficznego generatora liczb losowych. Wynik HMAC-SHA256 ma 256 bitów, więc odgadnięcie tokenu metodą prób jest niewykonalne.

Rozważana alternatywa: losowy token przechowywany wyłącznie jako skrót. Nie pozwala on zwrócić tego samego tokenu przy ponowieniu żądania (8.1). Wymagałby przechowywania tokenu w postaci zaszyfrowanej, czyli i tak klucza, którym trzeba zarządzać.

**Zarządzanie sekretem:**

- sekret jest przechowywany w magazynie sekretów (np. Azure Key Vault), a nie w repozytorium ani w obrazie kontenera;
- dostęp do niego ma wyłącznie tożsamość aplikacji;
- rotacja sekretu unieważnia wszystkie wydane tokeny. Dlatego przebiega z okresem przejściowym: nowe tokeny są wyliczane nowym kluczem, a weryfikacja akceptuje klucz bieżący i poprzedni (token niesie identyfikator klucza) do czasu wygaśnięcia tokenów wydanych starym kluczem;
- w razie wycieku sekretu rotacja natychmiastowa jest świadomym unieważnieniem wszystkich tokenów. Klienci odzyskują dostęp przez link wysłany ponownie na adres e-mail kupującego.

Token:

- ma 256 bitów i jest nieprzewidywalny bez znajomości sekretu serwera;
- uprawnia do odczytu statusu zamówienia i lokalizacji kuriera oraz do rozpoczęcia nowej próby płatności za to zamówienie (`POST /orders/{orderId}/payments`). Nie pozwala zmienić danych zamówienia ani odczytać danych osobowych. Najgorszym skutkiem wycieku w zakresie płatności jest to, że obca osoba opłaci cudze zamówienie;
- może zostać unieważniony przez wygenerowanie nowego tokenu (do wyliczenia HMAC dołączana jest wtedy wersja tokenu zapisana w zamówieniu);
- ma określony czas ważności (`TrackingTokenExpiresAt`).

Samo `OrderId` nie jest sekretem umożliwiającym dostęp do danych zamówienia.

### 9.4. Ochrona przed nadużyciami

`POST /orders` jest dostępny anonimowo i rezerwuje towar bez płatności. Bez ograniczeń automat mógłby zablokować cały stan magazynowy apteki na czas ważności rezerwacji i powtarzać to bez końca. Stosowane zabezpieczenia:

- rate limiting na adres IP i sesję dla `POST /orders` oraz endpointów płatności (middleware ASP.NET Core, docelowo także na bramie lub WAF);
- limit ilości na pozycję i liczby pozycji w zamówieniu;
- limit jednocześnie nieopłaconych zamówień dla jednego numeru telefonu, adresu e-mail i sesji;
- CAPTCHA lub wymaganie konta po wykryciu nietypowego ruchu;
- monitoring odsetka rezerwacji wygasających bez płatności (10.3).

### 9.5. Płatności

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
| Wydanie przesyłki niewłaściwej osobie | Kod odbioru wysyłany wyłącznie odbiorcy i weryfikowany przez kuriera. Kod nie jest widoczny w widoku śledzenia (4.8). |
| Ograniczenia prawne sprzedaży leków bez recepty | Weryfikacja limitów przez aptekę podczas rezerwacji (założenie 19). |
| Niejasny podział odpowiedzialności prawnej za sprzedaż wysyłkową | Apteka jako sprzedawca (założenie 21); weryfikacja prawna i umowy z aptekami oraz przewoźnikiem przed wdrożeniem. |
| Równoległa zmiana stanu zamówienia (płatność i wygaśnięcie) | Optymistyczna kontrola współbieżności (`Order.Version`), ponowienie przegranej operacji, brak przejścia `Expired → Paid` (4.4). |
| Wyciek sekretu tokenów śledzenia | Magazyn sekretów, rotacja z okresem przejściowym, unieważnienie wszystkich tokenów w razie wycieku (9.3). |
| Odtworzenie przechwyconego webhooka | Podpis, unikalność zdarzenia i okno czasowe znacznika czasu (4.4). |
| Blokowanie stanu magazynowego anonimowymi zamówieniami | Rate limiting i limity nieopłaconych zamówień (9.4). |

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
Polling przez klienta — prostszy, ale przy 10 000 aktywnych klientów i odświeżaniu co kilka sekund generuje duży ruch i nie spełnia NFR-07. Server-Sent Events — wystarczające (komunikacja jednokierunkowa), ale SignalR zapewnia automatyczny wybór transportu, backplane Redis i grupy klientów bez dodatkowej implementacji. Zapis lokalizacji w SQL Server — zbędny, bo wartość ma tylko ostatnia pozycja. Historia trasy nie jest przechowywana także ze względu na minimalizację danych: ujawnia adres i zwyczaje odbiorcy. Jeżeli będzie potrzebna do wyjaśnienia reklamacji, można ją pobrać od przewoźnika dla konkretnej dostawy.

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

Koszyk po stronie serwera pozwala też scalić koszyk gościa z koszykiem klienta w chwili zalogowania, według reguł opisanych w 4.1. Przy koszyku w local storage scalanie musiałaby wykonywać każda aplikacja kliencka osobno.

**Konsekwencje**
Utrata danych Redis oznacza utratę koszyków (NFR-09). Jest to akceptowalne, bo koszyk nie zawiera zobowiązań — klient może go odtworzyć.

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

Przykładowy kod (.NET 10, ASP.NET Core minimal API, EF Core, SQL Server) obejmuje wycinek procesu od złożenia zamówienia do przekazania opłaconego zamówienia do apteki. Ten fragment zawiera najwięcej decyzji dotyczących spójności: atomową rezerwację, idempotencję, weryfikację płatności oraz Inbox/Outbox. Instrukcja uruchomienia znajduje się w `README.md`.

### 13.1. Zakres funkcjonalny

| Element | Opis |
|---|---|
| `POST /orders` | Snapshot cen z apteki → zamówienie w stanie `Reserving` → atomowa rezerwacja → `PendingPayment` → inicjowanie płatności. Zwraca `PaymentUrl` i token śledzenia. Ponowienie z tym samym kluczem wznawia przerwany krok, ale nie tworzy nowej płatności po nieudanej. Ponowienie z inną treścią zwraca 422. Adres e-mail kupującego jest sprawdzany składniowo (bez spacji, domena z rozszerzeniem); błędny kończy się odpowiedzią 400. Istnienie skrzynki nie jest weryfikowane. |
| `POST /orders/{id}/payments` | Nowa próba płatności po nieudanej lub anulowanej; wymaga nagłówka `X-Tracking-Token`, zamówienie musi być w `PendingPayment`, mieć ważną rezerwację i żadnej płatności do wyjaśnienia (w przeciwnym razie 409). Wznawia istniejącą płatność `Pending` zamiast tworzyć drugą. |
| Pole `paymentState` | Odpowiedź `POST /orders` dla zamówienia w `PendingPayment` mówi, co dalej: `Ready`, `ProviderUnavailable` (ponów to samo żądanie), `PreviousAttemptFailed`, `ReservationExpired`, `AlreadyPaid`, `UnderReview`. |
| `POST /webhooks/payments` | Weryfikacja podpisu HMAC i zapis w `WebhookInbox`. |
| Inbox Worker | Weryfikacja kwoty i waluty, `Payment = Succeeded`, `Order = Paid`, wpis Outbox — w jednej transakcji. |
| Outbox Worker | Wiadomość `SubmitOrder`: przekazanie zamówienia do apteki, `Reservation = Consumed`, `Order = SubmittedToPharmacy`. |
| `GET /orders/{id}` | Status, kwoty, pozycje i historia statusów. Wymaga nagłówka `X-Tracking-Token`. |
| `POST /dev/payments/{id}/complete` | Tylko w środowisku Development: symulacja operatora płatności wysyłającego podpisany webhook. |

### 13.2. Struktura kodu i CQRS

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

### 13.3. Odwzorowanie mechanizmów z dokumentu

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
| Ponowienia i błędy trwałe (8.5) | Exponential backoff do 5 minut, domyślnie 50 prób. Wpis, który trafia w `Failed` (wyczerpane próby lub błąd biznesowy), jest logowany jako `Error`. |
| Sprzeczne zdarzenia płatności (5.8) | Sukces po wcześniejszej porażce lub anulowaniu oznacza płatność `NeedsReview` (blokuje nowe próby) i zostawia wpis Inbox jako `Failed` dla operatora; porażka po sukcesie i powtórzenia są ignorowane. |
| Kwoty | Ceny apteki i opłata za dostawę z więcej niż dwoma miejscami po przecinku są odrzucane (422 lub błąd startu), bo baza zaokrągliłaby je, a webhook nie zgodziłby się kwotą. |
| Odrzucenie przez aptekę (4.5, 8.3) | `SubmitOrderResult` rozróżnia przyjęcie i odmowę; odmowa nie jest ponawiana. |
| Współbieżność (4.4) | `Order.Version` i `Payment.RowVersion` jako tokeny współbieżności; konflikt w Workerze to wyjątek, więc wpis Inbox/Outbox jest ponawiany na świeżym stanie. Filtrowany indeks unikalny — jedna płatność `Pending` na zamówienie. |
| Klucze porównywane binarnie | `Order.IdempotencyKey` i `WebhookInbox.ExternalEventId` mają kolację `BIN2`, więc wielkość liter ma znaczenie. |
| Token śledzenia (9.3) | HMAC z identyfikatora zamówienia i klucza idempotencji; w bazie przechowywany jest wyłącznie skrót SHA-256. |
| Adaptery dostawców (ADR-003) | `IPharmacyClient` wybierany po `Pharmacy.Provider` (keyed services) wewnątrz modułu Pharmacies; inne moduły korzystają z `IPharmacyGateway`. Płatności: `IPaymentClient`. |
| API i Worker jako osobne procesy (10.1) | Hosty `Api` i `Worker` korzystają z tych samych modułów i wspólnej bazy; w docker compose działają jako osobne kontenery. |

### 13.4. Świadome uproszczenia

- Nie ma koszyka — pozycje zamówienia są przekazywane w treści `POST /orders`.
- Nie ma endpointu `POST /orders/{orderId}/cancel` (3.5). Anulowanie wymagałoby zwolnienia rezerwacji w aptece, które nie jest zaimplementowane.
- Model danych nie zawiera snapshotu apteki (`PharmacyName`, `PharmacyAddress`) ani cech produktu (`Strength`, `Form`, `PackageSize`, `Gtin`) z 5.3 i 5.5 — fałszywa apteka ich nie udostępnia.
- Webhook płatności nie jest sprawdzany pod kątem okna czasowego (4.4) — chroni go podpis i unikalność `ExternalEventId`. Nie ma retencji Inbox/Outbox (5.11.3), anulowania płatności `Pending` przy wygaśnięciu ani wykonywania zwrotów.
- Sekret tokenów śledzenia jest w konfiguracji, bez magazynu sekretów i rotacji z okresem przejściowym (9.3).
- Koszt dostawy to jedna stała opłata z konfiguracji (`DeliveryPricing`) zamiast cennika (założenie 16).
- Pharmacy API i Payment Provider API są zastąpione implementacjami w pamięci (`FakePharmacyClient`, `FakePaymentClient`). Timeout wywołań jest zaimplementowany, ale retry z circuit breakerem (8.5) nie — byłby konfigurowany na `HttpClient` rzeczywistych adapterów.
- Poza zakresem pozostają: wygaszanie rezerwacji (8.4), uzgadnianie stanu (8.6), zwroty płatności, dostawa, śledzenie kuriera i SignalR.
- Płatność dokonana po wygaśnięciu rezerwacji (według czasu operatora w UTC; sukces bez `occurredAt` trafia do Inbox jako `Failed`) i zamówienie odrzucone przez aptekę przechodzą do `Refunding`, ale sam zwrot nie jest zaimplementowany — wymaga operatora. Przy odrzuceniu przez aptekę nie ma ponownej próby rezerwacji (8.3). Płatność dla zamówienia w innym stanie niż `PendingPayment` jest tylko logowana.
- Nie ma rate limitingu ani limitów nieopłaconych zamówień (9.4), więc anonimowe `POST /orders` może zablokować stan magazynowy.
- Nie ma alertów ani narzędzia dla operatora: wpisy `Failed` są widoczne w logach i w bazie, a ich ponowne przetworzenie wymaga ręcznej zmiany statusu.
- Nowa próba płatności i potwierdzenie poprzedniej nie są serializowane. Pozostaje bardzo wąskie okno: inna próba musiałaby powstać i zostać opłacona pomiędzy odczytem płatności a zapisem nowej.
- Brak uwierzytelniania klientów — dostęp do zamówienia zapewnia wyłącznie token śledzenia. Tokenu nie można unieważnić, bo zamówienie nie przechowuje wersji tokenu (9.3).
- Obserwowalność (NFR-08, 10.3) jest ograniczona do logów: dekorator komend loguje czas i wynik, a `TraceId` jest zapisywany w `OrderStatusHistory` i `OutboxMessage`. Nie ma OpenTelemetry ani metryk, logi nie mają `OrderId` w scope, a Worker nie kontynuuje śladu na podstawie `OutboxMessage.TraceId`.
- Jeden `DbContext` z osobnymi schematami zamiast osobnego kontekstu dla każdego modułu. Dzięki temu zmiany kilku modułów zapisują się w jednej transakcji; klucze obce między modułami są zebrane w jednym miejscu (`Persistence`), więc wydzielenie modułu do osobnej bazy wymaga zmian tylko tam.
- Migracje stosuje host `Api` przy starcie w środowisku Development; docelowo osobny krok wdrożenia.

### 13.5. Testy

- **Testy jednostkowe** — maszyna stanów zamówienia, weryfikacja podpisu webhooka, token śledzenia, atomowość i idempotencja fałszywej apteki, harmonogram ponowień Inbox/Outbox.
- **Testy architektury** — moduły korzystają z innych modułów wyłącznie przez ich projekty `Contracts`; projekty `Domain` i `Contracts` zależą tylko od `SharedKernel`; moduły nie zależą od `Persistence` ani hostów.
- **Testy integracyjne** — host `Api` z procesorami Inbox/Outbox dołączonymi w tym samym procesie i SQL Server uruchamianym przez Testcontainers: happy path, idempotencja (także przy równoległych żądaniach), ponowienie z inną treścią (422), brak towaru, timeout apteki z późniejszym ponowieniem, walidacja, webhook poprawny / zduplikowany / z błędnym podpisem / z niezgodną kwotą / nieudana płatność, nowa próba płatności po nieudanej (oraz brak nowej płatności przy ponowieniu `POST /orders`), równoległa zmiana statusu zamówienia (konflikt `Order.Version`), zdarzenia płatności w złej kolejności, awaria apteki przy `SubmitOrder` i odrzucenie zamówienia przez aptekę, anulowana płatność, płatność po wygaśnięciu rezerwacji, cena z trzema miejscami po przecinku, wygasła rezerwacja, utrata blokady wpisu przez Workera, nieaktualna kopia płatności, dostęp do zamówienia bez tokenu, z cudzym i z wygasłym tokenem. Testy nie uruchamiają dwóch procesów Workera jednocześnie.

---

## 14. Możliwe rozszerzenia

W kolejnych etapach system można rozbudować o:

- obsługę wielu aptek w jednym zamówieniu;
- obsługę recept elektronicznych (z uwagi na ustawodawstwo bez opcji dostawy do domu);
- obsługę zwrotów i reklamacji.
