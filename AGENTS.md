# onec-debug-adapter

Адаптер на C# (.NET 10 LTS) связывает VS Code по Debug Adapter Protocol (DAP) с HTTP-сервером отладки «1С:Предприятие». В VS Code его использует расширение [1C Platform Tools](https://github.com/yellow-hammer/vscode-1c-platform-tools) (1CPT). Проверяй работу и с исходниками конфигуратора, и с расширениями 1С.

## Архитектура

- В `Program.cs` хост регистрирует зависимости. По умолчанию `ConsoleDebugAdapterService` работает через stdio. Для отладки адаптера `--debug true` включает `TcpDebugAdapterService`. В режиме `persistent` у каждой сессии свой набор сервисов.
- В `Services/` запросы DAP обрабатывает `V8DebugAdapter`. За предметы отладки и остановки отвечают `DebugTargetsManager` и `StoppingManager`.
- В `DebugProtocol/` проверяй `DebugAdapterExtender`, запросы `AttachDebugTargetRequest`, `DebugTargetsRequest`, `SetAutoAttachTargetTypesRequest` и событие `DebugTargetsUpdatedEvent`.
- За обмен с 1С в `DebugServer/` отвечают `DebugServerClient` и `DebugServerListener`. Сериализацию смотри в `RequestSerializer.cs`, сообщения в `Messages.cs`.
- В `V8/` процессы обслуживают `DebuggeeProcess` и `DebugServerProcess`, метаданные читает `MetadataProvider`. Вспомогательные методы для строк, словарей и протокола находятся в `Extensions/`.

## Контракт с 1CPT

- Параметры сессии передавай по DAP в `launch` или `attach`. Их читает `DebugConfiguration` через `IDebugConfiguration`. Сверяй `rootProject`, `debugServerHost`, `debugServerPort`, массив путей `extensions` и `autoAttachTypes`. Для `launch` проверь также `platformPath` и `platformVersion`. Аргументы командной строки `debug`, `port` и `persistent` настраивают сам хост.
- При изменении запросов, событий или параметров проверь оба сценария в 1CPT и обнови [документацию](README.md). Параллельные варианты поведения и чтение устаревших параметров допустимы только по явному запросу и с версионированием контракта. Миграция нужна, когда клиент вынужден остаться на старой версии, например с уже выпущенным VSIX.
- Комментарии и сообщения пользователю пиши по-русски. Для коммитов используй [Conventional Commits](https://www.conventionalcommits.org/ru/v1.0.0/), при необходимости с описанием на русском.

## Проверка

Выполни `dotnet test onec-debug-adapter.sln -c Release`. Для [локальной сборки и запуска](README.md#сборка-и-запуск-локально) нужен .NET 10 SDK. Проверь обмен по stdio и завершение сессии после `disconnect`.

- Для ошибки выбора исходников воспроизведи запуск из реального проекта 1CPT. Сверь настройки проекта, фактические параметры `launch` или `attach` и файл, открытый на останове. Список путей, переданный в метод вручную, сам по себе не подтверждает ошибку клиента.
- При правке DAP сопоставь запрос клиента, ответ адаптера и поведение в сеансе 1С. Если меняешь `variables`, проверь чтение с диапазоном и без него, индексы и раскрытие вложенных значений. После просмотра переменных выполни шаг и продолжи отладку. Сверь поведение с [ResumedThreadTests](tests/OnecDebugAdapter.Tests/ResumedThreadTests.cs). После продолжения не запрашивай значения у сервера, а отказ для всё ещё остановленного потока оставь видимым.
- Обезличенный обмен для повторения сохрани файлами в `tests/OnecDebugAdapter.Tests/fixtures/`. При объединении тестов сохрани отдельные проверки запуска и подключения. В отчёте различай проверку протокола на фикстуре и отладку на платформе.

При изменении упаковки сверь [Release](.github/workflows/release.yml) с [загрузчиком 1CPT](https://github.com/yellow-hammer/vscode-1c-platform-tools/blob/main/src/features/debug/onecDebugAdapterBootstrap.ts). Для тега `vX.Y.Z` в архиве `onec-debug-adapter-vX.Y.Z.zip` ожидаются `onec-debug-adapter/OnecDebugAdapter.dll` и зависимости. При запуске отладки 1CPT загружает адаптер из GitHub Releases в хранилище расширения. Сначала ищет сборку для своей платформы, затем универсальный архив. В VSIX адаптер не входит.
