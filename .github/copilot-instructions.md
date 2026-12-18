# Copilot Instructions

## Project Guidelines
- User prefers creating a separate Git branch for each task/issue.
- User prefers issue/documentation text in Russian or bilingual Russian+English versions.

## Shared is a NuGet package (не проект)

- `Shared/src/...` собирается в пакеты `Otus.PaymentSystem.SharedKernel`, `Otus.PaymentSystem.AspNetCore` и `Otus.PaymentSystem.Messaging.RabbitMq` и публикуется в GitHub Packages; сервисы подключают их через `PackageReference` с фиксированной версией.
- Любое изменение публичного типа в `Shared` — это релиз: версия в `Shared/Directory.Build.props`, тег `shared-vX.Y.Z`, публикация workflow, затем `./scripts/bump-shared.ps1 -Version X.Y.Z` и PR потребителей. Порядок обязателен: bump до публикации ломает restore.
- Нельзя писать в ADR/плане/issue «добавить тип в SharedKernel» без этих шагов: сборка `Shared.sln` новый тип в сервисах не делает видимым. Детали — `docs/shared-nuget.ru.md`.
