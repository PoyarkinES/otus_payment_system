# Event smoke: Wallets и Payments → RabbitMQ (только стенд)

Сценарий проверяет, что события Wallets и Payments доходят до брокера и не теряются при его недоступности. **На машине разработчика RabbitMQ не нужен:** локально проверяются контракт сообщения и цикл `Outbox` через фейковые publisher/store (см. [testing-strategy.ru.md](./testing-strategy.ru.md)). Настоящий транспорт проверяется один раз на стенде по этому документу и фиксируется в issue #58/#163.

## Что должно быть запущено

- Стенд поднят из `docker-compose.yml`: `postgres`, `identity`, `wallets`, `payments`, `gateway`, `rabbitmq` — `healthy`.
- `wallets` и `payments` получают `RabbitMq__Enabled=true` и адрес брокера через env (по умолчанию в appsettings публикация выключена).
- AMQP слушает на `0.0.0.0:5672`, Management UI — на `0.0.0.0:15672`. Используйте только стендовую сеть/Firewall и надёжные учётные данные RabbitMQ; не используйте guest-пароль вне локального стенда.

Предупреждение по definitions: `docker/rabbitmq/definitions.json` применяется только к **пустому** volume `rabbitmq-data`. Если стенд уже разворачивался с брокером, примени вручную:

```bash
docker compose exec rabbitmq rabbitmqctl import_definitions /etc/rabbitmq/definitions.json
```

Для проверки UI откройте `http://<host>:15672`; для внешнего AMQP-клиента используйте порт `5672`.

## 1. Топология

```bash
docker compose exec rabbitmq rabbitmqctl list_exchanges name type durable
docker compose exec rabbitmq rabbitmqctl list_queues name messages consumers arguments
docker compose exec rabbitmq rabbitmqctl list_bindings source_name destination_name routing_key
```

Ожидается: exchanges `otus.wallets` и `otus.payments` (`topic`, durable), queues `otus.wallets.demo-smoke` и `otus.payments.demo-smoke` с `x-message-ttl = 86400000`, `x-max-length = 10000`, `x-overflow = reject-publish`, bindings `wallet.#` и `payment.transfer.created` соответственно.

## 2. Событие доходит до очереди

- В UI: вход демо-админом, «Кошельки» → создать кошелёк → «Пополнить» на `100`.
- В очереди `otus.wallets.demo-smoke` должно появиться два сообщения: `wallet.created` и `wallet.balance.deposited`.

Сверить `MessageId` сообщения с записью в `Outbox`:

```bash
docker compose exec postgres psql -U "$POSTGRES_USER" -d otus_wallets \
  -c 'select "Id", "EventType", "EventName", "CorrelationId", "PublishedAt" from "Outbox" order by "OccurredAt" desc limit 5;'
```

`Id` в таблице совпадает с `MessageId` в UI, `EventType` — с routing key, `PublishedAt` заполнен.

### 2.1 Событие Payments доходит до очереди

- Выполнить успешный перевод через Gateway/API.
- В очереди `otus.payments.demo-smoke` должно появиться сообщение `payment.transfer.created` с AMQP property `MessageId`.
- Сопоставить `MessageId` с записью Payments `Outbox` в общем demo PostgreSQL:

```bash
docker compose exec postgres psql -U "$POSTGRES_USER" -d otus_payments -P pager=off \
  -c 'select "Id", "EventType", "RoutingKey", "PublishedAt" from "Outbox" order by "OccurredAt" desc limit 5;'
```

Подтверждается: `Id = MessageId`, routing key = `payment.transfer.created`, payload содержит тот же `eventId` и fields `TransferCreated`, `PublishedAt` заполнен.

## 3. Брокер недоступен

```bash
docker compose stop rabbitmq
```

Повторить пополнение в UI: операция проходит успешно, а в `Outbox` появляется строка с `PublishedAt IS NULL`.

```bash
docker compose start rabbitmq
```

После старта строка публикуется (`PublishedAt` заполняется), сообщение появляется в очереди с тем же `MessageId`.

Для Payments повторить с переводом: при остановленном RabbitMQ оба outbox-события остаются pending, после восстановления брокера `TransferCreated` публикуется в `otus.payments`, а `MessageId` совпадает с `Outbox.Id`.

## 4. Ограничения demo-очереди

- `x-message-ttl` — 24 часа: сообщение старше суток удаляется. Перед повторным прогоном на следующий день очередь может быть пустой — это нормально.
- `x-overflow = reject-publish`: при 10 000 сообщений публикация отклоняется брокером, строка остаётся неопубликованной. Для повторного прогона очистить очередь:

```bash
docker compose exec rabbitmq rabbitmqctl purge_queue otus.wallets.demo-smoke
```

## Результат

Записать в issue #58 и issue #163: дата, кто прогонял, на каком стенде, что подтверждено (топология, `MessageId` = `Id`, `PublishedAt` при остановленном и запущенном брокере), и версию RabbitMQ из `docker compose exec rabbitmq rabbitmqctl status`.

Проведённый 23.12.2026 smoke подтвердил: перевод завершился `Completed`, `TransferCreated` получил `PublishedAt` после восстановления RabbitMQ, `MessageId` в queue был равен `Outbox.Id`, а `otus.payments.demo-smoke` показала 1 готовое сообщение.
