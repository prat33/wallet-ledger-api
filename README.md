# Wallet & Ledger API

[![CI](https://github.com/prat33/wallet-ledger-api/actions/workflows/ci.yml/badge.svg)](https://github.com/prat33/wallet-ledger-api/actions/workflows/ci.yml)

A wallet backend built on a **double-entry ledger**, in ASP.NET Core (.NET 10) and PostgreSQL.
It supports accounts, deposits, withdrawals, transfers, balances and paged history. It is built to stay correct when requests are
retried or arrive at the same time:

- **Idempotency keys:** a retried request never moves money twice.
- **Optimistic concurrency:** parallel transfers on the same account never lose an update.
- **Double-entry bookkeeping:** money is only ever moved between accounts. The ledger always sums to zero.

## Architecture

```mermaid
flowchart LR
    client([HTTP client]) -->|JSON + Idempotency-Key| api

    subgraph api [Wallet.Api]
        controllers[Controllers<br/>validation, ProblemDetails]
    end

    subgraph app [Wallet.Application]
        services[AccountService<br/>LedgerService]
        executor[IdempotentExecutor<br/>retry on conflict]
        port[[IWalletDbContext]]
    end

    subgraph domain [Wallet.Domain]
        entities[Account<br/>LedgerTransaction<br/>LedgerEntry]
    end

    subgraph infra [Wallet.Infrastructure]
        db[WalletDbContext<br/>EF Core mappings<br/>migrations]
    end

    controllers --> services
    services --> executor
    services --> entities
    executor --> port
    db -. implements .-> port
    db --> pg[(PostgreSQL)]
```

Dependencies point inward. **Domain** has no dependencies and holds the business rules.
**Application** holds the use cases and depends only on Domain plus EF Core abstractions.
**Infrastructure** implements persistence. **Api** is the HTTP layer and the composition root.

### What happens on a transfer

```mermaid
sequenceDiagram
    participant C as Client
    participant A as API
    participant E as IdempotentExecutor
    participant D as PostgreSQL

    C->>A: POST /api/transfers (Idempotency-Key: k1)
    A->>E: TransferAsync
    loop up to N attempts
        E->>D: SELECT idempotency record k1
        alt key already used
            D-->>E: stored response
            E-->>C: 201, same transaction as before
        end
        E->>D: SELECT both accounts (balance, xmin)
        Note over E: Domain checks funds, currency, builds 2 entries summing to 0
        E->>D: one DB transaction: UPDATE accounts WHERE xmin = old, INSERT transaction + entries + key k1
        alt an account changed since it was read (0 rows updated)
            D-->>E: concurrency conflict, back off with jitter, retry
        else committed
            E-->>C: 201 Created
        end
    end
```

## Ledger model

| Table | Purpose |
|---|---|
| `accounts` | One row per wallet. `balance` is a cached total in minor units. `xmin` is the concurrency token. |
| `ledger_transactions` | One row per business operation: `Deposit`, `Withdrawal` or `Transfer`. |
| `ledger_entries` | Signed amounts per account. The entries of each transaction sum to zero. |
| `idempotency_records` | Key, request fingerprint and the stored response for every money-moving request. |

Deposits and withdrawals post against a seeded **external funds** account per currency, so
money entering or leaving the system is also a balanced double entry.

## Design decisions

| Decision | Why |
|---|---|
| Money is a `long` in **minor units** (1050 = 10.50) | No floating-point rounding, and integer arithmetic is exact. |
| **Double-entry** ledger with a cached balance | Entries are the audit trail and source of truth. The cached balance makes reads O(1), and the tests check that it always equals the sum of entries. |
| External funds account keeps **no cached balance** | Every deposit and withdrawal touches it. Updating one row for it would make that row a hot spot that serialises every request. Its balance is derived from its entries. |
| **Optimistic concurrency** on `xmin` | EF Core adds `WHERE xmin = @original` to each `UPDATE`. A stale write affects 0 rows, the request retries with fresh data, and no row lock is held while application code runs. |
| Bounded **retry with jittered backoff** | Contention is usually short. After N attempts the API returns `409` and the client retries with the same idempotency key. |
| `CHECK (type = 'System' OR balance >= 0)` | A database-level backstop. Even a bug in application code cannot store a negative customer balance. |
| **Idempotency record in the same DB transaction** as the ledger write | Either both the money movement and the key exist or neither does, so a retry after a timeout is always safe. The key is the primary key, so two concurrent requests with one key cannot both commit. |
| Request **fingerprint** stored with the key | Reusing a key for a different request is rejected with `422` instead of silently replaying the wrong result. |
| Failed requests are **not** remembered | Nothing was written, so a later retry with the same key (for example after a deposit) can legitimately succeed. |
| Connection pool capped at 50 | PostgreSQL allows 100 connections by default. A pool larger than the server limit fails under load instead of queueing. The parallel-transfer test caught this. |
| `IWalletDbContext` exposes `DbSet`s, not generic repositories | A DbContext already is a unit of work plus repositories. Infrastructure translates database errors into Application exceptions, so use cases never see Npgsql types. |
| Plain application services, no mediator library | Fewer moving parts. Each use case is a method you can read top to bottom. |
| `Guid.CreateVersion7` ids | Time-ordered UUIDs keep B-tree index inserts sequential. |
| RFC 9457 **ProblemDetails** with a stable `code` | Clients switch on `insufficient-funds`, `currency-mismatch`, `idempotency-key-reused`, `concurrency-conflict`, … instead of parsing messages. |

## API

All money-moving requests require an `Idempotency-Key` header (any unique string, up to 100 chars).

| Method | Path | Description |
|---|---|---|
| `POST` | `/api/accounts` | Open an account `{ "ownerName": "Asha", "currency": "INR" }` |
| `GET` | `/api/accounts/{id}` | Account and current balance |
| `GET` | `/api/accounts/{id}/transactions?page=1&pageSize=20` | Paged history, newest first |
| `POST` | `/api/accounts/{id}/deposits` | `{ "amount": 50000 }` |
| `POST` | `/api/accounts/{id}/withdrawals` | `{ "amount": 10000 }` |
| `POST` | `/api/transfers` | `{ "fromAccountId": "…", "toAccountId": "…", "amount": 2500 }` |

Supported currencies: INR, USD, EUR, GBP. Status codes:

| Code | When |
|---|---|
| `201` | Success, or a replay of a previous success |
| `400` | Validation failure or missing `Idempotency-Key` |
| `404` | Unknown account |
| `409` | Retries exhausted under contention; safe to retry with the same key |
| `422` | Business rule violated, or a key reused for a different request |

Swagger UI is at `/swagger` in Development. [`src/Wallet.Api/Wallet.Api.http`](src/Wallet.Api/Wallet.Api.http)
has ready-made requests.

## Running it

**Docker Compose** (API + PostgreSQL):

```bash
docker compose up --build
# API:     http://localhost:8080/swagger
# Postgres: localhost:5433 (wallet / wallet)
```

**Without Docker:** you need a local PostgreSQL with a `wallet` database and a `wallet` / `wallet` login.

```bash
dotnet run --project src/Wallet.Api --launch-profile http   # http://localhost:5197/swagger
```

Migrations are applied on startup in Development (`Database:MigrateOnStartup`). A production
deploy would run them as a separate release step instead (`dotnet ef migrations bundle`).

## Tests

```bash
dotnet test
```

- **Unit tests** (`tests/Wallet.UnitTests`) cover the domain rules: balancing, overdrafts, currency mismatch and invalid amounts.
- **Integration tests** (`tests/Wallet.IntegrationTests`) host the real API with `WebApplicationFactory`
  against a real PostgreSQL started by **Testcontainers**. Among them:
  - 50 parallel transfers out of one account must lose no updates.
  - 120 random parallel transfers across 4 accounts must preserve the total, never go negative,
    keep every cached balance equal to its ledger entries, and keep every transaction balanced.
  - 20 concurrent requests with the same idempotency key must move money exactly once.

Testcontainers needs Docker. To use an existing database instead, set
`WALLET_TEST_CONNECTION_STRING` (for example `Host=localhost;Database=wallet_tests;Username=wallet;Password=wallet`).

CI (GitHub Actions) builds and runs all tests, then runs a Docker Compose smoke test.

## Project layout

```
src/
  Wallet.Domain/          entities and business rules, no dependencies
  Wallet.Application/     use cases, idempotency + retry, persistence port
  Wallet.Infrastructure/  EF Core DbContext, mappings, migrations
  Wallet.Api/             controllers, error mapping, composition root
tests/
  Wallet.UnitTests/
  Wallet.IntegrationTests/
```

Commit hook: `scripts/hooks/commit-msg` enforces the repo's commit-message policy. Install it with
`cp scripts/hooks/commit-msg .git/hooks/commit-msg`.

## Roadmap

- **Stage 2, reliability:** transactional outbox → RabbitMQ → background worker; recovery of
  interrupted multi-step operations; Redis idempotency cache and rate limiting.
- **Stage 3, real time:** SignalR balance updates and a React + TypeScript dashboard.
- **Stage 4, cloud:** JWT auth, Azure deployment, Serilog structured logging, health checks.
