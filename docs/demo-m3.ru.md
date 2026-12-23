# Демо-сценарий M3: переводы через Gateway (Swagger и чек-лист)

Сценарий проверяет перевод между двумя пользователями: регистрация → кошелёк → пополнение → перевод → статус `Completed` → балансы → история через BFF и прокси → записи аудита и outbox в БД. Ниже — как проверить руками через Swagger и что именно проверять.

## Что должно быть запущено

**Вариант 1 — локальный стенд (так проверялось 18.12.2026).** PostgreSQL (`otus-postgres` на 5433, `otus-payments-postgres` на 5434), Redis (6379) и пять процессов в `Development`:

- Identity — `http://localhost:5100`
- Wallets — `http://localhost:5200`
- Payments — `http://localhost:5301`
- FraudStub — `http://localhost:5300`
- Gateway — `http://localhost:8080`

Команды запуска Payments — в [Payments/README.md](../Payments/README.md), §15; остальные сервисы запускаются так же (`dotnet run` или собранный exe с `ASPNETCORE_ENVIRONMENT=Development`, строками подключения из `.env`, `Database__AutoMigrate=true`, `Jwt__JwksUri=http://localhost:5100/.well-known/jwks.json`, для Payments ещё `Services__Identity/Wallets/Fraud` на localhost и `Redis__ConnectionString=localhost:6379`).

**Вариант 2 — Docker Compose.** `docker compose -f docker-compose.yml up -d`; наружу опубликован только Gateway (`http://localhost:8080`). Чтобы демо отражало код M3, образ `payments:latest` в GHCR должен быть собран из ветки `feature/payments` (или Payments запущен локально).

Проверка готовности:

```powershell
Invoke-RestMethod http://localhost:8080/bff/health
(Invoke-RestMethod http://localhost:5100/health).status   # для локального стенда
```

## Важно про Swagger

| Swagger UI | Что в нём есть | Как использовать |
|---|---|---|
| `http://localhost:8080/swagger` | только BFF: `/bff/health`, `/bff/me`, `/bff/transfers`, `/bff/wallets` | **Authorize** токеном отправителя → `Execute` для `/bff/*` |
| `http://localhost:5301/swagger` | Payments: `POST /transfers`, `GET /transfers`, `GET /transfers/{id}`, `/health` | локальный стенд: **Authorize** токеном → `Execute` идёт в сам Payments (первый server — `localhost:5301`) |
| `http://localhost:5200/swagger` | Wallets: кошельки, пополнение, списание, холды, история | локальный стенд: **Authorize** → `Execute` |
| `http://localhost:5100/swagger` | Identity: регистрация, логин, профиль, пользователи | локальный стенд: регистрация и логин |

**Нюанс:** проксируемые Gateway маршруты `/api/identity/**`, `/api/wallets/**`, `/api/transfers/**` **не отображаются** в Swagger Gateway (его OpenAPI описывает только BFF). Поэтому через Swagger Gateway проверяются BFF-эндпоинты, а операции через Gateway (`/api/...`) — HTTP-запросами (раздел «Проверка через Gateway»). В Swagger сервисов на локальном стенде всё то же самое можно нажимать кнопкой `Execute`.

## Чек-лист для проверяющего

Отмечайте пункты по порядку. Ожидаемые ответы — из фактического прогона.

| # | Проверка | Ожидаемый результат |
|---|---|---|
| 1 | Swagger UI открывается на 5100, 5200, 5301, 8080; `swagger/v1/swagger.json` отдаёт 200 | Все страницы и спеки загружаются; в Gateway есть 4 `/bff/*` эндпоинта, в Payments — 3 (`/transfers`, `/transfers/{id}`, `/health`) |
| 2 | Регистрация двух пользователей (`POST /api/identity/auth/register`) и логин отправителя (`POST /api/identity/auth/login`) | `201` с `userId` у обоих; логин `200` с `accessToken` |
| 3 | В Gateway Swagger нажать **Authorize** токеном отправителя и выполнить `GET /bff/me` | `200`, `userId` и `email` совпадают с отправителем, `role="User"` |
| 4 | Создать RUB-кошелёк (`POST /api/wallets`) | `201`, `available=0`, `held=0`, `total=0` |
| 5 | Пополнить на 500 (`POST /api/wallets/{id}/deposit`, `Idempotency-Key` = GUID) | `200`, `available=500`, `held=0`, `total=500` |
| 6 | Создать перевод 150 RUB получателю (`POST /api/transfers`, `Idempotency-Key` = уникальная строка) | `202`, тело `{"transferId":"...","status":"Created"}` |
| 7 | Повторить тот же запрос с тем же `Idempotency-Key` | `202` с **тем же** `transferId`, дубль не создаётся |
| 8 | Тот же ключ, но сумма 120 | `409`, `code="IdempotencyKeyReused"`, перевод не создаётся |
| 9 | `GET /api/transfers/{transferId}` (подождать 1–3 секунды) | `status="Completed"`, `failureCode=null`, заполнены `sourceWalletId`, `holdId`, `completedAt` |
| 10 | Кошелёк отправителя `GET /api/wallets/{walletId}` | `available=350`, `held=0`, `total=350` |
| 11 | Войти получателем, `GET /api/wallets` под его токеном | Один RUB-кошелёк (создан автоматически), `available=150`, `held=0`, `total=150` |
| 12 | `GET /bff/transfers?limit=10` и `GET /api/transfers?limit=10` под токеном отправителя | Оба возвращают перевод `Completed` с суммой 150 RUB |
| 13 | `GET /bff/wallets?recentOperations=5` | Кошелёк 350 RUB, в `recentOperations` есть `TransferOut` на 150 и `TopUp` на 500; `totals` по RUB = 350 |
| 14 | Недостаточно средств: новый пользователь с пустым кошельком → перевод 100 RUB | `Failed`, `failureCode="WalletHoldRejected"`; на кошельке по-прежнему `0/0/0` |
| 15 | Fraud-блок: пополнить кошелёк до 1350 и перевести 900 RUB (FraudStub блокирует ≥ 900) | `Failed`, `failureCode="FraudBlocked"`; холд освобождён, баланс снова `1350/0/1350`, у получателя по-прежнему 150 |
| 16 | Перевод самому себе | `400`, `code="InvalidTransfer"` |
| 17 | Запросы без токена: `GET /api/transfers`, `POST /api/transfers`, `GET /bff/transfers` | Все `401` |
| 18 | Записи в БД Payments (SQL ниже) | У `Completed` цепочка `TransferCreated → TransferHeld → TransferCompleted`; у `WalletHoldRejected` — `TransferCreated → TransferFailed` без `TransferHeld`; у `FraudBlocked` — `TransferCreated → TransferHeld → TransferFailed`; в `Outbox` события `TransferCreated` + финальное, `RoutingKey` начинается с `payment.transfer.`, `PublishedAt` пустой |

## Проверка через Swagger локального стенда

1. **Identity** `http://localhost:5100/swagger`:
   - `POST /auth/register` → `{"email":"sender-m3@otus.test","password":"Password1!"}` → `201`.
   - Второй раз с `recipient-m3@otus.test` → `201` (запомнить `userId` получателя).
   - `POST /auth/login` отправителем → `200`, скопировать `accessToken`.
2. **Wallets** `http://localhost:5200/swagger`: **Authorize** токеном отправителя.
   - `POST /wallets` → `{"currency":"RUB"}` → `201`, запомнить `id`.
   - `POST /wallets/{id}/deposit`, заголовок `Idempotency-Key` = сгенерированный GUID, тело `{"amount":500}` → `200`, `available=500`.
3. **Payments** `http://localhost:5301/swagger`: **Authorize** тем же токеном.
   - `POST /transfers`, заголовок `Idempotency-Key` = `demo-m3-1`, тело `{"toUserId":"<userId получателя>","amount":150,"currency":"RUB"}` → `202`, запомнить `transferId`.
   - Повторить тот же запрос → тот же `transferId`; повторить с `amount=120` → `409 IdempotencyKeyReused`.
   - `GET /transfers/{transferId}` → `Completed`.
   - `GET /transfers?limit=10` → перевод в истории.
4. **Wallets** ещё раз: `GET /wallets/{id}` отправителя → `350/0/350`.
5. **Identity** → логин получателем → **Wallets** → **Authorize** токеном получателя → `GET /wallets` → автоматически созданный кошелёк с `available=150`.
6. **Gateway** `http://localhost:8080/swagger`: **Authorize** токеном отправителя.
   - `GET /bff/me`, `GET /bff/transfers?limit=10`, `GET /bff/wallets?recentOperations=5` → данные из пунктов 3–5.
   - Проксируемые `/api/transfers` и `/api/wallets` в этом Swagger не показываются — это проверяется командами ниже.

## Проверка через Gateway (HTTP)

```powershell
$gw = 'http://localhost:8080'
$pw = 'Password1!'
$senderEmail = "sender-$([guid]::NewGuid().ToString('N'))@otus.test"
$recipientEmail = "recipient-$([guid]::NewGuid().ToString('N'))@otus.test"

$sender = Invoke-RestMethod -Method Post -Uri "$gw/api/identity/auth/register" -ContentType 'application/json' -Body (@{ email = $senderEmail; password = $pw } | ConvertTo-Json)
$recipient = Invoke-RestMethod -Method Post -Uri "$gw/api/identity/auth/register" -ContentType 'application/json' -Body (@{ email = $recipientEmail; password = $pw } | ConvertTo-Json)
$login = Invoke-RestMethod -Method Post -Uri "$gw/api/identity/auth/login" -ContentType 'application/json' -Body (@{ email = $senderEmail; password = $pw } | ConvertTo-Json)
$auth = @{ Authorization = "Bearer $($login.accessToken)" }

Invoke-RestMethod "$gw/bff/me" -Headers $auth

$wallet = Invoke-RestMethod -Method Post -Uri "$gw/api/wallets" -Headers $auth -ContentType 'application/json' -Body '{"currency":"RUB"}'
$deposit = Invoke-RestMethod -Method Post -Uri "$gw/api/wallets/$($wallet.id)/deposit" -Headers ($auth + @{ 'Idempotency-Key' = [guid]::NewGuid().ToString() }) -ContentType 'application/json' -Body '{"amount":500}'

$transferKey = "demo-m3-$([guid]::NewGuid().ToString('N'))"
$transferBody = @{ toUserId = $recipient.userId; amount = 150; currency = 'RUB' } | ConvertTo-Json
$created = Invoke-RestMethod -Method Post -Uri "$gw/api/transfers" -Headers ($auth + @{ 'Idempotency-Key' = $transferKey }) -ContentType 'application/json' -Body $transferBody
Start-Sleep -Seconds 2
Invoke-RestMethod "$gw/api/transfers/$($created.transferId)" -Headers $auth
Invoke-RestMethod "$gw/api/wallets/$($wallet.id)" -Headers $auth
Invoke-RestMethod "$gw/bff/transfers?limit=10" -Headers $auth
Invoke-RestMethod "$gw/bff/wallets?recentOperations=5" -Headers $auth
```

Проверка `409` при повторе ключа с другой суммой: отправить `POST /api/transfers` с тем же `Idempotency-Key: $transferKey`, но `amount = 120` — вернётся `409` с `code = "IdempotencyKeyReused"` (в PowerShell `Invoke-RestMethod` бросит исключение — смотреть `$_.ErrorDetails.Message`).

## Негативные сценарии

- **Недостаточно средств:** зарегистрировать третьего пользователя, создать RUB-кошелёк без пополнения, отправить перевод на 100 RUB → `GET /api/transfers/{id}`: `Failed`, `failureCode="WalletHoldRejected"`, баланс `0/0/0`.
- **Fraud-блок:** отправителю пополнить кошелёк ещё на 1000 и отправить 900 RUB → `Failed`, `failureCode="FraudBlocked"`, холд освобождён, баланс вернулся, у получателя ничего не изменилось.
- **Перевод себе:** `toUserId` = собственный `userId` → `400`, `code="InvalidTransfer"`.
- **Без токена:** `GET /api/transfers`, `POST /api/transfers`, `GET /bff/transfers` → `401`.

## Проверка аудита и outbox в БД

```powershell
docker exec otus-payments-postgres psql -U postgres -d otus_payments -P pager=off -c 'SELECT "TransferId","EventType","FromStatus","ToStatus","FailureCode","ActorUserId" FROM "TransferAudit" ORDER BY "OccurredAt";'
docker exec otus-payments-postgres psql -U postgres -d otus_payments -P pager=off -c 'SELECT "EventType","RoutingKey","PublishedAt" FROM "Outbox" ORDER BY "OccurredAt";'
```

- `Completed`: `TransferCreated[Created]` → `TransferHeld[Held]` → `TransferCompleted[Completed]`.
- `WalletHoldRejected`: `TransferCreated[Created]` → `TransferFailed[Failed, WalletHoldRejected]` (без `TransferHeld`).
- `FraudBlocked`: `TransferCreated[Created]` → `TransferHeld[Held]` → `TransferFailed[Failed, FraudBlocked]`.
- `Outbox`: `TransferCreated` + `TransferCompleted`/`TransferFailed` на каждый перевод; после подтверждённой публикации RabbitMQ `PublishedAt` заполнен, при недоступности брокера строка остаётся pending.

## Повторный прогон

```powershell
docker exec otus-payments-postgres psql -U postgres -d otus_payments -c 'TRUNCATE "IdempotencyKeys","Outbox","Transfers","TransferAudit";'
```

Либо просто использовать новые email, новые ключи идемпотентности и уникальные суммы.

## Автоматическая проверка

Все перечисленные сценарии покрыты тестами: `Payments.Infrastructure.Tests` (6 Postgres-тестов), `Payments.Host.IntegrationTests` (15 HTTP-тестов), `Gateway.Host.IntegrationTests` (15 интеграционных, включая 3 сквозных transfers E2E через Gateway с настоящими JWT Identity). Запуск — в [Payments/README.md](../Payments/README.md) §14 и [testing-strategy.ru.md](./testing-strategy.ru.md).
