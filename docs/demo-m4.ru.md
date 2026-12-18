# Event smoke: Wallets → RabbitMQ (только стенд)

Сценарий проверяет, что события Wallets доходят до брокера и не теряются при его недоступности. **На машине разработчика RabbitMQ не нужен:** локально проверяются контракт сообщения и цикл `Outbox` через фейковый publisher (см. [testing-strategy.ru.md](./testing-strategy.ru.md), «Пробелы», пункт 8). Настоящий транспорт проверяется один раз на стенде по этому документу и фиксируется в issue #163.

## Что должно быть запущено

- Стенд поднят из `docker-compose.yml`: `postgres`, `identity`, `wallets`, `gateway`, `rabbitmq` — `healthy`.
- `wallets` получает `RabbitMq__Enabled=true` и адрес брокера через env (по умолчанию в `appsettings.json` публикация выключена).
- Management UI слушает только `127.0.0.1:15672` на Docker-хосте. Для удалённого стенда откройте SSH-туннель `ssh -L 15672:127.0.0.1:15672 <user>@<стенд>` и зайдите на `http://localhost:15672`; не публикуйте UI напрямую в интернет.

Предупреждение по definitions: `docker/rabbitmq/definitions.json` применяется только к **пустому** volume `rabbitmq-data`. Если стенд уже разворачивался с брокером, примени вручную:

```bash
docker compose exec rabbitmq rabbitmqctl import_definitions /etc/rabbitmq/definitions.json
```

## 1. Топология

```bash
docker compose exec rabbitmq rabbitmqctl list_exchanges name type durable
docker compose exec rabbitmq rabbitmqctl list_queues name messages consumers arguments
docker compose exec rabbitmq rabbitmqctl list_bindings source_name destination_name routing_key
```

Ожидается: exchange `otus.wallets` (`topic`, durable), очередь `otus.wallets.demo-smoke` с `x-message-ttl = 86400000`, `x-max-length = 10000`, `x-overflow = reject-publish`, binding `wallet.#`.

## 2. Событие доходит до очереди

- В UI: вход демо-админом, «Кошельки» → создать кошелёк → «Пополнить» на `100`.
- В очереди `otus.wallets.demo-smoke` должно появиться два сообщения: `wallet.created` и `wallet.balance.deposited`.

Сверить `MessageId` сообщения с записью в `Outbox`:

```bash
docker compose exec postgres psql -U "$POSTGRES_USER" -d otus_wallets \
  -c 'select "Id", "EventType", "EventName", "CorrelationId", "PublishedAt" from "Outbox" order by "OccurredAt" desc limit 5;'
```

`Id` в таблице совпадает с `MessageId` в UI, `EventType` — с routing key, `PublishedAt` заполнен.

## 3. Брокер недоступен

```bash
docker compose stop rabbitmq
```

Повторить пополнение в UI: операция проходит успешно, а в `Outbox` появляется строка с `PublishedAt IS NULL`.

```bash
docker compose start rabbitmq
```

После старта строка публикуется (`PublishedAt` заполняется), сообщение появляется в очереди с тем же `MessageId`.

## 4. Ограничения demo-очереди

- `x-message-ttl` — 24 часа: сообщение старше суток удаляется. Перед повторным прогоном на следующий день очередь может быть пустой — это нормально.
- `x-overflow = reject-publish`: при 10 000 сообщений публикация отклоняется брокером, строка остаётся неопубликованной. Для повторного прогона очистить очередь:

```bash
docker compose exec rabbitmq rabbitmqctl purge_queue otus.wallets.demo-smoke
```

## Результат

Записать в issue #163: дата, кто прогонял, на каком стенде, что подтверждено (топология, `MessageId` = `Id`, `PublishedAt` при остановленном и запущенном брокере), и версию RabbitMQ из `docker compose exec rabbitmq rabbitmqctl status`.
