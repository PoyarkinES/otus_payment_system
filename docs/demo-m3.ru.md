# Демо-сценарий M3: переводы через Gateway

Сценарий показывает перевод между двумя пользователями через Gateway: регистрация → кошелёк → пополнение → перевод → статус `Completed` → балансы → история через BFF и прокси → записи аудита и outbox в БД. Всё делается руками через Swagger Gateway.

## Что должно быть запущено

- Docker-стек: `docker compose -f docker-compose.yml up -d` поднимает PostgreSQL, Redis, RabbitMQ, Identity, Wallets, Payments, Gateway, Fraud-заглушку и bootstrap-сервисы.
- Проверка: `docker compose -f docker-compose.yml ps -a` — сервисы `postgres`, `redis`, `rabbitmq`, `identity`, `wallets`, `payments`, `gateway`, `fraud` в статусе `healthy`/`running`, `wallets-db-bootstrap` и `payments-db-bootstrap` — `Exited (0)`.
- Важно: в compose используются готовые GHCR-образы. Чтобы демо отражало код M3, образ `payments` должен быть собран из ветки `feature/payments` (или Payments запущен локально на порту 5301 по инструкции из [Payments/README.md](../Payments/README.md), §15).
- Открыт `http://localhost:8080/swagger` (Swagger Gateway; открывать строго по `localhost:8080`).

## Подготовка: два пользователя

1. Зарегистрировать отправителя: `POST /api/identity/auth/register`, тело `{"email":"sender-m3@otus.test","password":"Password1!"}` → `201` с `userId` (запомнить).
2. Зарегистрировать получателя: тот же запрос с `recipient-m3@otus.test` → `201` с `userId` (запомнить).
3. Войти отправителем: `POST /api/identity/auth/login`, тело `{"email":"sender-m3@otus.test","password":"Password1!"}` → `200`, скопировать `accessToken`.
4. Нажать **Authorize** в Swagger Gateway и вставить `accessToken`.

## Основной сценарий

1. **Кошелёк:** `POST /api/wallets`, тело `{"currency":"RUB"}` → `201`, запомнить `id` кошелька.
2. **Пополнение:** `POST /api/wallets/{walletId}/deposit`, заголовок `Idempotency-Key` = любой UUID (например `11111111-1111-1111-1111-111111111111`), тело `{"amount":500}` → `200`, `available=500`.
3. **Перевод:** `POST /api/transfers`, заголовок `Idempotency-Key` = уникальная строка (например `demo-m3-<uuid>`), тело `{"toUserId":"<userId получателя>","amount":150,"currency":"RUB"}` → `202`, в ответе `transferId` и `status="Created"`. Запомнить `transferId`.
4. **Повтор ключа:** отправить тот же запрос с тем же `Idempotency-Key` → `202` с тем же `transferId` (дубль не создаётся). Тот же ключ с другой суммой → `409`.
5. **Статус:** `GET /api/transfers/{transferId}` → дождаться `status="Completed"` (обычно почти сразу), `failureCode=null`, `completedAt` заполнен.
6. **Баланс отправителя:** `GET /api/wallets/{walletId}` → `available=350`, `held=0`, `total=350`.
7. **Баланс получателя:** выйти из-под токена отправителя (Authorize → Logout + очистить токен), войти получателем (`POST /api/identity/auth/login`), новый `accessToken`, `GET /api/wallets` → один RUB-кошелёк с `available=150`.
8. **История отправителем:** снова войти отправителем и открыть:
   - `GET /bff/transfers?limit=10` — тот же перевод со статусом `Completed`;
   - `GET /api/transfers?limit=10` — то же самое напрямую через YARP-маршрут Payments.
9. **Сводка BFF:** `GET /bff/wallets?recentOperations=5` → кошелёк 350 RUB и итог `RUB total=350`.

## Негативные сценарии

- **Недостаточно средств:** зарегистрировать третьего пользователя, войти им, создать RUB-кошелёк без пополнения и отправить перевод на 100 RUB. В `GET /api/transfers/{transferId}` статус сменится на `Failed`, `failureCode="WalletHoldRejected"`. Баланс останется `available=0`, `held=0`.
- **Fraud-блок:** у отправителя пополнить кошелёк ещё на 1000 RUB и отправить перевод на 900 RUB (заглушка `fraud` блокирует суммы ≥ 900). Ожидаемо `Failed` с `failureCode="FraudBlocked"`; холд освобождён, баланс вернулся к прежнему.
- **Без токена:** выйти из Authorize и вызвать `GET /api/transfers` или `GET /bff/transfers` → `401`.

## Проверка аудита и outbox в БД

```powershell
docker exec otus-payments-postgres psql -U postgres -d otus_payments -c 'SELECT "TransferId","EventType","FromStatus","ToStatus","FailureCode" FROM "TransferAudit" ORDER BY "OccurredAt";'
docker exec otus-payments-postgres psql -U postgres -d otus_payments -c 'SELECT "EventType","RoutingKey","PublishedAt" FROM "Outbox" ORDER BY "OccurredAt";'
```

- Для успешного перевода цепочка аудита: `TransferCreated[Created]` → `TransferHeld[Held]` → `TransferCompleted[Completed]`.
- Для перевода с недостатком средств: `TransferCreated` → `TransferFailed[WalletHoldRejected]` без `TransferHeld`.
- Для fraud-блока: `TransferCreated` → `TransferHeld` → `TransferFailed[FraudBlocked]`.
- В `Outbox` — событие создания и финальное событие (`TransferCompleted`/`TransferFailed`), `RoutingKey` начинается с `payment.transfer.`. Публикатора outbox в Payments ещё нет, поэтому `PublishedAt` пустой — это ожидаемо до M4.

## Повторный прогон

Перед повторным прогоном очистить данные Payments:

```powershell
docker exec otus-payments-postgres psql -U postgres -d otus_payments -c 'TRUNCATE "IdempotencyKeys","Outbox","Transfers","TransferAudit";'
```

Либо использовать новые email-адреса, новые `Idempotency-Key` и новые суммы — тесты и демо не зависят от порядка запуска.
