# Payments — сервис переводов

Документация по сервису Payments (репозиторий `otus_payment_system`, папка `Payments/`).
Ниже — назначение, архитектура, API, модель данных, фоновый поток, интеграции, ограничения
и карта «где что лежит» для быстрой навигации по коду.

## Содержание

1. Назначение и место в системе
2. Что реализовано (объём работ)
3. Архитектура
4. Модель данных
5. Жизненный цикл перевода (машина состояний)
6. API сервиса
7. Фоновый поток обработки
8. Outbox и аудит
9. Структура кода: где что лежит и зачем
10. Путеводитель по папкам (простым языком)
11. Интеграции с другими сервисами
12. Что изменено в других сервисах и почему
13. BFF в Gateway
14. Как это проверяется
15. Конфигурация и запуск
16. Известные ограничения MVP
17. Чек-лист «где что чинить»
18. Краткая шпаргалка по потоку запроса

---

## 1. Назначение и место в системе

Payments — сервис переводов между пользователями. Он отвечает за **жизненный цикл перевода**:
приём заявки, проверку получателя, резервирование денег (холд) в сервисе Wallets, проверку
безопасности (сервис Fraud) и фиксацию результата (Completed / Failed / Confirming).

Карта сервисов и портов (локальный стенд):

| Сервис   | Порт | Роль                                                          |
|----------|------|---------------------------------------------------------------|
| Identity | 5100 | Пользователи, JWT (выдаёт токены, JWKS для валидации)          |
| Wallets  | 5200 | Кошельки, холды, зачисления/списания                           |
| Fraud    | 5300 | Проверка переводов на мошенничество (в стенде — заглушка)      |
| Payments | 5301 | Переводы (этот сервис)                                         |
| Gateway  | 8080 | Единая точка входа (YARP + BFF-эндпоинты), публичный API       |

Публично Payments **недоступен напрямую**: наружу он виден только через Gateway по путям
`/api/transfers/**` (прокси) и `/bff/transfers` (BFF-агрегация). Сам сервис слушает
`/transfers/**` и `/health`.

---

## 2. Что реализовано (объём работ)

1. **Создание перевода** с идемпотентностью (заголовок `Idempotency-Key`): повтор запроса с тем же
   ключом и телом возвращает сохранённый ответ, с тем же ключом, но другим телом — 409.
2. **Валидация**: сумма > 0, только RUB, не более 4 знаков после запятой, нельзя самому себе.
3. **Проверка получателя**: Redis-кэш (`user:{id}`, TTL 60/10 сек) → внутренний эндпоинт Identity
   `/internal/users/{id}/eligibility`.
4. **Асинхронная обработка** фоновым воркером: холд в Wallets → Fraud-проверка → подтверждение
   холда (Completed) или освобождение (Failed). Промежуточное состояние `Confirming` при
   неопределённом результате.
5. **Transactional Outbox**: доменные события (`TransferCreated`, `TransferCompleted`,
   `TransferFailed`) пишутся в таблицу Outbox **в одной транзакции** с самим переводом.
6. **Аудит переходов**: таблица `TransferAudit` — кто/что/когда/из какого статуса в какой,
   в той же транзакции, что перевод и outbox (все 5 переходов, включая Held/Confirming, которые
   наружу не публикуются).
7. **История переводов**: `GET /transfers` в Payments и `GET /bff/transfers` в Gateway.
8. **Fallback при недоступности Fraud**: порог из `/fraud/settings` (кэш 5 мин); сумма ниже
   порога — Approve, иначе Block (`FallbackBlocked`); без порога блокируется всё.
9. **Тесты**: unit-тесты домена и application-слоя, тесты BFF в Gateway, E2E-сценарии на стенде.

---

## 3. Архитектура

Используется **чистая (Clean) архитектура с четырьмя слоями** + CQRS через MediatR
(команды/запросы разделены). Зависимости направлены внутрь: Host → Application → Domain,
Infrastructure реализует интерфейсы Application. Domain ни от чего не зависит.

```
src/
├── Otus.PaymentSystem.Payments.Domain          # бизнес-правила, агрегаты, события (без зависимостей)
├── Otus.PaymentSystem.Payments.Application     # сценарии (команды/запросы/оркестратор), интерфейсы портов
├── Otus.PaymentSystem.Payments.Infrastructure  # EF Core/PostgreSQL, Redis, HTTP-клиенты, миграции
└── Otus.PaymentSystem.Payments.Host            # Minimal API, фоновый воркер, DI, middleware
```

Почему так: домен можно тестировать без БД и сети; сценарии зависят только от интерфейсов
(`ITransferRepository`, `IWalletsClient`…), поэтому в тестах используются in-memory фейки
(`test/Otus.PaymentSystem.Payments.Application.Tests/Fakes/InMemoryFakes.cs`).

Ключевые паттерны:

- **Transactional Outbox** — события записываются в ту же БД-транзакцию, что и данные
  (единый `SaveChanges`), чтобы при публикации в шину (в будущем) не терялись события.
- **Идемпотентность на входе** — запись `IdempotencyKeys` резервируется ДО основной работы,
  уникальный ключ `(FromUserId, Key)` разруливает гонки на уровне БД.
- **Unit of Work** — `PaymentsUnitOfWork` оборачивает `SaveChangesAsync` и переводит
  Postgres-ошибки (23505 на `PK_IdempotencyKeys`, concurrency) в доменные исключения.
- **Очередь in-process** — `System.Threading.Channels` (`ChannelTransferWorkChannel`):
  HTTP-хендлер возвращает 202, работа продолжается в `TransferBackgroundService`.
- **Retry с коротким плечом** — 2 попытки на транзиентные ошибки (5xx/429, таймауты) при
  вызовах Wallets/Fraud; неопределённый результат фиксируется честно (Created/Confirming),
  а не «как получится».

Стиль: Minimal API, primary constructors, records, NRT, русские сообщения ошибок и комментарии
в неочевидных местах.

---

## 4. Модель данных (PostgreSQL, БД `otus_payments`, порт 5434)

| Таблица          | Назначение                                                                    |
|------------------|-------------------------------------------------------------------------------|
| `Transfers`      | Переводы (агрегат). `Amount numeric(18,4)`, статус int, `Version` — concurrency token, check-ограничения `Amount > 0` и `FromUserId <> ToUserId`, индекс `(FromUserId, CreatedAt)`. |
| `IdempotencyKeys`| Резервирование ключей. PK `(FromUserId, Key)`, `RequestHash` (SHA-256 тела), `State` (InProgress/Completed), `ResponseBody` (для реплея), `ExpiresAt` 24 ч, индекс по `ExpiresAt`. |
| `Outbox`         | События к публикации. `EventType`, `RoutingKey`, `Payload` (JSON), `PublishedAt` (null пока не опубликовано), `Attempts`, `NextAttemptAt`, индекс `(PublishedAt, NextAttemptAt)`. |
| `TransferAudit`  | Аудит переходов. `EventType`, `FromStatus`/`ToStatus`, `ActorUserId`, `Amount`, `Currency`, `FailureCode`, `FailureMessage`, `CorrelationId`, `OccurredAt`, индекс `(TransferId, OccurredAt)`. |

Миграции: `20261127071708_InitialCreate`, `20261130073424_AddTransferAudit`
(`src/Otus.PaymentSystem.Payments.Infrastructure/Migrations/`). Схема настраивается в
`src/Otus.PaymentSystem.Payments.Infrastructure/Persistence/Configurations/*.cs`.

---

## 5. Жизненный цикл перевода (машина состояний)

```
Created ──(холд в Wallets)──▶ Held ──(Fraud: Approve, confirm)──▶ Completed
   │                            │
   │                            ├──(Fraud: Block, release)──────▶ Failed (FraudBlocked / FallbackBlocked)
   │                            ├──(confirm упал/неизвестно)────▶ Confirming (WalletConfirmUnknown)
   │                            └──(release конфликт 409)───────▶ Confirming
   └──(холд отклонён 4xx)──────────────────────────────────────▶ Failed (WalletHoldRejected и др.)
```

Правила переходов зашиты в домене (`src/Otus.PaymentSystem.Payments.Domain/Aggregates/Transfer.cs`):
`MarkHeld` только из Created, `Complete` только из Held, `Fail` запрещён из Completed/Failed/Confirming,
`MarkConfirming` только из Held. Любое нарушение — `DomainException` → 409/400 через middleware.
`Version++` при каждом переходе; при конкурентном изменении EF кидает `DbUpdateConcurrencyException`
→ `TransferConcurrencyException` → воркер логирует и не повторяет (перевод остаётся в прежнем
статусе).

Статусы: `Created=0, Held=1, Completed=2, Failed=3, Confirming=4`.

---

## 6. API сервиса (что принимает и что отдаёт, и почему)

Все эндпоинты требуют JWT (`RequireAuthorization`); пользователь берётся из claim `sub`.

### POST /transfers — создать перевод
Заголовки: `Authorization: Bearer <token>` (обязательно), `Idempotency-Key` (1..200 символов),
опционально `X-Correlation-Id` (guid; если нет — генерируется).

Тело: `{ "toUserId": guid, "amount": decimal, "currency": "RUB" }`.

| Ответ | Условие | Почему так |
|-------|---------|------------|
| **202** + `{ "transferId", "status": "Created" }` | всё валидно, заявка принята | Деньги ещё не переведены: холд и fraud идут фоном. Синхронно ждать нельзя (два внешних вызова), поэтому приняли и вернули id — клиент опрашивает `GET /transfers/{id}`. |
| **202 (реплей)** + то же тело | тот же ключ и то же тело запроса | Идемпотентность: повтор запроса не создаёт второй перевод, а возвращает сохранённый ответ. |
| **400** | нет ключа / ключ > 200 символов; нет токена; самому себе; сумма ≤ 0; не RUB; > 4 знаков | Ошибки клиента, ничего не создаётся. Ошибка **тоже запоминается** под ключом идемпотентности — повтор того же плохого запроса вернёт тот же 400, а не попробует заново. |
| **404** `RecipientNotFound` | получатель не существует или не Active (по Identity) | Валидация получателя на входе, чтобы не делать холд впустую. |
| **409** `IdempotencyKeyReused` | тот же ключ, но другое тело запроса | Ключ уже занят другим запросом — клиент обязан взять новый ключ. |
| **409** `IdempotencyRequestInProgress` | тот же ключ, предыдущий запрос ещё обрабатывается | Защита от гонки при параллельных повторах. |
| **503** `RecipientValidationUnavailable` | Identity недоступен | Нельзя безопасно продолжать без проверки получателя. |

Порядок в хендлере: резервирование ключа идемпотентности (первый `SaveChanges`) → валидация
→ проверка получателя → создание Transfer + outbox + аудит + финализация записи идемпотентности
(второй `SaveChanges`) → постановка в очередь → 202. Именно поэтому в тестах
`SaveCount == 2` — гарантия атомарности «перевод + событие + аудит».

### GET /transfers/{id} — статус перевода
- **200** `TransferDto` (поля: id, fromUserId, toUserId, sourceWalletId, holdId, amount, currency,
  status, failureCode, failureMessage, createdAt, updatedAt, completedAt).
- **401** — нет/невалидный токен.
- **403** — перевод принадлежит другому пользователю (`FromUserId != sub`).
- **404** — не существует.

### GET /transfers?limit=N — история переводов отправителя
- **200** массив `TransferDto`, только свои переводы, новые первыми. `limit` зажимается в 1..100,
  по умолчанию 20. Сделан для BFF-эндпоинта истории (раньше был только точечный GET).

### GET /health — жив ли сервис (анонимно).

Формат ошибок — RFC 9457 Problem Details (`ApiProblems` из Shared-пакета
`Otus.PaymentSystem.AspNetCore`): `type/title/status/detail/code/traceId/correlationId`.
Доменные ошибки преобразует `DomainExceptionMiddleware` (NotFound→404, Forbidden→403,
Conflict→409, остальное→500 в Development с деталями).

---

## 7. Фоновый поток обработки

`POST /transfers` кладёт `TransferWorkItem(TransferId, AccessToken, CorrelationId)` в канал;
`TransferBackgroundService` читает канал и для каждого элемента вызывает
`TransferOrchestrator.ProcessAsync` (scoped-скоуп на каждый элемент).

Токен живёт только в этом in-memory элементе и **нигде не сохраняется и не логируется**.

Шаги (см. `src/Otus.PaymentSystem.Payments.Application/Services/TransferOrchestrator.cs`):

1. **Created → холд**: `GET wallets` → выбрать RUB-кошелёк → `POST wallets/{walletId}/holds`
   `{transferId, amount, recipientUserId}`. Успех → `MarkHeld` + сохранить (outbox: событий нет —
   холд не публикуется; аудит: `TransferHeld`).
   - 404/403/401/409 от Wallets → `Fail` (`SourceWalletNotFound` / `WalletAccessDenied` /
     `WalletHoldRejected`).
   - Транзиентная ошибка → перевод остаётся `Created` (автоповтора нет — см. ограничения).
2. **Held → fraud**: `POST fraud/check` `{transferId, fromUserId, toUserId, amount, currency}`.
   - `Approve` → `POST wallets/holds/{holdId}/confirm` → `Complete` → событие `TransferCompleted`.
   - `Block` → `POST wallets/holds/{holdId}/release` → `Fail` (`FraudBlocked`).
   - Fraud недоступен → fallback по порогу (`GET fraud/settings`, кэш 5 мин): сумма < порога —
     Approve, иначе Block с кодом `FallbackBlocked`; порога нет — блокируется всё.
   - Confirm упал (любая ошибка) → `MarkConfirming` (`WalletConfirmUnknown`) — результат
     неизвестен, нужна сверка, повторять confirm вслепую опасно.
   - Release вернул 409 → `MarkConfirming` — холд уже в странном состоянии, ручная сверка.
   - Release упал транзиентно → `Fail` (`HoldReleaseFailed`) с пометкой «требуется проверка».
3. Все переходы сохраняются одним `SaveChanges` вместе с outbox-событиями и аудит-записью
   (`SaveTransferAsync`) — три таблицы консистентны всегда.

Ретраи: 2 попытки на транзиентные ошибки (5xx/429, `HttpRequestException`, `TaskCanceledException`)
при вызовах Wallets; таймауты клиентов: Wallets 5 с, Fraud 2 с, Identity 3 с.

---

## 8. Outbox и аудит: что пишется и почему раздельно

**Outbox** (таблица `Outbox`, событие `IApplicationEvent` из SharedKernel):
- `TransferCreated`, `TransferCompleted`, `TransferFailed` — это **публикуемые** события
  (по архитектуре, `docs/architecture.ru.md` §5, Payments публикует только их; события холдов не
  публикует; `WalletCredited`/`WalletDebited` — зона Wallets).
- В сообщении: `EventType`, `RoutingKey`, `Payload` (JSON самого события), `OccurredAt`,
  `PublishedAt`/`Attempts`/`NextAttemptAt` — поля уже готовы под будущий диспетчер публикации.
- **Публикатора пока нет**: сообщения копятся с `PublishedAt = null` (известное ограничение MVP,
  следующий шаг — фоновый диспетчер/шина).

**Аудит** (таблица `TransferAudit`) покрывает **все 5 переходов**, включая Held и Confirming,
которые наружу не публикуются: `TransferCreated` (null→Created), `TransferHeld` (Created→Held),
`TransferCompleted`, `TransferFailed` (с `FailureCode`), `TransferConfirming`. Маппинг статус→тип
события — в `TransferAuditEntry.Create`. Аудитор: `ActorUserId = FromUserId` (инициатор).
Запись добавляется в том же `SaveChanges`, что перевод и outbox — аудит не может «отстать»
или потеряться. (Когда в M4 появится отдельный сервис Audit, эта таблица — готовый источник
для пересылки.)

---

## 9. Структура кода: где что лежит и зачем

Разбор понятий «простым языком» (что такое сервис, репозиторий, CQRS, MediatR и что делает
каждый файл) — в следующем разделе 10.

### Domain (`src/Otus.PaymentSystem.Payments.Domain`)
| Файл | Что делает |
|------|------------|
| `Aggregates/Transfer.cs` | Агрегат перевода, машина состояний, генерация доменных событий, guard'ы переходов |
| `Aggregates/TransferStatus.cs` | enum статусов |
| `Aggregates/IdempotencyRecord.cs`, `IdempotencyState.cs` | Запись идемпотентности: Start/CompleteAccepted/CompleteFailure, срок жизни 24 ч |
| `Aggregates/OutboxMessage.cs` | Обёртка события для outbox (+ MarkPublished/MarkAttempt для будущего паблишера) |
| `Aggregates/TransferAuditEntry.cs` | Фабрика аудит-записей, маппинг статус→EventType |
| `ValueObjects/Money.cs` | Деньги: RUB, 3-буквенный код, ≤ 4 знаков |
| `Events/*.cs` | Доменные события (TransferCreated/Completed/Failed + черновики из каркаса) |
| `Exceptions/DomainException.cs`, `Errors/DomainError.cs` | Доменные ошибки с кодом (NotFound/Forbidden/Conflict) |

### Application (`src/Otus.PaymentSystem.Payments.Application`)
| Файл | Что делает |
|------|------------|
| `Commands/CreateTransfer/CreateTransferCommand.cs` + `Handler.cs` | Команда и главный сценарий создания (идемпотентность, валидация, eligibility, сохранение, очередь). Хеш запроса — SHA-256 JSON полей без токена. |
| `Services/TransferOrchestrator.cs` | Фоновая обработка: холд → fraud → confirm/release, retry, fallback |
| `Queries/GetTransfer/*`, `GetTransfers/*` | Чтение перевода (403 чужой) и истории (свои, новые первыми, limit) |
| `Abstractions/*` | Порты: репозитории, UoW, клиенты Wallets/Fraud/Identity, кэш eligibility, канал работы |
| `Contracts/*` | DTO/контракты слоя: `TransferDto`, `CreateTransferResult`, `TransferWorkItem`, `FraudDecision`, `WalletHoldResult`, `UserEligibilityResult`, `ProblemResponse` |
| `Exceptions/*` | Исключения интеграций: `WalletOperationException(StatusCode, Code)`, `FraudUnavailableException`, `UserEligibilityUnavailableException`, `IdempotencyConflictException`, `TransferConcurrencyException` |

### Infrastructure (`src/Otus.PaymentSystem.Payments.Infrastructure`)
| Файл | Что делает |
|------|------------|
| `Persistence/PaymentsDbContext.cs` | DbContext; DbSet'ы Transfers, IdempotencyKeys, Outbox, TransferAudit |
| `Persistence/Configurations/*.cs` | Маппинги EF: типы колонок, индексы, check-ограничения, PK идемпотентности |
| `Persistence/Ef*Repository.cs` | Реализации репозиториев |
| `Persistence/PaymentsUnitOfWork.cs` | SaveChanges + перевод Postgres-ошибок (23505 → IdempotencyConflict, concurrency → TransferConcurrency) |
| `Persistence/PaymentsDbContextFactory.cs` | Фабрика для `dotnet ef` (design-time) |
| `Clients/WalletsClient.cs` | Typed HttpClient → Wallets: список кошельков, hold/confirm/release; проброс Bearer + X-Correlation-Id; ошибки → `WalletOperationException` с кодом из body (`code`) или по статусу |
| `Clients/FraudClient.cs` | `POST /fraud/check` и `GET /fraud/settings` (порог, кэш 5 мин); любые сбои → `FraudUnavailableException`; принимает decision "Approve"/"0", "Block"/"1" |
| `Clients/IdentityEligibilityClient.cs` | `GET /internal/users/{id}/eligibility` → `UserEligibilityResult(Exists, Eligible, Status)` |
| `Caching/RedisUserEligibilityCache.cs` | Ключ `user:{id}` = "1"/"0", TTL 60 с (eligible) / 10 с (нет); при сбое Redis — прозрачно в Identity |
| `Caching/InMemoryUserEligibilityCache.cs` | Fallback, если `Redis:ConnectionString` не задан |
| `DependencyInjection.cs` | Регистрация DbContext, репозиториев, UoW, HttpClient'ов с таймаутами, выбора кэша |
| `Migrations/*` | Миграции EF |

### Host (`src/Otus.PaymentSystem.Payments.Host`)
| Файл | Что делает |
|------|------------|
| `Program.cs` | Serilog (compact JSON), Swagger (по `Swagger:Enabled` или Development), MediatR, DI, JWT из JWKS (Shared `AddJwtBearerFromJwks`, ленивое обновление), AutoMigrate, middleware (CorrelationId, SerilogRequestLogging, UnhandledException, EmptyResponseProblem, DomainException), `/health`, маппинг эндпоинтов |
| `Endpoints/TransfersEndpoints.cs` | POST /transfers, GET /transfers, GET /transfers/{id}; извлечение sub/токена/ключей, problem-ответы |
| `Contracts/CreateTransferRequest.cs` | Тело запроса создания |
| `Background/ChannelTransferWorkChannel.cs` | In-process канал (Channel, SingleReader) |
| `Background/TransferBackgroundService.cs` | HostedService: цикл чтения канала → orchestrator в новом scope |
| `Middleware/CorrelationIdMiddleware.cs` | X-Correlation-Id: проброс/генерация и в логи |
| `Middleware/DomainExceptionMiddleware.cs` | DomainException → Problem Details (404/403/409) |

### Тесты
| Каталог | Что покрывает |
|---------|---------------|
| `test/Otus.PaymentSystem.Payments.Domain.Tests` | Guard'ы Transfer, Money, аудит-маппинг, идемпотентность (26 тестов) |
| `test/Otus.PaymentSystem.Payments.Application.Tests` | Хендлер создания (все коды, реплеи, гонка на резервировании, атомарность `SaveCount`), оркестратор (все ветки fraud/hold/confirm/release, аудит+outbox), история (20 тестов) |
| `test/Otus.PaymentSystem.Payments.Application.Tests/Fakes/InMemoryFakes.cs` | In-memory репозитории, `CountingUnitOfWork` (считает SaveChanges), `CapturingWorkChannel` |
| `test/Otus.PaymentSystem.Payments.Infrastructure.Tests` | PostgreSQL-персистентность: EF-маппинг, миграции, сохранение `Transfer` + `Outbox` + `TransferAudit` + `IdempotencyKey` одной транзакцией, уникальность ключа идемпотентности, выборки истории/аудита/outbox (6 тестов, нужна БД `PAYMENTS_TEST_DB`) |
| `test/Otus.PaymentSystem.Payments.Host.IntegrationTests` | HTTP-слой на реальной PostgreSQL с фейковыми Identity/Wallets/Fraud (`HttpMessageHandler`): создание перевода, happy path до `Completed`, недостаточно средств → `Failed/WalletHoldRejected`, fraud-блок → `Failed/FraudBlocked`, сбой confirm → `Confirming` и повтор, реплей идемпотентности, `GET /transfers/{id}` и история, аудит/outbox в БД (15 тестов, нужна БД `PAYMENTS_API_TEST_DB`) |

---

## 10. Путеводитель по папкам (простым языком)

«Экскурсия» по проекту Payments: для каждой папки — что в ней лежит, зачем она нужна и что
делают конкретные файлы. Сначала три понятия, без которых дальше будет сложно, потом подробно
про CQRS и MediatR (они в проекте повсюду), затем обход всех папок.

### 10.1. Три вещи, которые называются словом «сервис»

В .NET слово «сервис» означает три разные вещи — частая причина путаницы:

1. **Сервис-приложение (микросервис).** Отдельно запускаемая программа со своим API:
   Payments, Wallets, Identity, Gateway. У каждого свой порт, своя БД, свой процесс.
2. **Сервис-класс (Application Service).** Обычный класс без состояния, который содержит
   сценарий/бизнес-логику и координирует работу других объектов: вызывает репозитории, внешних
   клиентов, сохраняет через Unit of Work. Именно таков `TransferOrchestrator` в папке
   `src/Otus.PaymentSystem.Payments.Application/Services`. Такие классы не хранят данные между
   вызовами — их можно создавать заново на каждый запрос.
3. **Сервис в смысле DI-контейнера.** Фраза «зарегистрировать сервис» значит: сказать контейнеру
   внедрения зависимостей, как создавать объект определённого типа. Три времени жизни:
   - `Transient` — новый объект при каждом обращении;
   - `Scoped` — один объект на HTTP-запрос (или на один «скоуп» фонового воркера);
   - `Singleton` — один объект на всё время работы приложения.

Пример из кода (`src/Otus.PaymentSystem.Payments.Infrastructure/DependencyInjection.cs`):

```csharp
services.AddScoped<ITransferRepository, EfTransferRepository>(); // новый на каждый запрос
services.AddSingleton<IFraudClient, FraudClient>();              // один на всё приложение (у него внутренний кэш)
```

Правило: класс с состоянием, общим для всех запросов (кэш в `FraudClient`) — Singleton; класс,
работающий с БД (DbContext небезопасен при параллельном доступе) — Scoped.

### 10.2. Репозиторий и «порты» (Abstractions)

- **Репозиторий** — класс, который прячет всю работу с базой данных за простыми методами
  (`GetAsync`, `AddAsync`, `GetByUserAsync`). Остальной код не знает про SQL и EF Core: он говорит
  «дай перевод по id», а как это сделано — не его дело. Интерфейс репозитория лежит в Application
  (`ITransferRepository`), реализация — в Infrastructure (`EfTransferRepository`).
- **Abstractions** — папка интерфейсов-«портов»: Application объявляет, ЧТО ему нужно («кто-то,
  кто умеет сохранять переводы», «кто-то, кто умеет звонить в Wallets»), а Infrastructure
  предоставляет КАК. Благодаря этому Application можно тестировать без БД и сети, подставляя
  фейки (`test/Otus.PaymentSystem.Payments.Application.Tests/Fakes`).

### 10.3. CQRS простым языком

CQRS = Command Query Responsibility Segregation — «разделение ответственности команд и запросов».

Обычный подход: у сервиса есть методы на всё — `CreateTransfer()`, `GetTransfer()`,
`GetAllTransfers()` — всё в одном классе, код чтения и записи перемешан.

Идея CQRS: разделить операции на два вида и не смешивать их:

- **Команда (Command)** — приказ что-то ИЗМЕНИТЬ: «создай перевод». Меняет состояние системы.
  Может вернуть минимум данных (например, id созданного перевода), но её смысл — побочный
  эффект, а не ответ. Именуется повелительно: `CreateTransferCommand`.
- **Запрос (Query)** — просьба ДАННЫЕ ПРОЧИТАТЬ: «покажи перевод №5», «покажи историю». Ничего
  не меняет, только возвращает данные: `GetTransferQuery`, `GetTransfersQuery`.

Что это даёт:
1. По типу объекта сразу видно, меняет он данные или нет — читать код безопаснее.
2. Чтение и запись можно развивать независимо (в больших системах у них бывают разные хранилища
   и оптимизации).
3. Каждый сценарий — отдельный маленький класс, а не «простыня» методов.

В нашем проекте CQRS — «логический»: команды и запросы разделены на уровне кода, но работают
с одной и той же БД. Никаких раздельных хранилищ и event sourcing тут нет.

### 10.4. MediatR простым языком

Проблема: HTTP-эндпоинту нужно выполнить сценарий, но писать всю логику прямо в эндпоинте плохо
(там должно быть только «принял запрос — отдал ответ»). Значит, эндпоинт должен вызывать
какой-то класс. Но если эндпоинт будет знать конкретный класс и тащить его зависимости в
конструктор, получится жёсткая связка.

**MediatR** — библиотека, реализующая шаблон «Посредник» (Mediator): вы не вызываете обработчик
напрямую, а отправляете сообщение «в центр», и библиотека сама находит единственный
зарегистрированный обработчик для этого типа сообщения.

Ключевые типы MediatR:
- `IRequest<TResponse>` — маркер сообщения: «на это сообщение ожидается ответ типа TResponse».
- `IRequestHandler<TRequest, TResponse>` — обработчик: класс с методом `Handle`, который получает
  сообщение и возвращает ответ.
- `mediator.Send(message)` — отправка сообщения: MediatR находит обработчик через DI и вызывает его.

Как это выглядит в нашем коде:

1) Команда — просто «пакет данных», никакой логики:

```csharp
public sealed record CreateTransferCommand(
    Guid FromUserId, Guid ToUserId, decimal Amount, string Currency,
    string IdempotencyKey, string AccessToken, Guid CorrelationId)
    : IRequest<CreateTransferResult>;   // «на это сообщение отвечают CreateTransferResult»
```

2) Обработчик — вся логика здесь:

```csharp
public sealed class CreateTransferCommandHandler(
    IIdempotencyRepository idempotency,
    ITransferRepository transfers,
    /* ... */)
    : IRequestHandler<CreateTransferCommand, CreateTransferResult>
{
    public async Task<CreateTransferResult> Handle(CreateTransferCommand request, CancellationToken ct)
    {
        // идемпотентность → валидация → проверка получателя → сохранение → очередь → 202
    }
}
```

3) Эндпоинт остаётся тонким — он даже не знает о существовании класса-обработчика:

```csharp
CreateTransferResult result = await mediator.Send(command, cancellationToken);
```

Запросы устроены так же: `GetTransferQuery : IRequest<TransferDto>` и
`GetTransferQueryHandler : IRequestHandler<GetTransferQuery, TransferDto>`.

Как MediatR находит обработчики? В `src/Otus.PaymentSystem.Payments.Host/Program.cs`:

```csharp
builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblyContaining<CreateTransferCommand>());
```

Это значит «просканируй сборку, найди все IRequestHandler и зарегистрируй их в DI». При `Send`
MediatR смотрит на тип сообщения и достаёт нужный обработчик.

Что это даёт в сравнении с прямым вызовом сервиса:
- Эндпоинты не зависят от конкретных классов логики — только от интерфейса `IMediator`.
- Каждый сценарий — отдельный класс с понятным именем; его легко найти и легко тестировать
  (создал обработчик с фейками — вызвал `Handle`).
- Есть точка расширения — pipeline behaviors (обёртки вокруг каждого обработчика: логирование,
  валидация, транзакции). В этом проекте behaviors не используются, но архитектура к ним готова.

Почему `TransferOrchestrator` — обычный сервис, а не команда MediatR? Потому что его вызывает не
HTTP-эндпоинт, а фоновый воркер, и его работа — длинный сценарий с внешними вызовами и
переходами статусов. MediatR удобен для коротких «запрос → ответ», а оркестратору он не нужен:
это обычный scoped-класс, который воркер достаёт из DI.

### 10.5. Обход папок

**src/Otus.PaymentSystem.Payments.Domain** — «сердце»: чистые бизнес-правила.
Критерий: если файл можно объяснить, не произнося слов «база данных», «HTTP», «JSON»,
«контроллер», — ему место здесь. Domain не зависит ни от чего.

- `Aggregates/` — агрегаты. Агрегат — объект, который сам следит за своей целостностью:
  закрытые сеттеры, изменения только через методы с проверками (guard'ы).
  - `Transfer.cs` — перевод. Все переходы статусов только через его методы: `MarkHeld` (только
    из Created), `Complete` (только из Held), `Fail` (запрещён из Completed/Failed/Confirming),
    `MarkConfirming` (только из Held). Нарушение — `DomainException`. Сам создаёт доменные
    события и увеличивает `Version` (защита от конкурентных правок).
  - `IdempotencyRecord.cs` + `IdempotencyState.cs` — запись о том, что ключ идемпотентности уже
    использован: хеш запроса, состояние (InProgress/Completed), сохранённый HTTP-ответ для
    реплея, срок жизни 24 ч.
  - `OutboxMessage.cs` — «конверт» для доменного события: EventType, RoutingKey, Payload (JSON),
    флаги публикации. Создаётся из любого `IApplicationEvent`.
  - `TransferAuditEntry.cs` — фабрика записей журнала переходов: по текущему статусу определяет
    тип события (Created → "TransferCreated" и т.д.).
- `ValueObjects/Money.cs` — объект-значение «деньги»: неизменяемый record, сам проверяет свои
  правила (RUB, 3-буквенный код, максимум 4 знака). Отличие от агрегата: у значения нет
  идентичности — два «100 RUB» равны, а два перевода — нет.
- `Events/` — доменные события: факты, которые УЖЕ произошли (`TransferCreated`,
  `TransferCompleted`, `TransferFailed`). Их создаёт сам Transfer при переходах; слой Application
  раскладывает их в outbox. (Также в папке лежат события-заготовки из раннего каркаса —
  `PaymentCreated` и др., они не используются.)
- `Exceptions/DomainException.cs` + `Errors/DomainError.cs` — доменные ошибки с кодом (NotFound,
  Forbidden, Conflict). Доменный код «говорит» только ими; middleware в Host переводит их в
  HTTP-статусы.

**src/Otus.PaymentSystem.Payments.Application** — «сценарии»: ЧТО система делает, без
деталей КАК (без SQL, без HTTP). Зависит только от Domain и собственных интерфейсов.

- `Commands/CreateTransfer/` — команда и её обработчик (сторона записи CQRS).
  - `CreateTransferCommand.cs` — record-пакет данных: кто, кому, сколько, ключ идемпотентности,
    токен, correlationId. Токен приходит из HTTP-заголовка и нужен, чтобы фоновый воркер ходил в
    Wallets/Fraud от имени пользователя; в БД он не сохраняется.
  - `CreateTransferCommandHandler.cs` — главный сценарий создания, по шагам: (1) ключ уже есть —
    вернуть сохранённый ответ или 409; (2) зарезервировать ключ (первый SaveChanges — здесь
    выигрывается или проигрывается гонка параллельных запросов); (3) провалидировать (сумма,
    валюта, не самому себе); (4) проверить получателя (Redis-кэш → Identity); (5) создать
    Transfer + события в outbox + запись аудита + зафиксировать ключ (второй SaveChanges — всё
    атомарно); (6) положить работу в очередь; (7) вернуть 202.
- `Queries/` — запросы (сторона чтения CQRS): `GetTransfer/` (найти перевод; чужой — 403, нет —
  404) и `GetTransfers/` (история отправителя: только свои, новые первыми, limit 1..100).
- `Services/TransferOrchestrator.cs` — фоновая обработка перевода (подробно в §5–§7). Коротко:
  Created → холд в Wallets → Held → проверка Fraud → confirm (Completed) или release (Failed);
  неопределённый результат → Confirming; транзиентные ошибки → 2 повтора; недоступность Fraud →
  fallback по порогу. Каждый переход сохраняется одним SaveChanges вместе с outbox и аудитом.
- `Abstractions/` — интерфейсы-порты (см. 10.2): репозитории (`ITransferRepository`,
  `IIdempotencyRepository`, `IOutboxRepository`, `ITransferAuditRepository`),
  `IPaymentsUnitOfWork` (SaveChanges + перевод ошибок БД в доменные), клиенты (`IWalletsClient`,
  `IFraudClient`, `IUserEligibilityClient`), `IUserEligibilityCache`, `ITransferWorkChannel`
  (очередь работ).
- `Contracts/` — DTO и результаты. DTO (Data Transfer Object) — объект-переноска данных между
  слоями: только данные, ноль логики. `TransferDto` (что отдаём наружу), `CreateTransferResult`
  (HttpStatus + Body + TransferId + флаг Replayed), `TransferWorkItem` (пакет для очереди),
  `FraudDecision`, `WalletHoldResult`, `UserEligibilityResult`, `ProblemResponse` (RFC 9457).
- `Exceptions/` — исключения интеграций: `WalletOperationException(StatusCode, Code)` (что
  ответил Wallets), `FraudUnavailableException`, `UserEligibilityUnavailableException`,
  `IdempotencyConflictException` (гонка на ключе), `TransferConcurrencyException` (кто-то
  параллельно изменил перевод).

**src/Otus.PaymentSystem.Payments.Infrastructure** — «внешний мир»: БД, Redis, вызовы
других сервисов. Здесь живут реализации интерфейсов из Application.

- `Persistence/` — всё про базу:
  - `PaymentsDbContext.cs` — EF Core-контекст: входная точка в БД, наборы `Transfers`,
    `IdempotencyKeys`, `Outbox`, `TransferAudit`.
  - `Ef*Repository.cs` — реализации репозиториев (один метод — один запрос к БД).
  - `PaymentsUnitOfWork.cs` — обёртка над `SaveChangesAsync`: переводит технические ошибки БД в
    доменные (Postgres-код 23505 на PK_IdempotencyKeys → `IdempotencyConflictException`; конфликт
    версий → `TransferConcurrencyException`), чтобы Application не знал про Npgsql.
  - `Configurations/` — как классы маппятся в таблицы: имена таблиц, типы колонок
    (`numeric(18,4)`, `timestamptz`), индексы, check-ограничения (`Amount > 0`,
    `FromUserId <> ToUserId`), составной PK идемпотентности.
  - `Migrations/` — история изменений схемы БД (каждая миграция — «как из версии N получить
    N+1»). Применяются при старте, если `Database:AutoMigrate=true`.
  - `PaymentsDbContextFactory.cs` — фабрика для консольной команды `dotnet ef` (генерация
    миграций вне запущенного приложения).
- `Clients/` — HTTP-клиенты к другим сервисам:
  - `WalletsClient.cs` — список кошельков (берёт RUB-кошелёк отправителя), `POST /wallets/{id}/holds`,
    `POST /wallets/holds/{id}/confirm`, `POST /wallets/holds/{id}/release`. Пробрасывает
    Bearer-токен пользователя и X-Correlation-Id; ошибки превращает в `WalletOperationException`
    (достаёт `code` из тела ошибки).
  - `FraudClient.cs` — `POST /fraud/check` (Approve/Block) и `GET /fraud/settings` (порог
    fallback, кэш 5 минут). Любой сбой — `FraudUnavailableException`.
  - `IdentityEligibilityClient.cs` — `GET /internal/users/{id}/eligibility` →
    `UserEligibilityResult`.
- `Caching/` — кэш пригодности получателя: `RedisUserEligibilityCache` (ключ `user:{id}`, TTL
  60/10 с; сбой Redis прозрачно игнорируется) и `InMemoryUserEligibilityCache` (если Redis не
  настроен).
- `DependencyInjection.cs` — связывает всё вместе: DbContext, репозитории, UoW, HttpClient'ы с
  таймаутами (Identity 3 с, Wallets 5 с, Fraud 2 с), выбор кэша.

**src/Otus.PaymentSystem.Payments.Host** — «входная дверь»: HTTP, фоновая служба,
конфигурация.

- `Program.cs` — точка сборки приложения (composition root): Serilog → Swagger → MediatR →
  Infrastructure → очередь и воркер → JWT из JWKS → middleware → маппинг эндпоинтов → запуск.
  Порядок middleware важен: сначала логирование/ошибки, потом аутентификация/авторизация, потом
  эндпоинты.
- `Endpoints/TransfersEndpoints.cs` — HTTP-контракт: принимает запрос, вытаскивает всё нужное
  (sub, токен, Idempotency-Key, correlationId), собирает команду/запрос, шлёт через mediator,
  возвращает ответ. Никакой бизнес-логики — только «HTTP → сообщение» и «результат → HTTP».
- `Contracts/CreateTransferRequest.cs` — тело запроса POST (ToUserId, Amount, Currency).
- `Background/` — асинхронная обработка:
  - `ChannelTransferWorkChannel.cs` — очередь в памяти на `System.Threading.Channels`
    (продюсер — хендлер создания, потребитель — воркер).
  - `TransferBackgroundService.cs` — hosted service («фоновая служба»): работает всё время жизни
    приложения, читает канал и для каждого элемента создаёт scope и вызывает `TransferOrchestrator`.
- `Middleware/` — промежуточные слои HTTP-конвейера:
  - `CorrelationIdMiddleware.cs` — сквозной идентификатор запроса (проброс или генерация
    X-Correlation-Id) — по нему в логах виден весь путь одного запроса.
  - `DomainExceptionMiddleware.cs` — ловит `DomainException` и превращает в Problem Details:
    NotFound → 404, Forbidden → 403, Conflict → 409.

**test/** — тесты:
- `Otus.PaymentSystem.Payments.Domain.Tests/` — правила агрегатов и значений: guard'ы Transfer,
  правила Money, маппинг аудита, идемпотентность.
- `Otus.PaymentSystem.Payments.Application.Tests/` — сценарии на фейках: все ветки хендлера
  создания (202/400/404/409, реплеи, гонка), все ветки оркестратора, история. Фейки — в
  `Fakes/InMemoryFakes.cs` (`CountingUnitOfWork` считает SaveChanges — так проверяется
  атомарность; `CapturingWorkChannel` перехватывает работы из очереди).

### 10.6. Как читать код новичку: маршрут

1. `src/Otus.PaymentSystem.Payments.Host/Endpoints/TransfersEndpoints.cs` — что принимает HTTP
   и что возвращает.
2. `src/Otus.PaymentSystem.Payments.Application/Commands/CreateTransfer/CreateTransferCommandHandler.cs` —
   главный сценарий создания.
3. `src/Otus.PaymentSystem.Payments.Domain/Aggregates/Transfer.cs` — правила статусов.
4. `src/Otus.PaymentSystem.Payments.Application/Services/TransferOrchestrator.cs` — что происходит
   после 202.
5. `src/Otus.PaymentSystem.Payments.Infrastructure/Clients/*` — как выглядят вызовы соседних сервисов.

---

## 11. Интеграции с другими сервисами (контракты)

| Сервис | Вызовы из Payments | Что ожидается |
|--------|--------------------|---------------|
| Identity | `GET /internal/users/{id}/eligibility` (3 с таймаут) | 200 `{exists, eligible, status}`; пользователя нет → `{false, false, null}` |
| Wallets | `GET /wallets` (список кошельков, берём RUB); `POST /wallets/{walletId}/holds` `{transferId, amount, recipientUserId}` → `{id, walletId, status}`; `POST /wallets/holds/{holdId}/confirm`; `POST /wallets/holds/{holdId}/release` | 2xx успех; 4xx/5xx → коды FailureCode; в тело ошибки кладётся `code` (клиент его достаёт) |
| Fraud | `POST /fraud/check` `{transferId, fromUserId, toUserId, amount, currency}` → `{decision: "Approve"\|"Block"}`; `GET /fraud/settings` → `{fallbackThreshold}` | Любой сбой → `FraudUnavailableException` → fallback по порогу |
| Redis | `user:{userId}` = "1"/"0" | Кэш eligibility получателя (60/10 с) |
| Gateway | Payments — target кластера `payments` (`/api/transfers/**` → `/transfers/**`) | Прокси с `AuthorizationPolicy: authenticated` |

---

## 12. Что изменено в других сервисах и почему

Работа над Payments потребовала изменений в других сервисах репозитория
(ветка `feature/payments`):

1. **Identity — добавлен эндпоинт** `GET /internal/users/{id:guid}/eligibility`
   (`../Identity/src/Otus.PaymentSystem.Identity.Host/Endpoints/EligibilityEndpoints.cs`,
   + маппинг в `Program.cs`).
   *Зачем:* Payments должен проверять получателя, но внутреннего контракта не было, а
   публичные профили раскрывали бы PII. Эндпоинт возвращает только `{exists, eligible, status}`
   и защищён обычным JWT (сервисной аутентификации в MVP нет).
2. **Gateway — маршрут прокси** `transfers` в `appsettings.json`: `/api/transfers/{**catch-all}` →
   `/transfers/{**catch-all}` на кластер `payments` (`http://localhost:5301/`), политика
   `authenticated`. *Зачем:* единый публичный вход через Gateway.
3. **Gateway — `Gateway.Host.csproj`**: явно закреплены `Microsoft.IdentityModel.Protocols.OpenIdConnect`
   и `System.IdentityModel.Tokens.Jwt` версии 8.14.0. *Зачем:* JwtBearer 10.0.0 тянет
   OpenIdConnect 8.0.1, а Shared-пакет пинит 8.14.0 — при смешении версий валидация JWT падала
   с `MissingMethodException` (Base64UrlEncoder). В файле оставлен комментарий с объяснением.
4. **Gateway — BFF `GET /bff/transfers`**: агрегирующий эндпоинт истории переводов.
   *Зачем:* фронтенду нужна история «своих» переводов без прямого хождения в Payments; BFF
   пробрасывает `Authorization` и `X-Correlation-Id`, валидирует `limit` (1..100, default 20),
   маппит ошибки: не-2xx от Payments → 502, битый JSON → 502, недоступность → 503, таймаут → 503.
   Плюс `Program.cs`: HttpClient с именем `BffEndpoints.PaymentsClientName = "payments"`
   (BaseAddress из конфига `ReverseProxy:Clusters:payments`, таймаут 5 с).
   Существующий `GET /bff/wallets` (агрегация кошельков + операций) — из предыдущих недель,
   Payments его не меняет.
5. **OpenAPI-спеки**: добавлен `openapi/payments.v1.json`; перегенерированы
   `openapi/identity.v1.json` и `openapi/gateway.v1.json`. CI-джобы `openapi-*-drift` падают,
   если спека не совпадает с кодом, поэтому после правок эндпоинтов спеки нужно перегенерировать
   (рецепт — в разделе 15).
6. **Wallets — НЕ изменялся.** Эндпоинты холдов (`WalletHoldsEndpoints.cs`: `/wallets/{id}/holds`,
   `/wallets/holds/{id}/confirm`, `/wallets/holds/{id}/release`) уже были в main; Payments только
   их потребляет. Открытый пункт #56 вне этого сервиса: публикация `WalletCredited`/`WalletDebited`
   из outbox Wallets (зона сервиса Wallets).

---

## 13. BFF в Gateway (как устроен)

`../Gateway/src/Otus.PaymentSystem.Gateway.Host/Endpoints/BffEndpoints.cs`:
- Группа `/bff` с `RequireAuthorization`; пользователь из claim `sub`.
- `GET /bff/wallets` — агрегирует список кошельков и последние операции каждого (параллельные
  запросы к Wallets через `IHttpClientFactory`), сводит итоги по валютам. При сбое хотя бы одного
  запроса истории — 502 без частичного ответа (нет «полупустых» сводок). 503 при недоступности.
- `GET /bff/transfers` — проксирует историю из Payments (см. выше). Логика сознательно тонкая:
  бизнес-правила остаются в Payments.
- Ошибки — те же Problem Details; заголовки `Authorization` и `X-Correlation-Id` пробрасываются
  вниз, чтобы сквозной traceId работал по всей цепочке.

---

## 14. Как это проверяется

- **Unit-тесты Payments:** `dotnet test Payments/Otus.PaymentSystem.Payments.sln --filter "FullyQualifiedName!~Postgres & FullyQualifiedName!~IntegrationTests"` — 46 тестов Domain/Application, без БД.
- **PostgreSQL-тесты Payments** (реальная БД, фейковые внешние сервисы):
  - `Infrastructure.Tests` — 6 тестов персистентности (нужна `PAYMENTS_TEST_DB`, например `otus_payments_test`);
  - `Host.IntegrationTests` — 15 HTTP-тестов (нужна `PAYMENTS_API_TEST_DB`, например `otus_payments_api_test`).
  Локально БД создаются в контейнере `otus-payments-postgres` (dev compose, порт 5434):
  `docker exec otus-payments-postgres createdb -U postgres otus_payments_test` (и так же `otus_payments_api_test`),
  затем `PAYMENTS_TEST_DB="Host=localhost;Port=5434;Database=otus_payments_test;Username=postgres;Password=..."` и
  `PAYMENTS_API_TEST_DB="Host=localhost;Port=5434;Database=otus_payments_api_test;Username=postgres;Password=..."`,
  после чего `dotnet test Payments/Otus.PaymentSystem.Payments.sln` без фильтра. Тесты `Postgres` и
  `IntegrationTests` в unit-прогон не входят.
- **Gateway:** unit-часть (`FullyQualifiedName!~IntegrationTests`), а в
  `Gateway.Host.IntegrationTests` — 15 тестов на PostgreSQL, из них 3 сквозных transfers E2E через
  Gateway с настоящими JWT Identity: регистрация → логин → кошелёк → пополнение → перевод →
  `Completed` → повтор ключа идемпотентности → балансы → `/bff/transfers`, `/api/transfers`,
  `/bff/wallets` → проверка `TransferAudit`/`Outbox` в БД Payments; недостаточно средств →
  `Failed/WalletHoldRejected` и неизменный баланс; анонимные запросы → 401. Нужны
  `IDENTITY_API_TEST_DB`, `WALLETS_API_TEST_DB`, `PAYMENTS_API_TEST_DB` (БД `*_api_test`).
- **CI** (`.github/workflows/ci.yml`): матрица сборок по сервисам, джобы
  `openapi-identity/gateway/payments-drift` (сверка спек), `identity-integration-tests`,
  `wallets-integration-tests`, `payments-integration-tests` (Postgres 17 + `PAYMENTS_TEST_DB`/`PAYMENTS_API_TEST_DB`),
  `gateway-e2e-tests` (создаёт `otus_identity_api_test` и `otus_payments_api_test` и гоняет весь
  `Gateway.Host.IntegrationTests`).
- **E2E-стенд** (12+1 сценарий на локальном стенде с заглушкой `FraudStub/`): happy path
  (перевод 100 RUB → Completed, деньги у получателя), реплей того же
  ключа, тот же ключ с другой суммой → 409, перевод самому себе → 400, без ключа → 400, без
  токена → 401, несуществующий получатель → 404, fraud-блок (≥ 900) → Failed/FraudBlocked,
  недостаточно средств → Failed/WalletHoldRejected, баланс отправителя сходится, история через
  `/bff/transfers` видит переводы.
  Перед повторным прогоном: `TRUNCATE "IdempotencyKeys","Outbox","Transfers","TransferAudit"`
  в `otus_payments`.
- **Проверка аудита в БД:** `SELECT "EventType","FromStatus","ToStatus","FailureCode","Amount"
  FROM "TransferAudit" ORDER BY "OccurredAt";` — у Completed-перевода цепочка
  Created→Held→Completed, у заблокированного — ...→Failed/FraudBlocked, у бедного —
  Created→Failed/WalletHoldRejected; в Outbox при этом только Created/Completed/Failed.

---

## 15. Конфигурация и запуск

Переменные Payments Host (см. `src/Otus.PaymentSystem.Payments.Host/appsettings.json` и
`appsettings.Development.json`): `ConnectionStrings:PaymentsDb` (обязательна), `Jwt:JwksUri`,
`Services:Identity|Wallets|Fraud` (URL сервисов), `Redis:ConnectionString` (пусто → in-memory
кэш), `Swagger:Enabled`, `Database:AutoMigrate` (true → миграции при старте).

Локальный запуск (Docker: из корня репозитория `docker compose -f docker-compose.dev.yml up -d`
даёт Postgres 5433/5434 и Redis 6379; сервисы — `dotnet run`). В демо-стеке (`docker-compose.yml`)
Payments поднимается готовым GHCR-образом вместе с Redis, заглушкой `fraud` и БД `otus_payments`
(одноразовый `payments-db-bootstrap` создаёт её в общем PostgreSQL). Пошаговый ручной сценарий перевода через Gateway (Swagger + проверка аудита и outbox в БД): [docs/demo-m3.ru.md](../docs/demo-m3.ru.md).

```bash
# ВАЖНО: явно Development! Без launch-profile ASPNETCORE_ENVIRONMENT = Production,
# и Identity упадёт (нужен Jwt:PrivateKeyPem), а Payments/Wallets возьмут docker-адреса.
ASPNETCORE_ENVIRONMENT=Development \
ConnectionStrings__PaymentsDb="Host=localhost;Port=5434;Database=otus_payments;Username=postgres;Password=postgres" \
Jwt__JwksUri="http://localhost:5100/.well-known/jwks.json" \
Services__Identity="http://localhost:5100/" Services__Wallets="http://localhost:5200/" Services__Fraud="http://localhost:5300/" \
Redis__ConnectionString="localhost:6379" Database__AutoMigrate=true \
dotnet run --project src/Otus.PaymentSystem.Payments.Host --no-launch-profile --urls http://localhost:5301
```

Аналогично Identity (5100, `ConnectionStrings__IdentityDb` → 5433 `otus_identity`, юзер
`otus`/`otus_dev_password_change_me` — из `.env` Identity), Wallets (5200, `otus_wallets`),
Gateway (8080, конфиг уже указывает на localhost), Fraud-заглушка (5300,
`dotnet run --project FraudStub --urls http://localhost:5300`, блок при amount ≥ 900).
Swagger: у Gateway — `http://localhost:8080/swagger` (BFF-эндпоинты; открывать строго по
`localhost:8080`, в спеке server жёстко `localhost:8080` — иначе «Failed to fetch»).
У Identity/Wallets/Payments свои Swagger на 5100/5200/5301: в Development в спеку первым
сервером добавлен собственный адрес сервиса, поэтому кнопка Execute работает прямо из
браузера (запрос идёт на тот же порт, CORS не нужен). Второй сервер в выпадающем списке —
Gateway (edge); в Production спека содержит только его, закоммиченные openapi/*.v1.json
не меняются.

Перегенерация OpenAPI (после изменения эндпоинтов, как в CI; из корня репозитория):
```bash
ASPNETCORE_ENVIRONMENT=Production Swagger__Enabled=true \
ConnectionStrings__PaymentsDb="Host=localhost;Database=otus_payments;Username=postgres;Password=postgres" \
dotnet run --project Payments/src/Otus.PaymentSystem.Payments.Host -c Release --no-launch-profile --urls http://127.0.0.1:5301 &
curl -sf http://127.0.0.1:5301/swagger/v1/swagger.json -o openapi/payments.v1.json
# Gateway аналогично на 8080 → openapi/gateway.v1.json
```

---

## 16. Известные ограничения MVP (честно)

1. **Outbox без публикатора** — события только пишутся; диспетчер, читающий `PublishedAt = null`
   и публикующий в шину, не реализован.
2. **Очередь in-process** (`Channel`) — если Payments упадёт/перезапустится, переводы в
   `Created`/`Held`/`Confirming` не будут автоматически подхвачены при старте (нет скана
   «незавершённых» и повторного enqueue). Это осознанное упрощение; следующий шаг — персистентная
   очередь или восстановление при старте.
3. **Confirming требует ручной сверки** — автоповтор confirm опасен (неизвестно, прошёл ли он);
   сервис честно фиксирует неопределённость (`WalletConfirmUnknown`).
4. **Только RUB**, сумма ≤ 4 знаков; у отправителя ищется только RUB-кошелёк.
5. **Fraud-заглушка** — настоящий Fraud не реализован; контракт `POST /fraud/check` +
   `GET /fraud/settings` реализует заглушка `FraudStub/` (в демо-стеке — сервис `fraud`).
6. **Нет сервисной аутентификации** — внутренние вызовы ходят с JWT пользователя
   (access token из запроса), внутренний эндпоинт Identity защищён тем же JWT.
7. **Идемпотентность 24 ч** — записи `ExpiresAt` +24 ч; фоновой очистки истёкших записей нет.
8. **Wallets не публикует `WalletCredited`/`WalletDebited`** через outbox — оставшийся пункт
   задачи #56, принадлежит сервису Wallets (в объём работ Payments не входил).

---

## 17. Чек-лист «где что чинить»

- **Изменить правила/статусы** → `src/.../Domain/Aggregates/Transfer.cs` + `TransferStatus.cs`;
  новые поля событий → `src/.../Domain/Events/*`.
- **Изменить поведение создания** (валидация, порядок шагов, коды ответов) →
  `src/.../Application/Commands/CreateTransfer/CreateTransferCommandHandler.cs`.
- **Изменить фоновую обработку** (порядок, retry, fallback) →
  `src/.../Application/Services/TransferOrchestrator.cs`.
- **Изменить схему БД** → `src/.../Infrastructure/Persistence/Configurations/*.cs` + миграция
  (`dotnet ef migrations add <Name> --project src/Otus.PaymentSystem.Payments.Infrastructure
  --startup-project src/Otus.PaymentSystem.Payments.Host`).
- **Новые эндпоинты/параметры** → `src/.../Host/Endpoints/TransfersEndpoints.cs` + DTO в
  `src/.../Application/Contracts` + **перегенерировать `openapi/payments.v1.json`** (иначе
  CI drift упадёт).
- **Изменить контракты внешних вызовов** → `src/.../Infrastructure/Clients/*` +
  `src/.../Application/Abstractions/*`.
- **BFF-логика** → `../Gateway/src/.../Host/Endpoints/BffEndpoints.cs` (+ перегенерация
  `gateway.v1.json`).
- **Ошибки/коды** → `src/.../Application/Exceptions/*` и `Contracts/ProblemResponse.cs`;
  доменные ошибки — `src/.../Domain/Errors/DomainError.cs`.
- **Тесты** → соответствующие `*Tests` рядом с изменяемым слоем; фейки — `Fakes/InMemoryFakes.cs`.

---

## 18. Краткая шпаргалка по потоку запроса

```
Клиент → Gateway /api/transfers (JWT) → Payments POST /transfers
  1. Idempotency-Key: есть запись? → реплей/409. Нет → зарезервировать (Save #1).
  2. Валидация (сумма/валюта/не себе) → 400 при ошибке (запоминается под ключом).
  3. Получатель: Redis user:{id} → Identity /internal/users/{id}/eligibility → нет/не Active → 404.
  4. Transfer(Created) + Outbox(TransferCreated) + TransferAudit(Created) + ключ=Completed (Save #2).
  5. В канал → 202 {transferId, status:"Created"}.

Фоново (TransferBackgroundService → TransferOrchestrator):
  Created: GET wallets (RUB) → POST wallets/{id}/holds → Held (+аудит TransferHeld)
  Held:    POST fraud/check → Approve: POST confirm → Completed (+TransferCompleted в outbox)
                           → Block:   POST release → Failed/FraudBlocked (+TransferFailed)
  Сбои:    Confirm неизвестен → Confirming (ручная сверка); холд 4xx → Failed с кодом причины.
```
