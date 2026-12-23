# ADR 0008. Outbox: запись через SaveChangesInterceptor, контракт событий и публикация

- **Статус:** Implemented in M4W13 для Wallets (#169) и Payments (#58); оба publisher используют общий пакет `Otus.PaymentSystem.Messaging.RabbitMq`
- **Дата:** 2026-12-07
- **Контекст:** M4W13 (#58); на момент принятия `main` = `6bf0dd4`
- **Связанные документы:** [architecture.ru.md](../architecture.ru.md) · [bounded-contexts.md](../bounded-contexts.md) · [wallets-entity-interactions.ru.md](../wallets-entity-interactions.ru.md) · [db-schema.ru.md](../db-schema.ru.md) · [ADR 0006](./0006-wallet-operations-idempotency.md) · [ADR 0007](./0007-wallet-holds.md)

## Контекст

В Wallets есть таблица `Outbox`, `DbSet<Outbox>` и конфигурация EF, но писателя нет:
агрегаты накапливают `IDomainEvent`, а `Wallet.ClearDomainEvents` не вызывается нигде,
в брокер ничего не уходит. События уже описаны как `IApplicationEvent` — у них есть `EventId`,
`Timestamp`, `CorrelationId`, `CausationId`, `ContextName` и `RoutingKey`
(`wallet.created`, `wallet.balance.deposited`, `wallet.balance.withdrawn`,
`wallet.balance.transferred.in`, `wallet.balance.transferred.out`, `wallet.frozen`, `wallet.closed`).

Payments в `main` с M3 (#176): `Transfer` есть, outbox-запись пишется в одной транзакции с ним;
publisher Payments реализован в #58 на общем RabbitMQ-транспорте. Identity в MVP событий не публикует.

Нужно зафиксировать до кода:

1. где появляется строка outbox и как она попадает в одну транзакцию с бизнес-данными;
2. как называется публикуемое событие и что считается контрактом;
3. как из outbox получается сообщение с at-least-once и дедупликацией у потребителей.

Ограничения: один `SaveChanges` на команду (ADR 0006/0007); домен не зависит от брокера и outbox;
Wallets-срез реализуем до M3, Payments — после #56.

## Решение

### 1. Строку outbox пишет `SaveChangesInterceptor`, а не handler и не домен

В `Wallets.Infrastructure` добавляется `OutboxSaveChangesInterceptor` : `SaveChangesInterceptor`
и регистрируется в DI вместе с `WalletsDbContext`. Порядок работы:

1. `SavingChanges` / `SavingChangesAsync` (до сохранения): перебрать `ChangeTracker`
   по агрегатам, реализующим `IHasDomainEvents`, взять их `DomainEvents` типа `IApplicationEvent`
   и добавить в контекст строки `Outbox`. Строки попадают в тот же `SaveChanges` и в ту же
   транзакцию, что и бизнес-данные.
2. `SavedChanges` / `SavedChangesAsync` (после успешного commit): вызвать `ClearDomainEvents`
   на сохранённых агрегатах. Если `SaveChanges` упал, события остаются в агрегате и будут
   записаны следующей попыткой — «полу-outbox» невозможен.

Маркерный интерфейс `IHasDomainEvents` (`IReadOnlyCollection<IDomainEvent> DomainEvents`,
`void ClearDomainEvents()`) добавляется в `SharedKernel`; `Wallet` его реализует — новых членов
у агрегата не появляется.

`Shared` подключается к сервисам NuGet-пакетом из GitHub Packages, а не проектом, поэтому
интерфейс попадает в Wallets только с новым выпуском: **`SharedKernel`/`AspNetCore` 1.1.0**
(minor — новый публичный тип), тег `shared-v1.1.0`, затем `./scripts/bump-shared.ps1 -Version 1.1.0`
и PR потребителей. Сборка `Shared.sln` сама по себе ничего не меняет: `Wallets.Domain` продолжит
восстанавливать 1.0.2, где этого типа нет.

Маппинг события в строку — единственное место, где живёт сериализация:

| Колонка `Outbox` | Значение |
|---|---|
| `Id` | `IApplicationEvent.EventId` — он же AMQP `MessageId` и ключ дедупликации у потребителей |
| `EventType` | `IApplicationEvent.RoutingKey` (например, `wallet.balance.deposited`) — сразу пригоден как routing key |
| `EventName` | CLR-имя фактического типа события — значение заголовка AMQP `event-type` |
| `CorrelationId` | `IApplicationEvent.CorrelationId` — значение заголовка AMQP `correlation-id` |
| `Payload` | JSON самого события (`System.Text.Json`, camelCase), без внешнего envelope; включает общие поля `eventId`, `timestamp`, `correlationId`, `causationId`, `contextName`, `routingKey` и поля конкретного события |
| `OccurredAt` | `IApplicationEvent.Timestamp` |
| `PublishedAt` | `NULL` до успешной публикации |

`Id = EventId` даёт бесплатную идемпотентность: PK не даст записать одно событие дважды,
а потребитель видит стабильный идентификатор при retry и повторной доставке.

`DbContext` не знает про брокер, домен — про outbox, handler не делает ничего дополнительно.

### 2. Контракт события = доменное событие один-в-один

Отдельных integration-DTO в MVP нет: публикуется та же запись, что поднял агрегат, с тем же
именем. Канонические имена — из кода:

| Событие | Routing key | Когда | Поля события |
|---|---|---|---|
| `WalletCreated` | `wallet.created` | создание кошелька | `WalletId` (Guid), `UserId` (Guid), `Currency` (string), `Timestamp` (DateTimeOffset) |
| `BalanceDeposited` | `wallet.balance.deposited` | пополнение | `WalletId` (Guid), `Amount` (decimal), `Currency` (string), `OperationId` (Guid), `Timestamp` (DateTimeOffset) |
| `BalanceWithdrawn` | `wallet.balance.withdrawn` | списание | `WalletId` (Guid), `Amount` (decimal), `Currency` (string), `OperationId` (Guid), `Timestamp` (DateTimeOffset) |
| `BalanceTransferredOut` | `wallet.balance.transferred.out` | `confirm` — списание у отправителя | `WalletId` (Guid), `Amount` (decimal), `Currency` (string), `TransferId` (Guid), `Timestamp` (DateTimeOffset) |
| `BalanceTransferredIn` | `wallet.balance.transferred.in` | `confirm` — зачисление получателю | `WalletId` (Guid), `Amount` (decimal), `Currency` (string), `TransferId` (Guid), `Timestamp` (DateTimeOffset) |
| `WalletFrozen` / `WalletClosed` | `wallet.frozen` / `wallet.closed` | модель есть, в MVP не поднимаются | — |

Общая часть `IApplicationEvent` также содержит `EventId`, `Timestamp`, `CorrelationId`, `CausationId`, `ContextName` и `RoutingKey`. В JSON свойства сериализуются в camelCase; в Outbox `EventName` и `CorrelationId` хранятся отдельно, чтобы publisher мог выставить диагностические заголовки без разбора payload.

`WalletCredited` / `WalletDebited` из DoD #58 и #60 — это обобщающие слова, а не имена типов.
Их следует читать как `BalanceDeposited` / `BalanceWithdrawn`, а «после confirm» — как
`BalanceTransferredOut` + `BalanceTransferredIn`. Доменные события не переименовываем:
имя и routing key уже зафиксированы в коде и в `bounded-contexts.md`, переименование даст
шум в миграциях, тестах и контрактах ради косметики.

События холдов (`PlaceHold`/`ReleaseHold`) не публикуются — это внутреннее состояние Wallets.

### 3. Публикация — hosted service с `FOR UPDATE SKIP LOCKED`

`OutboxPublisher` в Wallets и Payments — `BackgroundService`:

1. В транзакции взять пачку неопубликованных строк (`PublishedAt IS NULL`) в порядке `OccurredAt`
   с `FOR UPDATE SKIP LOCKED`, затем сразу закоммитить выборку — блокировки не удерживаются
   во время ожидания подтверждений брокера.
2. Опубликовать в topic exchange соответствующего bounded context (`otus.wallets` или `otus.payments`) с обязательной маршрутизацией (`mandatory`), routing key = `EventType`,
   `MessageId` = `Id`, `ContentType` = `application/json`; заголовки — `event-type` (имя типа
   для диагностики), `occurred-at`, `correlation-id`.
3. Отметить `PublishedAt` после подтверждения брокера отдельным `UPDATE`.
4. При ошибке — retry с backoff, строка остаётся неопубликованной; порядок между событиями
   не гарантируется.

Поскольку выборка коммитится до публикации, несколько одновременно работающих publisher-инстансов
могут выбрать одну и ту же ещё не отмеченную пачку. Падение между publish и `PublishedAt` также
даёт дубль — это осознанный at-least-once. Потребители дедуплицируют по стабильному `eventId`:
Audit — `Events.EventId UNIQUE`, Notifications — `SentMessages (EventId, Channel) UNIQUE`.

Миграция `AddOutboxMetadata` добавляет к `Outbox` обязательные колонки `EventName` и `CorrelationId`, а также частичный индекс `IX_Outbox_OccurredAt_Pending` по `OccurredAt` с условием `WHERE "PublishedAt" IS NULL`.

### 4. Границы этапа

- **Wallets-срез W13** (RabbitMQ в Compose, топология, interceptor, publisher, тесты) закрыт
  12.12.2026 (#169), от M3 не зависит.
- **Payments-часть W13** (publisher `TransferCreated`/`Completed`/`Failed`): outbox-записи пишутся
  в той же транзакции с transfer, а публикация реализована в #58 через общий Shared transport.
- Audit (#59) и Notifications (#60) можно поднимать на событиях Wallets; их полный DoD
  с переводами закрывается после публикации Payments-событий (#58).
- **Предусловие (выполнено):** выпуск `Shared` 1.1.0 (тег `shared-v1.1.0` + `bump-shared.ps1`) —
  без него `Wallet : IHasDomainEvents` не компилируется.

## Следствия

- M4W13 начинается не с кода Wallets, а с выпуска `Shared` 1.1.0: merge интерфейса → тег →
  публикация → bump потребителей. Обратный порядок (bump до публикации) ломает restore во всех
  девяти проектах-потребителях.
- Один механизм на все сервисы: новый агрегат получает outbox, реализовав `IHasDomainEvents`,
  без правок handler'ов.
- Тесты: unit — на interceptor с `InMemory`/SQLite; integration — на PostgreSQL: `SaveChanges`
  создаёт строку, падение сохранения не теряет событие, повторная публикация не создаёт дубль.
- Ограничение: строки, записанные в обход `WalletsDbContext` (raw SQL, `ExecuteUpdate`),
  outbox не получат — это правило, а не баг; в ревью проверяем, что балансовые операции идут
  через агрегат и `SaveChangesAsync`.
- `EventType` хранит routing key, а не имя CLR-типа: колонка читается как «тема сообщения».
  Имя типа уходит в заголовок `event-type` для диагностики.
- При появлении второго потребителя с другой формой (merchant webhooks, M6) вводим
  `Shared.Contracts` с явными DTO и версионированием; до этого — один-в-один.
- Транспорт не покрыт автотестами: брокера нет на машинах разработчиков и в CI. Интерцептор
  и `OutboxPublisher` проверяются через фейковый `IIntegrationEventPublisher`, а реальная
  публикация — ручным smoke на стенде ([demo-m4.ru.md](../demo-m4.ru.md),
  [testing-strategy.ru.md](../testing-strategy.ru.md), «Пробелы»).

## Альтернативы

1. **Писать outbox в каждом handler'е.** Отклонено: шесть handler'ов уже сейчас, в M3 их станет
   больше; забытый вызов = потерянное событие, а ошибку видно только в проде.
2. **Писать outbox в репозитории (`IWalletRepository.SaveChangesAsync`).** Отклонено:
   персистентность начинает знать про события и сериализацию, а для нового агрегата
   (Payments) механизм придётся дублировать.
3. **Домен создаёт `Outbox` сам.** Отклонено: домен зависел бы от формата хранения и брокера;
   `Outbox` остаётся инфраструктурной деталью.
4. **`SaveChangesInterceptor` + MassTransit EF-outbox.** Отклонено на MVP: собственный
   interceptor — 100 строк, полностью контролируемый SQL, без внешней зависимости и её
   лицензионных изменений; выбор брокерного клиента зафиксирован отдельно: выбран
   `RabbitMQ.Client` (ADR 0009), и на interceptor он не влияет.
5. **Хранить `EventType` = имя CLR-типа.** Отклонено: publisher'у нужен routing key, а
   восстановление ключа из имени — хрупкая эвристика (`BalanceTransferredIn` → `...transferred.in`).
