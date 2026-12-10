# PharmacyReservation

System zamawiania produktów z apteki z dostawą kurierską — design doc oraz przykładowa implementacja fragmentu procesu.

- **Design doc:** [`docs/DesignDoc.md`](docs/DesignDoc.md)
- **Pliki kodu i konfiguracji z opisem:** [`docs/SolutionFiles.md`](docs/SolutionFiles.md)
- **Zakres, struktura projektów i uproszczenia kodu:** [`docs/Implementation.md`](docs/Implementation.md)

## Wymagania

- .NET SDK 10 lub nowszy (projekt jest skierowany na `net10.0`)
- Docker (SQL Server oraz testy integracyjne)

## Struktura

```
docs/                      design doc i plan implementacji
src/
  BuildingBlocks/          SharedKernel (typy bez zależności), BuildingBlocks (CQRS, HTTP, integracje, Inbox/Outbox)
  Modules/<Moduł>/         .Domain, .Contracts (publiczne API modułu) i implementacja — Orders, Payments, Pharmacies, Reservations
  Persistence/             AppDbContext, klucze obce między modułami, migracje
  Hosts/                   Api (HTTP), Worker (procesory Inbox/Outbox), Hosting (wspólna rejestracja modułów)
tests/                     testy jednostkowe (w tym architektury) i integracyjne
```

## Szybki start (bez instalowania SQL Server)

Wystarczy Docker. SQL Server działa w kontenerze, a testy integracyjne same uruchamiają własny kontener przez Testcontainers.

```powershell
docker compose up -d --build     # SQL Server + API (http://localhost:8080/scalar) + Worker
dotnet test --project tests/PharmacyReservation.UnitTests          # bez Dockera
dotnet test --project tests/PharmacyReservation.IntegrationTests   # z Dockerem
```

Uruchamianie API z Visual Studio profilem „Container (Dockerfile)” wymaga działającego kontenera bazy (`docker compose up -d sqlserver`); profil łączy się z nim przez `host.docker.internal`.

## Uruchomienie

Cały stack w kontenerach — SQL Server, API (`http://localhost:8080`) i Worker:

```powershell
docker compose up -d --build
```

Przy małej ilości pamięci przydzielonej Dockerowi obrazy lepiej zbudować po kolei: `docker compose build api`, potem `docker compose build worker`.

Albo tylko baza w kontenerze, a API i Worker lokalnie (API na `http://localhost:5230`):

```powershell
docker compose up -d sqlserver
dotnet run --project src/Hosts/PharmacyReservation.Api
dotnet run --project src/Hosts/PharmacyReservation.Worker     # w drugim terminalu
```

API przy starcie czeka na SQL Server do 60 s (`Database:StartupTimeout`), więc można je uruchomić zaraz po `docker compose up -d sqlserver`; jeżeli baza nie odpowie, kończy się komunikatem z podpowiedzią. W środowisku Development API stosuje przy starcie migracje i tworzy dane demonstracyjne (apteka `0f8fad5b-d9cb-469f-a165-70867728950e`). Worker nie migruje bazy — czeka, aż migracje zostaną zastosowane. Bez działającego Workera zamówienie zatrzymuje się na `PendingPayment` mimo wysłanego webhooka, bo webhooki i Outbox przetwarza Worker.

Dokumentacja API (Scalar, tylko Development): `/scalar`; dokument OpenAPI: `/openapi/v1.json`.

## Przykładowy scenariusz

Plik [`src/Hosts/PharmacyReservation.Api/PharmacyReservation.Api.http`](src/Hosts/PharmacyReservation.Api/PharmacyReservation.Api.http) zawiera gotowe żądania (Visual Studio / VS Code REST Client / Rider):

1. `POST /orders` z nagłówkiem `Idempotency-Key` — zwraca `PaymentUrl` i `trackingToken`.
2. `POST /dev/payments/{externalPaymentId}/complete` — symuluje operatora płatności, który wysyła podpisany webhook. `externalPaymentId` to ostatni segment `PaymentUrl`.
3. `GET /orders/{orderId}` z nagłówkiem `X-Tracking-Token` — po chwili status zmienia się na `Paid`, a następnie `SubmittedToPharmacy`.

Po nieudanej lub anulowanej płatności nową próbę rozpoczyna `POST /orders/{orderId}/payments` z nagłówkiem `X-Tracking-Token`. Ponowienie `POST /orders` z tym samym kluczem nie tworzy nowej płatności (pole `paymentState` w odpowiedzi mówi, co zrobić dalej), a ponowienie z tym samym kluczem i inną treścią zwraca 422.

Produkty demonstracyjne: `APAP-500-24`, `IBUPROM-200-10`, `RUTINOSCORBIN-150` oraz `DEMO-OUT-OF-STOCK` (zawsze niedostępny).

## Testy

```powershell
dotnet test --project tests/PharmacyReservation.UnitTests
dotnet test --project tests/PharmacyReservation.IntegrationTests   # wymaga uruchomionego Dockera
```

Testy integracyjne uruchamiają SQL Server przez Testcontainers — nie wymagają `docker compose`. Procesory Inbox/Outbox działają w nich w tym samym procesie co API.
