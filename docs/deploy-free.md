# Free hosting

The whole system runs at no cost on four free tiers. None of them needs a payment card.

```
Browser ──HTTPS──▶ Render (free web service, one container)
                     ├─ API + dashboard   (port $PORT)
                     ├─ worker            outbox, notifications, payouts
                     └─ fake bank         (localhost only)
                          │           │             │
                          ▼           ▼             ▼
                     Neon          Upstash       CloudAMQP
                     PostgreSQL    Redis         RabbitMQ
```

| Service | What it runs | Free tier (check their pricing pages; these change) |
|---|---|---|
| [Render](https://render.com/docs/free) | API, worker and fake bank, from the Dockerfile's last stage | 512 MB RAM, 0.1 CPU, 750 hours a month. Sleeps after 15 min without visitors. |
| [Neon](https://neon.com/pricing) | PostgreSQL: the ledger | 100 compute-hours a month, sleeps after 5 min idle |
| [Upstash](https://upstash.com/pricing/redis) | Redis: idempotency cache, rate limits | 500K commands a month |
| [CloudAMQP](https://www.cloudamqp.com/plans.html) | RabbitMQ: events | "Little Lemur": 1M messages a month, 20 connections |

## How it differs from the Azure setup

- **One container, three processes.** Render's free tier allows one web service, so
  [`deploy/start-all.sh`](../deploy/start-all.sh) starts the API, worker and fake bank side by side.
  They stay separate processes with their own logs and settings. If one dies, the script stops the
  container and Render restarts it. CI runs this exact image under the free tier's limits
  (512 MB, 0.1 CPU) and drives a payout through it.
- **Migrations run on startup.** There's only ever one instance, so nothing can race.
- **Cold starts.** After 15 minutes without visitors Render stops the container. The next visit
  takes about a minute while it starts again. Neon sleeps too, and wakes in under a second.
- **Background tabs don't keep it awake.** The dashboard closes its live connection while its tab
  is hidden, so a forgotten tab doesn't keep the services running and use up free hours.

## Setup (about 15 minutes)

Sign in to each service with GitHub. Pick a region close to your visitors and use the **same
region everywhere**. Singapore is offered by all four and is the closest to India.

### 1. Neon (PostgreSQL)

1. Create a project. Any name; Postgres 17.
2. Click **Connect**. Turn **Connection pooling off**, so you get the direct endpoint, and pick the
   **.NET** format if it's offered.
3. You need a string in this form. Build it from the shown host, user and password if needed:

   ```
   Host=ep-xxxx.ap-southeast-1.aws.neon.tech;Database=neondb;Username=neondb_owner;Password=…;SSL Mode=Require;Maximum Pool Size=20
   ```

### 2. Upstash (Redis)

1. Create a Redis database in the same region, with TLS on (the default).
2. From **Connect**, take the endpoint and password, and write them as:

   ```
   xxxx.upstash.io:6379,password=…,ssl=True,abortConnect=False
   ```

### 3. CloudAMQP (RabbitMQ)

1. Create an instance on the **Little Lemur (free)** plan in the same region.
2. Copy its **AMQP URL**. It starts with `amqps://`.

### 4. Render (the app)

1. Go to **New → Blueprint** and pick the `wallet-ledger-api` repository. Render reads
   [`render.yaml`](../render.yaml).
2. Paste the three values when it asks:
   - `ConnectionStrings__Wallet`: Neon
   - `ConnectionStrings__Redis`: Upstash
   - `RabbitMq__ConnectionString`: CloudAMQP

   It generates `Jwt__SigningKey` by itself.
3. Click **Apply**. The first build takes a few minutes. The app is then at
   `https://wallet-ledger.onrender.com`, or a similar name if that one is taken.

Every push to `main` redeploys it.

Open `/health/ready` to check that all three services are connected. Each shows `Healthy` with no
description.

## If a free limit runs out

With no card on file, nothing can be charged: the service pauses until the next month instead.
- Neon stops answering, so the API returns errors.
- Upstash or CloudAMQP being out only switches off caching, rate limits or live updates. The API
  keeps working without them.

A portfolio demo uses a small fraction of each limit. Don't add a card to any of them unless you
mean to pay.
