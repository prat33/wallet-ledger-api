# Wallet & Ledger API

[![CI](https://github.com/prat33/wallet-ledger-api/actions/workflows/ci.yml/badge.svg)](https://github.com/prat33/wallet-ledger-api/actions/workflows/ci.yml)

A wallet backend built on a **double-entry ledger**, in ASP.NET Core (.NET 10), PostgreSQL,
RabbitMQ and Redis, with a live React + TypeScript dashboard. It supports accounts, deposits,
withdrawals, transfers, payouts to outside banks, balances, history and notifications. It is built to
stay correct when requests are retried, arrive at the same time, or when a process crashes half-way through:

- **Idempotency keys:** a retried request never moves money twice.
- **Optimistic concurrency:** parallel transfers on the same account never lose an update.
- **Double-entry bookkeeping:** money is only ever moved between accounts. The ledger always sums to zero.
- **Transactional outbox:** every ledger change publishes an event to RabbitMQ. No event is ever lost,
  and no event announces a change that rolled back.
- **Crash recovery:** a payout interrupted at any step (even by `kill -9`) is finished by another worker,
  with the money sent exactly once.
- **Live updates:** balances and activity change on screen the moment a transaction commits, pushed over SignalR.
- **Secure by default:** every endpoint needs a JWT, and users only ever see their own accounts.
- **Ready for the cloud:** structured logs, health probes, and Bicep plus a deploy workflow for Azure Container Apps.

## Architecture

```mermaid
flowchart LR
    client([Dashboard / HTTP client]) -->|JSON + Idempotency-Key| api
    api -.->|SignalR push| client

    subgraph api [Wallet.Api]
        controllers[Controllers<br/>validation, ProblemDetails]
        limiter[Rate limiter]
        hub[WalletHub<br/>SignalR]
    end

    subgraph worker [Wallet.Worker]
        dispatcher[Outbox dispatcher]
        consumer[Notifications consumer]
        payouts[Payout processor]
    end

    subgraph core [Application + Domain]
        services[Use cases<br/>ledger, payouts, idempotency]
        entities[Account, LedgerTransaction,<br/>Payout]
    end

    controllers --> services
    services --> entities
    payouts --> services
    limiter --> redis[(Redis)]
    services -->|idempotency cache| redis
    services --> pg[(PostgreSQL<br/>ledger + outbox)]
    dispatcher -->|poll outbox| pg
    dispatcher -->|publish| mq{{RabbitMQ}}
    mq --> consumer
    mq -->|private queue per API instance| hub
    consumer -->|notifications| pg
    payouts -->|idempotent call| bank[Outside bank<br/>Wallet.FakeBank]
```

The solution follows clean architecture, and dependencies point inward:

- **Domain** has no dependencies and holds the business rules: balancing, overdrafts and the payout state machine.
- **Application** holds the use cases. It depends only on Domain plus EF Core abstractions.
- **Infrastructure** implements PostgreSQL, Redis, RabbitMQ and the bank client.
- **Api** and **Worker** are thin hosts.

### What happens on a transfer

```mermaid
sequenceDiagram
    participant C as Client
    participant A as API
    participant E as IdempotentExecutor
    participant R as Redis
    participant D as PostgreSQL

    C->>A: POST /api/transfers (Idempotency-Key: k1)
    A->>E: TransferAsync
    E->>R: GET idem:k1
    alt key seen before
        R-->>C: 201, same transaction as before
    end
    loop up to N attempts
        E->>D: SELECT idempotency record k1 (Redis may have been empty)
        E->>D: SELECT both accounts (balance, xmin)
        Note over E: Domain checks funds and currency, builds 2 entries summing to 0
        E->>D: ONE transaction: UPDATE accounts WHERE xmin = old,<br/>INSERT transaction + entries + outbox event + key k1
        alt an account changed since it was read (0 rows updated)
            D-->>E: concurrency conflict, back off with jitter, retry
        else committed
            E->>R: SET idem:k1 (24h)
            E-->>C: 201 Created
        end
    end
```

## Ledger model

| Table | Purpose |
|---|---|
| `accounts` | One row per wallet. `balance` is a cached total in minor units. `xmin` is the concurrency token. |
| `ledger_transactions` | One row per business operation: `Deposit`, `Withdrawal`, `Transfer`, `PayoutReserved`, `PayoutSettled` or `PayoutReversed`. |
| `ledger_entries` | Signed amounts per account. The entries of each transaction sum to zero. |
| `idempotency_records` | Key, request fingerprint and the stored response for every money-moving request. |
| `outbox_messages` | Events waiting for (or already given to) RabbitMQ, written in the same transaction as the ledger change. |
| `payouts` | Payouts to outside banks: status, attempts, retry time, lease. The recovery log of the multi-step operation. |
| `notifications` / `processed_messages` | Read model built from events, and the inbox that makes consuming them idempotent. |

Each currency has two seeded system accounts:

- **External funds** is the other side of deposits, withdrawals and settled payouts.
- **Payouts in transit** holds money reserved for payouts the bank hasn't confirmed yet.

## Reliability

### Transactional outbox → RabbitMQ → worker

Saving to the database and then publishing to a broker is two systems. A crash between the two
either loses the event or announces a write that never committed. Instead:

1. The ledger write and an `outbox_messages` row commit in **one** PostgreSQL transaction.
2. The worker's dispatcher claims unpublished rows with `FOR UPDATE SKIP LOCKED`, so several dispatchers can run side by side.
3. It publishes each row with **publisher confirms**, and marks it published only after RabbitMQ acknowledged it.
4. A crash before step 3 finishes leads to a re-publish, which is a duplicate, never a loss.
5. The consumer records each message id in `processed_messages` in the same transaction as its side
   effects (the inbox pattern). That makes duplicates no-ops: at-least-once delivery becomes effectively once.
6. A message whose handler throws is not redelivered forever. It goes to a **dead-letter queue**.

### Payouts: a multi-step operation that survives crashes

A payout sends money to a bank outside the system, so it can't be one database transaction.

```mermaid
stateDiagram-v2
    [*] --> Pending: API: reserve funds + create payout (1 transaction)
    Pending --> Pending: bank unreachable → retry later (backoff)
    Pending --> Completed: bank accepted → settle in-transit → external
    Pending --> Reversed: bank rejected → refund in-transit → customer
```

The `payouts` row is the recovery log:

- **Claim under a lease.** A worker claims a due payout with one atomic `UPDATE … WHERE id = (SELECT … FOR UPDATE SKIP LOCKED)`
  that sets `locked_until`. If the worker dies, the lease runs out and another worker claims the payout.
  Nothing has to detect the crash.
- **Call the bank outside any DB transaction.** Locks and connections are never held across a network call.
- **The bank call is idempotent on the payout id.** Repeating it after a crash can't send the money twice:
  the bank returns its original answer.
- **Compensate only on a definite "no".** A timeout or 503 means "unknown", so the payout is retried,
  never refunded on a guess.
- **One code path.** "Recovery" is not a separate mode: an interrupted payout is just a Pending payout
  whose lease expired.

**Kill test:** `PayoutRecoveryTests` starts the real worker executable as a separate OS process, with
fault injection making it hang either before or after the bank call. It then kills the process with no
graceful shutdown and starts a fresh worker. The test asserts:

- the payout completes;
- the customer was debited exactly once;
- the bank recorded a single payout, with a second request only as an idempotent replay;
- the in-transit account holds exactly the pending payouts.

### Real-time dashboard

The API serves a React + TypeScript dashboard (`dashboard/`, built with Vite) from the same origin,
so no CORS setup is needed. It opens accounts, moves money, follows payouts and shows balances and
activity as they change.

- **Push path:** ledger commit → outbox → RabbitMQ → the API's `RealtimeEventsService` → SignalR
  group `account:{id}` → the browsers watching that account. Pushes come from committed events only,
  so the screen never shows money that later rolled back.
- **Scaling out:** every API instance binds its own private, auto-deleted queue, so every instance sees
  every event and pushes it to its own connections. That removes the need for a SignalR backplane.
- **Missed pushes are harmless:** SignalR forgets group membership when a connection drops. After a
  reconnect, the dashboard watches its accounts again and reloads them from the API. It also ignores a
  push it has already shown, or one older than the balance it has.
- **Retries in the browser:** a money form keeps its `Idempotency-Key` when the outcome is unknown
  (network error, 5xx, 409, 429). Pressing *Retry* re-sends the same request, so a click during a network
  blip can't move money twice. Editing the form drops the key, because it's a different request now.

### Security

- **JWT bearer tokens.** `POST /api/auth/register` and `/api/auth/login` return a short-lived (1 hour)
  token signed with HMAC-SHA256. The signing key comes from configuration: a Container Apps secret
  in Azure, never source control.
- **Secure by default.** A fallback authorization policy requires a signed-in user on every endpoint.
  Only sign-up, sign-in, health checks and the dashboard's static files opt out.
- **Ownership.** Accounts belong to the user who opened them. Someone else's account answers
  **404, not 403**, so ids can't be probed to discover which accounts exist. You can transfer *to* any
  account (that's how payments work), but only *from* your own.
- **Idempotency keys are per user.** They are stored as `{userId}:{key}`, so two users who pick the
  same key never collide or see each other's responses.
- **Passwords** are hashed with ASP.NET Core Identity's PBKDF2 hasher (salted, many iterations,
  versioned so the settings can be raised later). A sign-in with an unknown email still runs a hash
  check, so response time doesn't reveal which emails are registered, and both failures return the
  same message.
- **Brute-force protection.** Sign-up and sign-in have their own Redis rate limit per IP address.
- **SignalR** checks the token too, sent as `access_token` in the query string because browsers can't
  set headers on WebSockets. `Watch` refuses accounts the caller doesn't own.

### Logging and health

- **Serilog** in the API and the worker. Locally it writes readable console lines. Everywhere else it
  writes one JSON object per event on stdout, which Container Apps ships to Log Analytics, so
  properties like `PayoutId` or `UserId` stay queryable. Each request gets one summary line with
  status, duration and user id.
- **`/health/live`** only says the process is serving. It has no dependency checks, so a database blip
  doesn't get every replica restarted.
- **`/health/ready`** checks PostgreSQL (required) plus Redis and RabbitMQ. Those two only make the
  instance *Degraded*, because the API keeps working without them: rate limiting fails open, and the
  outbox holds events until RabbitMQ is back.

### Redis

- **Idempotency cache:** replays are answered from Redis without touching PostgreSQL. The database row
  stays the source of truth, so if Redis is down or empty the API falls back to it.
- **Distributed rate limiting:** a fixed-window counter in Redis (`INCR` + `PEXPIRE` in one Lua script)
  shared by all API instances. ASP.NET Core's built-in limiter counts per process, so N instances would
  allow N times the limit. If Redis is unavailable the limiter **fails open**: losing rate limiting
  briefly is better than refusing every payment.

## Design decisions

| Decision | Why |
|---|---|
| Money is a `long` in **minor units** (1050 = 10.50) | No floating-point rounding, and integer arithmetic is exact. |
| **Double-entry** ledger with a cached balance | Entries are the audit trail and source of truth. The cached balance makes reads O(1), and the tests check that it always equals the sum of entries. |
| System accounts keep **no cached balance** | Every deposit and withdrawal touches them. Updating one row for them would make it a hot spot that serialises every request. |
| **Optimistic concurrency** on `xmin` | EF Core adds `WHERE xmin = @original` to each `UPDATE`. A stale write affects 0 rows, the request retries with fresh data, and no row lock is held while application code runs. |
| `CHECK (type = 'System' OR balance >= 0)` | A database-level backstop. Even a bug cannot store a negative customer balance. |
| **Idempotency record in the same DB transaction** as the ledger write | Either the money movement and the key both exist or neither does. The key is the primary key, so two concurrent requests with one key cannot both commit. |
| Failed requests are **not** remembered | Nothing was written, so a later retry with the same key can legitimately succeed. |
| Connection pool capped below the server limit | PostgreSQL allows 100 connections by default. A bigger pool fails under load instead of queueing. The parallel-transfer test caught this. |
| `IWalletDbContext` exposes `DbSet`s, not generic repositories | A DbContext already is a unit of work plus repositories. Infrastructure translates database errors into Application exceptions. |
| Separate **worker process** | Background work scales and deploys independently of request handling, and a crash in one doesn't take down the other. |
| Payout returns **202 Accepted** | The API never waits on, or fails because of, the outside bank. Clients poll the payout's `Location`. |
| `Guid.CreateVersion7` ids | Time-ordered UUIDs keep B-tree index inserts sequential. |
| Migrations as a **release step**, not on app start, in Azure | Replicas never race to migrate, and new code only starts once its schema exists. Compose and local runs still migrate on start for convenience. |
| No refresh tokens | One-hour access tokens keep the auth flow small and explainable. Refresh tokens with rotation would be the next step. |
| RFC 9457 **ProblemDetails** with a stable `code` | Clients switch on `insufficient-funds`, `idempotency-key-reused`, `rate-limited`, … instead of parsing messages. |

## API

Every endpoint except sign-up, sign-in and health needs `Authorization: Bearer <token>`.
All money-moving requests also need an `Idempotency-Key` header (any unique string, up to 100
chars) and count towards the rate limit.

| Method | Path | Description |
|---|---|---|
| `POST` | `/api/auth/register` | `{ "email", "displayName", "password" }` → `201` with `accessToken` |
| `POST` | `/api/auth/login` | `{ "email", "password" }` → `accessToken` |
| `GET` | `/api/auth/me` | The signed-in user |
| `GET` | `/api/accounts` | Your accounts |
| `POST` | `/api/accounts` | Open an account `{ "ownerName": "Everyday", "currency": "INR" }` |
| `GET` | `/api/accounts/{id}` | Account and current balance |
| `GET` | `/api/accounts/{id}/transactions?page=1&pageSize=20` | Paged history, newest first |
| `GET` | `/api/accounts/{id}/notifications` | Notifications built by the worker |
| `POST` | `/api/accounts/{id}/deposits` | `{ "amount": 50000 }` |
| `POST` | `/api/accounts/{id}/withdrawals` | `{ "amount": 10000 }` |
| `POST` | `/api/transfers` | `{ "fromAccountId": "…", "toAccountId": "…", "amount": 2500 }` |
| `POST` | `/api/accounts/{id}/payouts` | `{ "amount": 2500, "destination": "ACC-123" }` → `202` |
| `GET` | `/api/payouts/{id}` | `Pending`, `Completed` or `Reversed` |
| WS | `/hubs/wallet` | SignalR hub: call `Watch(accountId)`, receive `AccountUpdated` |
| `GET` | `/health/live`, `/health/ready` | Liveness and readiness (public) |

Supported currencies: INR, USD, EUR, GBP. The demo bank rejects destinations starting with
`REJECT`, and fails twice before accepting destinations starting with `FLAKY`.

| Status | When |
|---|---|
| `201` / `202` | Success, or a replay of a previous success |
| `400` | Validation failure or missing `Idempotency-Key` |
| `401` | Missing, invalid or expired token, or a failed sign-in |
| `404` | Unknown account or payout, or one that belongs to someone else |
| `409` | Retries exhausted under contention (safe to retry with the same key), or an email already registered |
| `422` | Business rule violated, or a key reused for a different request |
| `429` | Rate limit reached; see `Retry-After` |

Swagger UI is at `/swagger` in Development. Get a token from `/api/auth/register`, then use
**Authorize**. [`src/Wallet.Api/Wallet.Api.http`](src/Wallet.Api/Wallet.Api.http) has ready-made
requests, starting with sign-in.

## Running it

**Docker Compose** (everything):

```bash
docker compose up --build
# Dashboard:    http://localhost:8080 (create an account on the sign-in screen)
# API:          http://localhost:8080/swagger
# RabbitMQ UI:  http://localhost:15672 (guest / guest)
# Postgres:     localhost:5433 (wallet / wallet)
```

**Without Docker:** you need a local PostgreSQL with a `wallet` database and a `wallet` / `wallet` login.
Redis and RabbitMQ are optional for the API: without them, caching and rate limiting switch off.

```bash
dotnet run --project src/Wallet.Api --launch-profile http      # http://localhost:5197/swagger
dotnet run --project src/Wallet.FakeBank --launch-profile http # http://localhost:5139
dotnet run --project src/Wallet.Worker                         # payouts (+ outbox if RabbitMQ is up)
```

For the dashboard, either build it once into the API's `wwwroot` and open http://localhost:5197, or run
Vite's dev server, which proxies API and hub calls to the API:

```bash
cd dashboard && npm ci
npm run build   # → src/Wallet.Api/wwwroot
npm run dev     # http://localhost:5173 with hot reload
```

Without RabbitMQ the dashboard still works, but it refreshes after your own actions instead of
receiving live pushes.

Migrations are applied by the API on startup locally (`Database:MigrateOnStartup`). The Azure deployment
runs them as a separate release step with an EF Core migration bundle.

**Free hosting:** see [docs/deploy-free.md](docs/deploy-free.md). It runs on the free tiers of Render, Neon, Upstash
and CloudAMQP, with the API, worker and fake bank in one container.

**Azure:** see [docs/deploy-azure.md](docs/deploy-azure.md). It covers Container Apps, PostgreSQL Flexible
Server, OIDC sign-in from GitHub Actions, migrations as a release step, and the one-time setup.

## Tests

```bash
dotnet test
```

- **Unit tests** (`tests/Wallet.UnitTests`) cover the domain rules: balancing, overdrafts, the payout state
  machine, user registration and account ownership.
- **Integration tests** (`tests/Wallet.IntegrationTests`) host the real API with `WebApplicationFactory`
  against PostgreSQL, RabbitMQ and Redis started by **Testcontainers**, plus the fake bank and a worker:
  - 50 parallel transfers out of one account must lose no updates.
  - 120 random parallel transfers must preserve the total, never go negative, keep every cached
    balance equal to its entries, and keep every transaction balanced.
  - 20 concurrent requests with the same idempotency key must move money exactly once.
  - Events must flow outbox → RabbitMQ → notifications, and a duplicated message must be projected once.
  - Payouts must complete, be refunded on rejection, survive bank outages, and **survive a killed worker process**.
  - Redis must serve replays, and must rate-limit money-moving requests.
  - SignalR must push a deposit to a watching dashboard, only to connections watching that account,
    and must refuse to watch unknown accounts.
  - Auth: no token or a forged token gets 401. Another user's account behaves as if it didn't exist
    (read, deposit, withdraw, pay out). Transfers work only from your own account. Two users can
    share an idempotency key. The hub rejects strangers. Health endpoints are public.
- **Dashboard tests** (`dashboard/`, Vitest) cover amount parsing without floating point, the live-feed
  merge rules (no duplicates, never rolling a balance back), and dropping expired sessions.

Run the dashboard tests with `cd dashboard && npm test`. Testcontainers needs Docker. Without it, set `WALLET_TEST_CONNECTION_STRING` (for example
`Host=localhost;Database=wallet_tests;Username=wallet;Password=wallet`). You can also set
`WALLET_TEST_RABBITMQ` and `WALLET_TEST_REDIS`; tests needing a missing service are skipped.

CI (GitHub Actions) runs all tests, type-checks and builds the dashboard, and compiles the Bicep templates.
It then starts the full Compose stack and checks it end to end:

- the readiness probe passes;
- requests without a token are refused;
- signing up, depositing and paying out work, through the worker, the fake bank and RabbitMQ;
- the dashboard is served, and the SignalR hub requires a token.

A second job runs the same check against the all-in-one image used for free hosting, inside the
free tier's limits (512 MB, 0.1 CPU).

## Project layout

```
src/
  Wallet.Domain/          entities and business rules, no dependencies
  Wallet.Application/     use cases, idempotency + retry, outbox events, payout processor, ports
  Wallet.Infrastructure/  EF Core, migrations, RabbitMQ, Redis, bank client, password hashing, health checks, logging
  Wallet.Api/             controllers, JWT auth, error mapping, rate limiting, SignalR hub, composition root
  Wallet.Worker/          background host: outbox dispatcher, notifications consumer, payouts
  Wallet.FakeBank/        stand-in for an outside bank's payout API
tests/
  Wallet.UnitTests/
  Wallet.IntegrationTests/
dashboard/                React + TypeScript (Vite) dashboard, served by the API
infra/                    Bicep for Azure Container Apps + PostgreSQL Flexible Server
deploy/, render.yaml      all-in-one container start script and Render blueprint, for free hosting
scripts/                  end-to-end smoke test, commit hook
docs/                     deployment guides (free, Azure)
```

Commit hook: `scripts/hooks/commit-msg` enforces the repo's commit-message policy. Install it with
`cp scripts/hooks/commit-msg .git/hooks/commit-msg`.

## What I'd add next

- Refresh tokens with rotation, and sign-out that revokes them.
- Managed Redis and a managed message broker in Azure, plus private networking for PostgreSQL.
- OpenTelemetry traces across API → outbox → RabbitMQ → worker.
- Keyset (cursor) paging for very long histories.
