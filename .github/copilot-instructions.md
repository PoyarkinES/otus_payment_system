# Copilot Instructions

## Project Guidelines
- User prefers creating a separate Git branch for each task/issue.
- User prefers issue/documentation text in Russian or bilingual Russian+English versions.

## Откуда брать факты о проекте

- Точка входа — `docs/project-guide.ru.md`: карта сервисов, куда класть код, зависимости, конфигурация, процесс. Перед ADR, планом или issue читать релевантные разделы, а не писать по памяти.
- Порядок источников истины (из §0 путеводителя): код и EF-миграции → `db-schema.ru.md` → `architecture.ru.md` → `auth-requirements.ru.md` → issue → путеводитель.
- Факты о сборке и зависимостях (проект или NuGet, версия пакета, feed, релизный процесс) не выводить из namespace — проверять по `.csproj`, `NuGet.config`, workflow и §2.2 путеводителя.

## Shared is a NuGet package (не проект)

- `Shared/src/...` собирается в пакеты `Otus.PaymentSystem.SharedKernel` и `Otus.PaymentSystem.AspNetCore` и публикуется в GitHub Packages; сервисы подключают их через `PackageReference` с фиксированной версией.
- Любое изменение публичного типа в `Shared` — это релиз: версия в `Shared/Directory.Build.props`, тег `shared-vX.Y.Z`, публикация workflow, затем `./scripts/bump-shared.ps1 -Version X.Y.Z` и PR потребителей. Порядок обязателен: bump до публикации ломает restore.
- Нельзя писать в ADR/плане/issue «добавить тип в SharedKernel» без этих шагов: сборка `Shared.sln` новый тип в сервисах не делает видимым. Детали — `docs/shared-nuget.ru.md`.
