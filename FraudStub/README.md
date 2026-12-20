# FraudStub — заглушка сервиса Fraud

Минимальный HTTP-сервис для локального стенда и демо-стека (`docker-compose.yml`, сервис `fraud`).
Настоящий Fraud (папка `Fraud/`) ещё не реализован, а Payments уже вызывает его контракт.

| Метод | Путь | Ответ |
|---|---|---|
| `POST` | `/fraud/check` | `amount >= 900` → `{"decision":"Block"}`, иначе `{"decision":"Approve"}` |
| `GET` | `/fraud/settings` | `{"fallbackThreshold":900}` — порог для fallback-режима Payments |
| `GET` | `/health` | `{"status":"ok"}` |

Запуск локально:

```bash
dotnet run --project FraudStub --urls http://localhost:5300
```

Образ: `ghcr.io/poyarkines/otus-payment-system-fraud-stub:latest`
(публикуется workflow `.github/workflows/publish-images.yml`).
