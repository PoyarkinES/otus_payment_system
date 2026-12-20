# Ретро M3 — Transfer (Payments)

**План:** январь 2027 (демо и ретро — 18–24 января 2027). **Факт:** M3 закрыт **18 декабря 2026**, досрочно.
**Задачи:** [#56](https://github.com/PoyarkinES/otus_payment_system/issues/56) (аудит, BFF, outbox), [#57](https://github.com/PoyarkinES/otus_payment_system/issues/57) (интеграционные тесты, E2E, демо), [#172](https://github.com/PoyarkinES/otus_payment_system/issues/172) (маршрут Gateway, Compose, Redis).
**План и статус:** [dashboard #70](https://github.com/PoyarkinES/otus_payment_system/issues/70).

## Как вести рассказ (15–20 минут)

| Блок | Время | Что сказать |
|---|---:|---|
| 1. Итог | 1–2 мин | Сервис Payments в общем стеке: переводы с идемпотентностью, холдами, аудитом и outbox; Gateway проксирует `/api/transfers` и отдаёт `/bff/transfers`; тесты на PostgreSQL и сквозной E2E через Gateway зелёные. |
| 2. Что вошло | 3 мин | Пройти по таблице ниже: машина состояний, идемпотентность, вызовы Wallets/Fraud/Identity, аудит+outbox одной транзакцией, BFF, маршрут, Compose, тесты. |
| 3. Демо | 3–5 мин | Сценарий из [demo-m3.ru.md](./demo-m3.ru.md): два пользователя → кошелёк → пополнение → перевод → `Completed` → балансы → история, затем аудит и outbox в БД. |
| 4. Что сработало | 3 мин | In-process полный стек за Gateway, фейковые `HttpMessageHandler`, одна транзакция `SaveChanges`, явный статус `Confirming`, Swagger-демо. |
| 5. Что кусало | 4 мин | Свой `JwksKeyStore` в Gateway (не Shared), маршрутизация TestServer по именам хостов, общая тестовая БД и последовательные коллекции, именованные `HttpClient` в DI Payments, локальный SDK. |
| 6. Риски M4 и следующий шаг | 2–3 мин | Нет публикатора outbox, контракт событий, доведение `Confirming`, кэш Redis, дублирование `JwksKeyStore`, заглушка Fraud. Дальше — RabbitMQ, Audit Service, Notifications. |

## Что вошло в M3

| Задача | Результат |
|---|---|
| #56 Аудит и BFF | Записи `TransferAudit` (событие, `FromStatus`→`ToStatus`, актор) и `Outbox` пишутся в одной транзакции с `Transfer` и `IdempotencyKey`; BFF `/bff/transfers`; тесты атомарности, включая реальную PostgreSQL |
| #57 Тесты и демо | `Payments.Infrastructure.Tests` (6 Postgres-тестов), `Payments.Host.IntegrationTests` (15 HTTP-тестов с реальной БД), 3 сквозных transfers E2E через Gateway с настоящими JWT Identity; сценарий в [demo-m3.ru.md](./demo-m3.ru.md) |
| #172 Gateway и Compose | Маршрут `/api/transfers` с JWT-аутентификацией, Payments и Redis в `docker-compose.yml`, проверка через Gateway |
| Payments | Domain/Application/Infrastructure/Host: состояния `Created → Held → Confirming → Completed/Failed`, идемпотентность по `Idempotency-Key`, холды Wallets, fraud-проверка с fallback-порогом, кэш eligibility в Redis, фоновый канал обработки |
| CI | Джоба `payments-integration-tests` (Postgres 17), расширенная `gateway-e2e-tests` (создаёт тестовые БД Identity/Payments), фильтр матрицы `Test (Payments)` |

**Проверка:** unit-тесты Payments (46), Postgres-тесты Payments (6), Host-интеграция Payments (15), Gateway integration (15, включая 3 transfers E2E) — зелёные. Сквозной сценарий проверяет регистрацию, кошелёк, пополнение, перевод, реплей ключа, балансы, историю через BFF и прокси, аудит/outbox в БД Payments.

## Демо

Пошаговый ручной сценарий через Swagger Gateway — [demo-m3.ru.md](./demo-m3.ru.md). Показывать: перевод 150 RUB (отправитель 500 → 350, получатель 0 → 150), повтор ключа без дубля, `Failed/WalletHoldRejected` на пустом кошельке, fraud-блок на сумме ≥ 900, затем цепочку в `TransferAudit` и записи в `Outbox` с пустым `PublishedAt`.

## Риски для M4 (зафиксированы)

| Риск | Что сделать в M4 |
|---|---|
| Outbox Payments копится неопубликованным (`PublishedAt IS NULL`) | Реализовать публикатор outbox и консьюмеры Audit/Notifications; выровнять формат payload и `RoutingKey` (`payment.transfer.*`) под топологию RabbitMQ |
| Перевод в статусе `Confirming` после исчерпания ретраев confirm не доводится автоматически до `Completed`/`Failed`: статус виден в API и БД, но требует сверки с Wallets | Добавить фоновый повтор подтверждения или сверку с Wallets, чтобы `Confirming` не оставался навсегда |
| Кэш eligibility в Redis без инвалидации по событиям | Определить TTL и инвалидацию при блокировке/удалении пользователя (события Identity или короткий TTL) |
| Дублирование `JwksKeyStore`: в Gateway свой класс, в Shared — общий | Свести к одной реализации в Shared, чтобы тесты и прод не расходились |
| Fraud — только `FraudStub` и фейки в тестах | Реализовать Fraud Service (M5), согласовать fallback-порог и контракт `POST /fraud/check` |
| Реальный RabbitMQ не покрыт автотестами | Ручной smoke на стенде ([demo-m4.ru.md](./demo-m4.ru.md)) и решение по интеграционному контейнеру брокера |
| Compose использует `payments:latest` из GHCR | После пуша ветки опубликовать образы, чтобы стенд поднимал новую версию Payments |

## Долги и правила

- Тестовые БД для Payments и Gateway E2E создаются отдельно (`otus_payments_test`, `otus_payments_api_test`, `otus_identity_api_test`); при росте числа классов стоит развести базы по коллекциям.
- Локальная сборка возможна на .NET SDK 11 с `global.json`-пакетом net10.0, main-путь — SDK 10.0.100.
- Правило M3: любой публичный сценарий перевода имеет тест в Payments Host-интеграции или Gateway E2E; outbox-запись всегда проверяется вместе с аудитом и переводом.
