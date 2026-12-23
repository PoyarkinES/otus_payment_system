# Otus Payment System

[![CI](https://github.com/PoyarkinES/otus_payment_system/actions/workflows/ci.yml/badge.svg)](https://github.com/PoyarkinES/otus_payment_system/actions/workflows/ci.yml)

Fintech portfolio project for a .NET developer.

> **Developer guide (RU):** [docs/project-guide.ru.md](./docs/project-guide.ru.md) — setup, configuration, entities, interactions, and the issue workflow.

## Project goal

Build a realistic payment platform that demonstrates skills in:

- ASP.NET Core
- Entity Framework Core
- PostgreSQL
- JWT authentication
- API Gateway / BFF (YARP)
- RabbitMQ
- CQRS / MediatR
- Clean Architecture
- DDD
- Microservices
- Docker
- GitHub Actions
- observability and monitoring

## Project scope

This is a learning and portfolio project. It grows step by step without trying to implement everything at once.

**Current plan:** 6 months of core development (November 2026 — April 2027). The web UI runs in parallel with M2–M6 and is part of release 1.0; the mobile app is a separate post-1.0 track.

## Repository structure

The repository is organized as a set of independent microservice solutions. Each bounded context lives in its own folder and has its own `.sln` file with a common `src` / `test` layout.

```
.
├── Directory.Build.props        # shared MSBuild settings (TFM, nullable, analyzers)
├── global.json                  # pinned .NET SDK version
├── openapi/                     # Identity, Gateway and Payments OpenAPI contracts (generated, do not edit)
├── Client/                      # web client: React SPA, talks only to the Gateway (see Client/README.md)
├── Shared/
│   ├── Otus.PaymentSystem.Shared.sln
│   ├── src/Otus.PaymentSystem.SharedKernel/
│   ├── src/Otus.PaymentSystem.AspNetCore/   # shared ProblemDetails for Host projects
│   ├── src/Otus.PaymentSystem.Messaging.RabbitMq/ # shared RabbitMQ transport
│   └── test/
├── Gateway/                     # API Gateway / BFF (edge, not a bounded context; created in M1)
│   ├── Otus.PaymentSystem.Gateway.sln
│   └── src/Otus.PaymentSystem.Gateway.Host/
├── Identity/
│   ├── Otus.PaymentSystem.Identity.sln
│   ├── src/Otus.PaymentSystem.Identity.{Domain,Application,Infrastructure,Host}/
│   └── test/
├── Wallets/                     # same layout
├── Payments/                    # same layout
├── Fraud/                       # same layout
├── Notifications/               # same layout
├── Audit/                       # same layout (with test project placeholders)
└── docs/
    ├── roadmap.md
    ├── architecture.md
    ├── api-contracts.ru.md
    ├── api-errors.ru.md
    ├── bounded-contexts.md
    ├── testing-strategy.ru.md
    ├── testing-strategy.en.md
    └── adr/0001-api-gateway.md
```

Documentation is maintained in Russian and English: whenever a document is added or updated, both language versions are kept in sync. A few older documents still exist in a single language.

Each context follows Clean Architecture with the following layers:

- **Domain** — entities, value objects, domain events, no external dependencies (references only `SharedKernel`).
- **Application** — use cases, commands/queries, DTOs (references `Domain`).
- **Infrastructure** — persistence, external services (references `Domain`).
- **Host** — ASP.NET Core Web API, wiring, middleware.

`SharedKernel` is a standalone solution; every `*.Domain` project consumes it as a NuGet package (`Otus.PaymentSystem.SharedKernel`), not as a project reference. A change there ships only through a package release and a version bump in consumers.

## Bounded contexts and the edge

- Identity
- Wallets
- Payments (core domain)
- Audit
- Fraud
- Notifications
- **Gateway** — not a bounded context; an edge/BFF for routing, JWT, CORS, rate limiting, and frontend aggregation.

Do not confuse:

- **API Gateway** — the single entry point between the frontend and the services (month 1).
- **Payment Gateway** — merchant acquiring: API keys, payments, webhooks, refunds (month 6).

See [ADR 0001](./docs/adr/0001-api-gateway.md).

## Compose demo stack

`docker-compose.yml` runs PostgreSQL 17, Redis, RabbitMQ 4.0, Identity, Wallets, Payments, Gateway and the Fraud stub. The application images (Identity, Wallets, Payments, Gateway, the Fraud stub and the web client) are public GHCR images on the mutable `latest` tag; Compose uses `pull_policy: always`, so `docker compose pull && up -d` picks up the newest build. The one-shot `wallets-db-bootstrap` and `payments-db-bootstrap` services create the separate `otus_wallets` and `otus_payments` databases in the existing PostgreSQL instance; they are safe to run with a persistent volume and do not reset existing data. Gateway is published on port `8080`; RabbitMQ Management UI is bound to `127.0.0.1:15672` only (on a remote host, use an SSH tunnel instead of exposing the management port publicly). Redis and AMQP 5672 stay on the Compose network.

```powershell
if (-not (Test-Path .env)) { Copy-Item .env.example .env }
docker compose -f docker-compose.yml pull
docker compose -f docker-compose.yml up -d
docker compose -f docker-compose.yml ps -a
Invoke-RestMethod http://localhost:8080/bff/health | ConvertTo-Json
```

The demo uses published images and does not build local code or require GitHub/NuGet tokens. Wallets and Payments migrations run at startup (`Database__AutoMigrate=true`). The `fraud` service is the `FraudStub/` stub: `POST /fraud/check` blocks transfers of 900 or more, and `GET /fraud/settings` returns `fallbackThreshold=900` for the Payments fallback mode; Redis is used only by Payments for the eligibility cache. The full M2 flow is in [docs/demo-m2.en.md](./docs/demo-m2.en.md); the M1 Identity/Gateway walkthrough and the M3 transfers flow ([docs/demo-m3.ru.md](./docs/demo-m3.ru.md)) are currently available in [Russian](./docs/demo-m1.ru.md).

The manual image-publishing workflow builds Identity, Gateway, Wallets, Payments, the Fraud stub and the web client and updates their `latest` tag in GHCR. Compose with `pull_policy: always` picks it up on the next `pull/up`; no separate SHA-tag PR is needed.

## Web client

`Client/` is a React + TypeScript SPA built with MUI components. It talks only to the Gateway,
with generated clients for the Gateway and Identity contracts. After signing in, users can
review the available and reserved balances, see the five most recent operations, open paginated history, and hide amounts. On mobile, the bottom bar provides access to wallets, history, and the profile. The profile shows
the signed-in user's email, role, and account status. Active administrators can open user lookup and system status from their profile.

```bash
cd Client
npm ci
npm run dev          # http://localhost:5173, needs docker compose running
npm run dev:mocks    # same, without the backend, on mocks
```

Folder map, commands and what to do after an API change: [Client/README.md](./Client/README.md)
(in Russian).

## Development roadmap

| Month | Goal |
|---|---|
| M0 (October 2026) | Scaffold, docs, Identity MVP — **actuals** |
| M1 (November 2026) | API Gateway/BFF, PostgreSQL, refresh/logout, CI tests, Docker |
| M2 (December 2026) | Wallets: `available`/`held`, top-up/withdraw, holds, history, optimistic locking — **done** (closed 27.11.2026) |
| M3 (January 2027) | Transfers: idempotency, Redis recipient cache, hold/confirm/release, audit, outbox — **done** (closed 18.12.2026) |
| M4 (February 2027) | RabbitMQ, Audit Service, Notifications Service |
| M5 (March 2027) | Fraud: limits, velocity, fallback, blacklist, risk scoring |
| M6 (April 2027) | Merchant Payments: API keys, webhooks, refunds, release 1.0 |
| Web UI (parallel M2–M6) | Login, profile, wallet, transfers, E2E via Gateway |
| M7 (April–May 2027) | **Post-1.0:** KYC/Onboarding — MongoDB, MinIO, gRPC, PII security |
| M8 (May–June 2027) | **Post-1.0:** Mobile MVP — auth, wallet, transfers, push |

Critical path:

```
Gateway → PostgreSQL → Wallets (+ holds) → Transfers (Redis, hold, Fraud sync) → Outbox/RabbitMQ → Audit/Notifications → Merchant Payments → Release 1.0
```

## Status

- **Identity MVP** is done: registration, login, JWT, roles, profile, block/unblock, PostgreSQL + migrations, unit tests.
- **Gateway** exposes YARP routes (including authenticated `/api/transfers`) and BFF `/bff/me`, `/bff/health`, `/bff/wallets`, `/bff/transfers`; the wallet summary includes per-currency totals and recent operations.
- **Wallets (#52)** implements balances, holds, ledger history and owner-only wallet listing.
- **Payments (#56, #57, #172)** implements transfers: state machine (`Created → Held → Confirming → Completed/Failed`), `Idempotency-Key`, Wallets holds, Fraud check with fallback, Redis eligibility cache, audit and outbox written in one transaction; demo — [docs/demo-m3.ru.md](./docs/demo-m3.ru.md), retro — [docs/retro-m3.ru.md](./docs/retro-m3.ru.md).
- **Verified tests:** Payments — 67 (46 unit, 6 PostgreSQL persistence, 15 Host integration on PostgreSQL); Gateway — 61 (46 unit, 15 integration on PostgreSQL, including 3 full-stack transfers E2E through Gateway with real Identity JWTs); Identity — 108; Wallets — 103; Shared — 18.
- **CI** builds solutions, runs unit, PostgreSQL integration and Gateway E2E tests, and checks OpenAPI drift for Identity, Gateway and Payments.
- **Web client (#82–#86):** Authentication, profile, wallet overview and paginated history, administrator-only system status, and client CI checks.
- **Wallets events (M4W13, #169):** outbox and RabbitMQ publisher are in place; smoke on the stand — [docs/demo-m4.ru.md](./docs/demo-m4.ru.md).
- **Next (M4):** Payments outbox publisher and RabbitMQ publishing, Audit and Notifications services; real Fraud and Merchant Payments remain future stages.
- **Post-1.0:** KYC/Onboarding (MongoDB + MinIO + gRPC), does not block 1.0.

Current status and task order: pinned issue [#70](https://github.com/PoyarkinES/otus_payment_system/issues/70).

## Tech stack

- .NET 10
- ASP.NET Core
- Entity Framework Core
- PostgreSQL
- YARP (API Gateway)
- RabbitMQ
- Redis (recipient validation cache)
- MediatR
- Docker
- GitHub Actions
- React + TypeScript, MUI (web client)
- **Post-1.0:** MongoDB, MinIO/S3, gRPC (KYC)

## License

This project is licensed under the MIT License. See the [LICENSE](LICENSE) file for details.

## Roadmap

See [docs/roadmap.md](docs/roadmap.md) for the month/week plan.
