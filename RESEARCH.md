# TunnelTree — исследовательский журнал

## Правила измерений

Для каждого опыта указываем дату, коммит, ОС, архитектуру, версии SDK/пакетов, конфигурацию сборки, команду, условия и измеренный результат. Отдельно указываем проверку по исходникам, фактический запуск и предположения.

Сравниваем Release-сборки на одной машине и по одной методике: размер всей папки публикации, время появления готового окна (несколько холодных/повторных запусков), Working Set и Private Bytes процесса после одинакового периода простоя. Измерение из Main не включает запуск CLR до Main; для полного времени нужен внешний измеритель.

## R001 — исходное приложение

- Дата: 2026-12-22.
- Базовый коммит: `59f463865152cd015fe6cc1dfa98c8beb20de634`.
- Windows x64, .NET SDK 10.0.405, целевая платформа `net10.0`.
- Avalonia 12.2.2, CommunityToolkit.Mvvm 8.4.2 (проверено по csproj).
- Результат: стандартное окно Avalonia запущено пользователем; скриншот подтверждает запуск.
- Измерения времени/памяти/размера пока не проводились.

### Исходный жизненный цикл по коду

1. Windows запускает EXE, среда .NET готовит управляемое выполнение.
2. `Program.Main` вызывает `BuildAvaloniaApp().StartWithClassicDesktopLifetime(args)`.
3. `App.Initialize` загружает XAML.
4. `App.OnFrameworkInitializationCompleted` назначает `MainWindow` с `MainViewModel` как DataContext.
5. Avalonia показывает окно и обрабатывает события UI.

Файлы: `Program.cs`, `App.axaml.cs`, `ViewModels/MainViewModel.cs`, `Views/MainWindow.axaml` внутри `src/TunnelTree.App`.

## R002 — инструментирование запуска

- Дата: 2026-12-22.
- Реализация: `Diagnostics/StartupTrace.cs`, отметки в `Program.cs` и `App.axaml.cs`, внешний скрипт `scripts/Measure-Startup.ps1`.
- Диагностика включается только переменной окружения `TUNNELTREE_STARTUP_TRACE`, указывающей путь к JSON-отчёту.
- `Stopwatch` фиксирует этапы с момента входа в Main. Событие `Opened` обозначает открытие окна, а не гарантированное отображение первого кадра. Запись отчёта после последней отметки не блокирует UI.
- Внешний скрипт использует время старта процесса из ОС и момент входа в Main (разность настенных часов, приблизительно), а также монотонное время от Main до Opened. Интервал до Main включает загрузку приложения, CLR и JIT Main, а не исключительно CLR.
- `LaunchToReportMs` дополнительно включает запуск процесса, запись файла и задержку опроса. Не смешивать с `ProcessToOpenedMs`.
- Измерение памяти: Working Set и Private Bytes процесса после 3 секунд простоя по умолчанию. Повторные запуски не являются контролируемыми холодными запусками.
- Скрипт не закрывает другие экземпляры приложения и не принудительно убивает собственный процесс при невозможности штатного закрытия. Отчёты сохраняет вне Git, в TEMP.

### Запуск

```powershell
dotnet build -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Measure-Startup.ps1 -Runs 5
```

Можно передать путь к другой публикации через `-Executable`, но пока измеряем исходный Release.

Результат: код инструментария подготовлен, сборка/запуск ожидают проверки на Windows (в рабочей среде агента нет dotnet и PowerShell). Фактических измерений пока нет.

Не добавлять Splash Screen, пока не измерен исходный запуск. При необходимости сравнить окно Avalonia с нативным launcher и исследовать Native AOT.

## R003 — план сравнения публикации

| Вариант | Размер папки | Запуск | Working Set / Private Bytes | Совместимость |
| --- | --- | --- | --- | --- |
| Framework-dependent | — | — | — | — |
| Self-contained | — | — | — | — |
| Single-file | — | — | — | — |
| ReadyToRun | — | — | — | — |
| Native AOT | — | — | — | — |

Примечание: Single-file может быть framework-dependent или self-contained; ReadyToRun — дополнительная опция. Сравнивать явно заданные комбинации. Текущий шаблон содержит отражательный ViewLocator с предупреждением о trimming, поэтому совместимость Native AOT необходимо проверить отдельно.

## R004 — сетевое ядро (предварительные сведения, не проверены запуском)

- sing-box поддерживает TUN, DNS, правила, несколько выходов и механизм `detour`. Возможности конкретных комбинаций протоколов зависят от версии/сборки; проверяем экспериментально.
- В исходниках sing-box 1.14.10 имеются команды статуса OpenConnect и OpenVPN через родной API; Clash API также предоставляет данные трафика и соединений.
- Наличие выхода в конфигурации не доказывает, что туннель работает. Состояние сессии отделяем от проверки доступности через конкретный выход.
- Проверяем первую сеть через локальные SOCKS-порты без системного прокси/TUN. Не используем реальные секреты в тестовых фикстурах.

Официальные источники:
- https://docs.avaloniaui.net/
- https://learn.microsoft.com/dotnet/
- https://sing-box.sagernet.org/
- https://github.com/SagerNet/sing-box


## R005 — подготовка официального sing-box и JSON Schema

- Дата: 2026-12-22.
- Подготовлен `scripts/Setup-SingBox.ps1` для Windows PowerShell 5.1+; скачивание официального ZIP Windows amd64 1.14.10 с GitHub Releases. SHA-256 ZIP закреплён по манифесту Scoop, фактическое скачивание/сверка ещё не проверены.
- По умолчанию архив и распакованное ядро сохраняются в `artifacts/sing-box/` (уже исключено из Git). Параметр `-Root` позволяет выбрать другой каталог.
- Скрипт проверяет контрольную сумму ZIP, распаковывает его, вызывает `sing-box version` и `sing-box schema -o ...` с проверками кода завершения; выводит путь, размер и SHA-256 полученной схемы.
- Скрипт не запускает VPN, не изменяет системный прокси, маршруты и DNS; административные права для этих команд не нужны.
- Схема создаётся локально из конкретной сборки; не считаем список протоколов подтверждённым, пока не изучены вывод version и сама схема.

### Запуск

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Setup-SingBox.ps1
```

По желанию указать `-Root D:\SDK\TunnelTree\sing-box`. В каталог ядра не помещать реальные пользовательские конфиги: скрипт повторно распаковывает проверенный архив.

Источники:
- https://github.com/SagerNet/sing-box/releases/tag/v1.14.10
- https://github.com/ScoopInstaller/Main/blob/master/bucket/sing-box.json
- https://sing-box.sagernet.org/configuration/schema/

Результат: скрипт добавлен и просмотрен, фактический запуск ожидается на Windows. В среде агента PowerShell и .NET SDK отсутствуют. Пункты TODO о фактической загрузке и исследовании схемы не отмечены выполненными.

### Проверка на Windows и исправление

- Пользователь запустил скрипт из `D:\Studio\TunnelTree`. При вычислении значения `-Root` в `param` переменная `$PSScriptRoot` оказалась пустой, и `Join-Path` завершился ошибкой до скачивания.
- Исправлено: значение пути по умолчанию вычисляется в теле скрипта; предусмотрен резервный путь через `$MyInvocation.MyCommand.Path` или явный `-Root`.
- Исправленный вариант ожидает повторной проверки на Windows. Загрузка и генерация схемы пока не подтверждены.

## R006 — базовая схема и обновление из процесса

- Дата: 2026-12-22.
- Пользователь подтвердил создание схемы и передал файл. Добавлен без изменений в `src/TunnelTree.App/Schemas/sing-box.schema.json` как базовая схема (предполагаемая версия ядра — закреплённая 1.14.10; отдельный вывод `sing-box version` и build tags пока не приложен).
- Размер 436910 байт, SHA-256 `b031f7fa9cebae6f37ec1388fd08c294267fc5382af654dc22dfb2a33056fecf`, Git blob `31ac0141bd8ad524af3c0747d04888f3b35fbea9`. Blob в GitHub совпадает с исходным файлом.
- Draft 2020-12; 14 корневых свойств, 91 определение в `$defs`, 737 `$ref` (все локальные), 24 `oneOf`, 498 `anyOf`, 4 `allOf`. Максимальная глубина JSON — 17 уровней.
- Endpoints: openconnect, openvpn-client, openvpn-server, tailscale, wireguard. Конкретные варианты inbound/outbound задаются в `$defs.Inbound.oneOf` и `$defs.Outbound.oneOf`; например, Snell содержит вложенный `oneOf` по версии. Проверять рекурсивно.
- Схема не содержит ключей `description` и `title`. Имена и подсказки, порядок, маскирование чувствительных полей и UI-редакторы нужны в отдельном каталоге метаданных. `required` у WireGuard/OpenConnect содержит только type; это не доказывает, что практически необходимы только эти поля.
- Есть 166 расширений `x-tag-reference` (outbound/inbound, DNS server, rule set, network namespace и др.). Использовать для динамического выбора существующих тегов; проверка целостности требуется отдельно.
- Базовый JSON включён в сборку как EmbeddedResource с именем `TunnelTree.SingBox.Schema.json`; доступен без установленного sing-box для редактора. Не является доказательством поддержки протоколов текущим EXE.
- Добавлен `Services/SingBoxSchemaProvider.cs` (стандартные System.Text.Json, Process, SHA256). `LoadBundled()` читает базовый ресурс; `LoadForEngineAsync()` использует кэш, привязанный к SHA-256 конкретного EXE, или вызывает `sing-box schema -o <temporary>` с ограничением времени/отменой. Проверяет базовую структуру и диалект JSON перед заменой кэша, не запускает VPN. Принудительное обновление — `forceRefresh: true`. Ошибки не скрываются подменой базовой схемой. Dispose результата — ответственность вызывающего.
- Проверены JSON файла и идентичность Git blob. C#-слой просмотрен, фактическая сборка/запуск ещё не проверены (в окружении агента dotnet отсутствует); подключение провайдера к GUI и тесты остаются следующими задачами.

## R007 — локализация и UI-метаданные

- Дата: 2026-12-22.
- Использована базовая схема R006, SHA-256 `b031f7fa9cebae6f37ec1388fd08c294267fc5382af654dc22dfb2a33056fecf`; схема не изменялась.
- Созданы начальные каталоги `Localization/ru-RU.json` и `en-US.json`: 590/590 общих названий, 44/44 названия вариантов протоколов по секциям (5 endpoints, 19 inbounds, 20 outbounds), по 12 контекстных уточнений и 12 общих описаний. Первичные русские названия сгенерированы агентом; английские — из идентификаторов с нормализацией известных терминов. Систематическая семантическая проверка всей терминологии по документации ещё не выполнялась.
- `Metadata/sing-box.ui.json` задаёт группы, порядок и подсказки редакторов; признак sensitive не заменяет проверку схемы и безопасный вывод/хранение данных. Данные не содержат пользовательских VPN-конфигураций.
- `SchemaPresentationCatalog` — загрузчик встроенных каталогов и поатрибутное разрешение: локальный контекст → локальное общее → английский контекст → английское общее → имя из схемы. Контекстный путь без индексов схемы, например `peers[].address`. Дополнительный файл метаданных не изменяет настройки ядра.
- `docs/SCHEMA-LOCALIZATION-AGENT.md` — протокол агента: инвентаризация, добавление новых переводов без перезаписи прежних, сверка с документацией релевантной версии, проверка и журнал результатов; ссылка из корневого AGENTS.md.
- `scripts/schema-localization.py` — Python 3.9+ (только разработка). Инвентаризирует исходную схему, находит логические пути в протоколах с локальными ссылками и композициями; выдаёт машиночитаемый отчёт о недостающих/устаревших ключах; проверяет структуры обоих каталогов и UI-метаданных. Устаревшие записи не удаляются автоматически, описания необязательны.

### Фактические проверки (Python)

```text
ru-RU: 590/590 common titles; 0 missing protocol titles; 0 stale entries
en-US: 590/590 common titles; 0 missing protocol titles; 0 stale entries
Fields: 590; descriptions: 12; missing protocol paths: 0
Synthetic new field: detected (exit 1)
Duplicate key: rejected (exit 2)
Stale key: retained and reported (exit 0)
```

Команды: `python scripts/schema-localization.py check --locale ru-RU --require-complete`, аналогичная en-US, `report --locale ru-RU` и синтетические копии входных JSON. JSON успешно прочитан оригинальным парсером, покрытие проверено без обращения к сети. Проверка не гарантирует качество терминологии.

C#-сборка и подключение к GUI ещё не проверены (нет dotnet в окружении агента); следующий шаг — `dotnet build` на Windows и интеграция с инспектором.

## R008 — первый SchemaPropertyGrid и тестовое окно

- Дата: 2026-12-22.
- Сохранено пользовательское меню File/Edit/Help. Добавлен Tools → Schema Inspector, одно немодальное окно с владельцем; открытие — действие представления MainWindow.
- `SchemaEditorModel` — проекция оригинальной схемы через properties/items, локальные `$ref` и вложенные oneOf/anyOf при выборе протоколов; извлекает required, const, enum, базовый тип. Для сложных схем не выполняет полноценную валидацию Draft 2020-12.
- `SchemaPropertyGrid` — переиспользуемый Avalonia UserControl: группировка по метаданным, поиск по ключу/переводу, строковый (в том числе маскированный), числовой, Boolean, enum и const-редакторы. Массивы, объекты и альтернативы пока редактируются как отдельное JSON-значение; проверяются синтаксис и базовые типы. Обязательные поля помечены по схеме, не считаем практические требования VPN исчерпывающими. Необязательные значения попадают в предпросмотр только при явной отметке.
- `SchemaInspectorWindow` загружает встроенный ресурс, выбирает раздел/протокол и язык свойств, хранит черновики для каждого варианта только в памяти, сбрасывает текущий вариант по кнопке. Предпросмотр — фрагмент, не экспорт и не готовый конфиг. Известные sensitive-поля редактируются маской для строк и скрываются в предпросмотре рекурсивно; сырые вложенные редакторы пока показывают введённый JSON, поэтому стенд только для синтетических значений. Не запускает ядро и не изменяет сеть/файлы.
- Фактическая проверка исходной схемы Python: 5 вариантов Endpoint, 20 Inbound, 21 Outbound с учётом отдельных Snell-версий (44 уникальных типа по секциям); свойств WireGuard 35, OpenConnect 65. Проверена XML-корректность нового AXAML и csproj. Исходная схема не изменена.
- Добавлен консольный тестовый проект `tests/TunnelTree.Schema.Tests` без внешних пакетов, с исходным C#-кодом проекции и локализации по ссылке. Проверяет число вариантов, const, enum, числовые границы, отсутствие необязательных полей, JSON union/array, ссылки, локализацию и признаки sensitive. Команды для Windows:

```powershell
dotnet build
dotnet run --project tests/TunnelTree.Schema.Tests
dotnet run --project src/TunnelTree.App
```

- Фактическая .NET-сборка, выполнение тестов и открытие окна ещё не подтверждены (dotnet отсутствует в среде агента). Проверить на Windows через меню. После проверки развивать вложенные редакторы, x-tag-reference, полный JSON editor, проверку ядром и загрузку схемы установленного EXE.

## R015 — диалоги главного окна и управление процессом sing-box

- Дата: 2026-12-23. Ветка `develop`. Рабочий каталог: `D:\Studio\TunnelTree`, .NET SDK 10.0.405.
- Ядро: sing-box 1.15.0-beta.4, Windows amd64, `artifacts\sing-box\sing-box-1.15.0-beta.4-windows-amd64\sing-box.exe`.
- Исходная ошибка сборки: CS0260 у `TextPromptViewModel` и `ConfirmViewModel` — `[RelayCommand]` требует `partial`. Дополнительно ViewModel вызывали несуществующий `Close()`, а `MainViewModel` передавал себя в `ShowDialog`.
- Диалоги: OK/Yes закрывают окно с результатом, Cancel/No/крестик возвращают `null`. Создание и переименование профиля применяются только при непустой строке. Удаление профиля и ветви выполняется только после Yes.
- В окне проверено: Cancel и крестик диалога New profile не создают профиль; создан профиль `Lab`; Cancel переименования оставляет имя; OK переименовывает в `Lab2`; No и крестик подтверждения не удаляют профиль `Lab2` и узел `node-1`. GridSplitter между левой и средней панелями изменяет ширину.
- `SingBoxProcessManager` не зависит от Avalonia. На профиль допускается один собственный процесс. Чужие процессы не завершаются: в тесте фоновый `ping -t 127.0.0.1` продолжал работать после `StopAsync` и `StopAllAsync`.
- Политика первого этапа: `SingBoxRuntimePolicy.CreateLoopbackOnlySettings` включает локальный прокси, принудительно ставит loopback при не-loopback адресе, отключает system proxy и TUN.
- Синтетический процесс: конфиг mixed `127.0.0.1:<свободный порт>` + outbound `direct`. Это не VPN. Проверены Running, PID, время запуска, чтение логов, повторный Start того же профиля, Stop, повторный Start, StopAll, удаление временного конфига.
- В GUI Connect для синтетического профиля Home с неполным WireGuard завершился `Failed`: `sing-box check` ExitCode=1, `missing private_key`. Процесс `run` не запускался. После закрытия окна процессов `sing-box` не осталось.
- Сборки: `dotnet build -c Debug` и `dotnet build -c Release` — 0 ошибок, 0 предупреждений. `dotnet run --project tests/TunnelTree.Schema.Tests` Debug и Release — 135 PASS, 0 FAIL (109 прежних + 26 новых).
- Не проверено: реальный VPN, внешний IP, DNS, TUN, системный прокси, одновременный запуск двух профилей на разных портах, Clash/gRPC API, подтверждение доступности трафика. `Running` не означает установленный туннель.

## R014 — SingBoxConfigBuilder: профиль → конфигурация sing-box (консольные тесты и реальная проверка)

- Дата: 2026-12-23. Ветка `develop`. Рабочий каталог: `D:\Studio\TunnelTree`, .NET SDK 10.0.405.
- Ядро проверки: sing-box 1.15.0-beta.4, Windows amd64, `artifacts\sing-box\sing-box-1.15.0-beta.4-windows-amd64\sing-box.exe`, revision `cabe4b2386ce26fac20e9309bc1e59d45e84170d`, Go 1.27.5.
- Первопричина падения `SingBoxConfigBuilderTests` на строке 147: тест ожидал, что у дочернего OpenConnect не будет `detour`, если родитель — outbound. Во встроенной схеме 1.15.0-beta.4 у `openconnect`, `wireguard` и `direct` поле `detour` имеет `x-tag-reference: outbound`. У `block`, `bridge`, `selector`, `urltest` поля `detour` нет. У серверных endpoint (`ikev2-server`, `masque-server`, `openvpn-server`, `sstp-server`) `detour` ссылается на inbound, поэтому через родительский узел они не каскадируются.
- `SingBoxConfigBuilder.Build`:
  - использует `BuildBase` для базовых секций и не затирает уже заданные `outbounds`/`route`, а дополняет их;
  - обходит дерево итеративно и копирует настройки через `DeepClone`; исходные `JsonObject` не получают `tag` и `detour`;
  - `endpoint`/`endpoints` попадают в `endpoints`, `outbound`/`outbounds` — в `outbounds`; иная секция даёт `UnsupportedConnectionSection`;
  - тег: `node-` + первые 16 hex SHA-256 от `nodeId\0connectionId`; одно подключение с разными ID узлов получает разные теги;
  - дочерний узел получает `detour` с тегом родителя, только если его `type` входит в список типов с outbound-detour; иначе сборка завершается `DetourNotSupported` и конфиг без детура не возвращается;
  - `route.final` — тег единственного листа. Один узел и лист совпадают. В цепочке выход — самый глубокий узел, а не родитель. Несколько листьев, в том числе несколько корней, дают `AmbiguousFinal`.
- Консольные тесты: 15 утверждений в `SingBoxConfigBuilderTests`. Вместе со схемой, моделью и R012: 109 PASS.
- `sing-box check -c` на временных синтетических конфигах, затем файлы удалены:
  - одиночные WireGuard, OpenConnect и direct: ExitCode=0;
  - каскады WG→OC, WG→WG, WG→SOCKS и direct→OC: ExitCode=0, `detour` дочернего узла равен тегу родителя, `route.final` равен тегу листа;
  - WireGuard только с `type` и `mtu`: ExitCode=1, `missing private key`;
  - синтаксически неверный JSON: ExitCode=1, ошибка decode.
- Успешный `check` подтверждает структуру и ссылки тегов. Он не подтверждает установку туннеля, внешний IP или DNS.
- UI: в правой панели есть кнопки Generate Config и Check Config. `GenerateConfig` записывает маскированный JSON в `GeneratedConfigPreview`. `CheckConfigAsync` читает `settings.json` через `ApplicationSettingsStorage.Load(SettingsIntegration.GetDefaultSettingsPath())`, запускает `sing-box check -c` по `singBoxPath`, показывает код и вывод процесса и удаляет временный файл. Прямой вызов этих методов на синтетическом профиле главного окна дал JSON с одним endpoint WireGuard и `route.final`, затем `ExitCode=1` из-за отсутствующего `private_key`; временный файл после проверки не остался. Окно `TunnelTree.App` было открыто, кнопки видны; щелчок через PostMessage предпросмотр не изменил, после этого процесс завершился с кодом 0. Повторный щелчок в окне не выполнялся.
- Сборка после исправлений: `dotnet build` — 0 ошибок, 0 предупреждений. Убраны CS0168 (неиспользуемое исключение), AVLN5001 (`Watermark` заменён на `PlaceholderText`) и AVLN3001 (у `ConnectionEditorWindow` есть открытый конструктор без параметров).
- Команды:

```powershell
dotnet build
dotnet run --project tests/TunnelTree.Schema.Tests
```

- Не сделано и не проверено: запуск VPN из приложения, TUN, системные маршруты, DNS и живой каскад. Сетевые настройки Windows не изменялись.

## R013 — окно редактора подключений и управление каталогом

- Дата: 2026-12-23.
- В область каталога главного окна добавлены кнопки Add/Edit/Delete.
- Создано отдельное `ConnectionEditorWindow` (View) + `ConnectionEditorViewModel`: имя подключения, выбор раздела `endpoints`/`outbounds`, выбор протокола из актуальной JSON Schema (`SchemaEditorModel.GetVariants`), существующий `SchemaPropertyGrid` для параметров, OK/Cancel.
- Параметры подключения — только `JsonObject`; отдельные формы/классы на протокол не вводились.
- При редактировании существующие значения загружаются в `SchemaPropertyGrid` как включённые черновики; неизвестные свойства оригинала сохраняются при OK.
- При OK сохраняются реальные значения из `SchemaFieldDraft` (не маскированный предпросмотр), постоянный `VpnConnection.Id` и неизвестные свойства; `tag`/`detour` исключены из редактируемых полей (генератор профиля).
- При Cancel существующее подключение не изменяется.
- Удаление блокируется, если на `VpnConnection.Id` ссылаются узлы профилей; выводится понятное сообщение с именами профилей.
- Используется существующее JSON-хранилище `TunnelTreeConfiguration`/`TunnelTreeConfigurationStorage`; второе независимое хранилище не создавалось.
- Проверено создание/изменение/удаление/повторная загрузка синтетических WireGuard и OpenConnect; `dotnet build` и `dotnet run --project tests/TunnelTree.Schema.Tests` — 0 ошибок.
- Импорт сторонних форматов, запуск VPN и управление процессами не реализовывались.

- Дата: 2026-12-22. По согласованию с пользователем берём свежую beta вместо стабильной 1.14.10 для исследования дополнительных протоколов.
- Официальный релиз https://github.com/SagerNet/sing-box/releases/tag/v1.15.0-beta.4, опубликован 2026-12-19. Скачаны оба официальных архива, SHA-256 фактически проверены по digest GitHub Releases:
  - Windows amd64 ZIP: `a0503c39f7a873322f4ecb053a74e18465bbc1fa13a397df2824dd984adea994` (31 695 961 байт).
  - Linux amd64 tar.gz: `33956e3565c410bfe62ed5d31b5eeb201283a48276745403f5900617cb703ce6`.
- Windows ZIP содержит sing-box.exe, libcronet.dll и LICENSE. Бинарники не добавляем в Git. Из метаданных Windows EXE и фактического Linux version установлено, что совпадают revision `cabe4b2386ce26fac20e9309bc1e59d45e84170d` и набор build tags (порядок различается): with_quic, with_dhcp, with_wireguard, with_utls, with_acme, with_clash_api, with_tailscale, with_cloudflared, with_naive_outbound, with_usbip, with_openvpn, with_openconnect, with_ikev2, with_sstp, badlinkname, tfogo_checklinkname0, with_purego. Linux: Go 1.27.5, CGO disabled. Windows EXE в Linux не запускался.
- Схема действительно сгенерирована командой `sing-box schema -o schema.json` из проверенного Linux-бинарника. 506097 байт, SHA-256 `dccff7c51451f645efc34e130981de342fa7997d55cf1e650aaba1c4e16c85a8`; импортирована побайтно без обработки. 100 определений, 1068 локальных ссылок, все разрешаются. Это новая встроенная offline-схема, пока не доказано её побайтовое совпадение с Windows-сборкой.
- В схеме 11 Endpoint, 21 Inbound, 22 Outbound варианта (Snell по версиям отдельно). Добавлены IKEv2/IPsec, SSTP, MASQUE (client/server), Tailcat (inbound/outbound). WireGuard — 36 полей, OpenConnect — 66. Наличие схемы не доказывает работу протоколов или каскадов.
- В соответствии с агентским протоколом сформированы отчёты для новой схемы. Сохранены прежние переводы, добавлены по 42 общих заголовка и 8 названий типов в каждом языке (технические заголовки без новых описаний; требуют редакторской сверки). Проверены `check --require-complete` для ru-RU/en-US: 627/627, 0 отсутствующих названий типов, по 5 устаревших записей сохранены. Справка: https://sing-box.sagernet.org/configuration/endpoint/ и https://sing-box.sagernet.org/configuration/outbound/tailcat/.
- Обновлены ожидания консольных тестов и надпись версии в инспекторе. PowerShell/.NET пока не запускались в среде агента. Сетевые подключения не запускались.

### Windows-проверка

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Setup-SingBox.ps1
dotnet build
dotnet run --project tests/TunnelTree.Schema.Tests
dotnet run --project src/TunnelTree.App
```

Setup-SingBox теперь закрепляет новую beta и её проверенный digest, извлекает реальную Windows-схему и сравнивает её SHA-256 со встроенной. Если Windows-схема отличается, изучить diff; повторный запуск с `-ImportSchema` явно копирует неизменённый оригинал в исходники (после базовой проверки структуры). После импорта пересчитать локализацию и тесты. Старые артефакты остаются в отдельных версионных каталогах.

## R012 — типизированные base-настройки и BuildBase (консольные тесты)

- Дата: 2026-12-23. Ветка `develop`. Рабочий каталог: `D:\Studio\TunnelTree`, .NET SDK 10.0.405.
- В `SingBoxBaseSettings` добавлены типизированные классы: `LoggingSettings`, `LocalProxySettings` (enum `LocalProxyType`: Socks/Http/Mixed; defaults 127.0.0.1:2080), `SystemProxySettings` (default false), `TunSettings` (default false; `Address` — список CIDR, `Mtu`, `AutoRoute`, `StrictRoute`).
- В `SingBoxConfigBuilder` добавлен отдельный метод `BuildBase(SingBoxBaseSettings)`: генерирует `log` и `inbounds` (socks/http/mixed/tun), валидирует порты (1-65535), listen IP, CIDR (парсинг + префикс 0-32), MTU (1280-1500), совместимость `system_proxy` (требует включённый local proxy). Отключённые компоненты не эмитятся; mixed и tun могут быть включены одновременно.
- Инфраструктура тестов: из `TunnelTree.Schema.Tests.csproj` удалён `PackageReference xunit`; `R012Tests` переведён на консольный runner (`R012Tests.Run(Check)`), вызывается из `Program.cs`. Старые проверки не удалены и не ослаблены.
- Проверено запуском: `dotnet build` — 0 ошибок; `dotnet run --project tests/TunnelTree.Schema.Tests` — 94 утверждения PASS (75 schema + 44 model + 19 R012). Новые проверки R012: 19; старые: 75 (schema+presentation) — без двойного подсчёта.
- Пример сгенерированного JSON (mixed + tun включены одновременно, `BuildBase`):

```json
{
  "inbounds": [
    {
      "type": "mixed",
      "listen": "127.0.0.1",
      "listen_port": 2080
    },
    {
      "type": "tun",
      "interface_name": "tun0",
      "address": ["10.0.0.1/24"],
      "auto_route": true,
      "strict_route": true,
      "mtu": 1420
    }
  ]
}
```

- Не изменялись: Avalonia, SettingsWindow, хранилище, существующая генерация дерева профиля. VPN и сетевые настройки Windows не запускались.
- Команды:

```powershell
dotnet build
dotnet run --project tests/TunnelTree.Schema.Tests
```

- Дата: 2026-12-22. Ветка `develop`. Рабочий каталог: `D:\Studio\TunnelTree`, .NET SDK 10.0.405.
- Новый проект `src/TunnelTree.Core` (classlib `net10.0`, без NuGet-пакетов; только `System.Text.Json.Nodes` из shared framework). `TunnelTree.App` и `TunnelTree.Schema.Tests` получили `ProjectReference` на него; версии NuGet-пакетов не менялись. Проекты добавлены в `TunnelTree.sln`.
- Типы (namespace `TunnelTree.Core`):
  - `VpnConnection`: `Id`, `Name`, `Section` (строка секции схемы, например `endpoint`/`outbound`), `Settings: JsonObject?` — переиспользуемые настройки. Конструктор бросает `ArgumentException` на пустых id/секции; `Settings` защитно клонируется (`DeepClone`) при конструировании и при `WriteJson`.
  - `VpnNode`: `Id`, `ConnectionId: string?` (ссылка на `VpnConnection` по id, не объектная ссылка — узел десериализуется из JSON), `Children: IReadOnlyList<VpnNode>`; защитная копия списка. Пустое `connectionId` считается отсутствующей ссылкой (не валидно: `MissingConnectionReference`).
  - `VpnProfile`: `Name`, `Connections`, `RootNodes` (лес). `Validate()` → `IReadOnlyList<VpnProfileValidationError>` (`Code`/`Message`/`Path`) с кодами `DuplicateConnectionId`, `NullConnection` (в памяти), `DuplicateNodeId`, `MissingConnectionReference`, `Cycle`. Обход итеративный (проверено на цепочке 4000 уровней без переполнения стека); циклы детектируются по id (работает и для экземпляров, пересобранных из JSON), дубликаты — по факту повторного вхождения.
  - `VpnProfileSerializer.Write(VpnProfile)` → `JsonObject` (`name`/`connections[ {id,name,section,settings?} ]`/`nodes[ {id,connectionId?,children[]} ]`); `TryRead(JsonObject?)` → `VpnProfileReadResult(Profile?, Errors, Succeeded)` — best-effort профиль + собранные ошибки, не бросает на повреждённом вводе (бросает только аргументный null на `Write`). Неизвестные поля внутри `settings` сохраняются дословно; неизвестные поля верхнего уровня профиля/узла игнорируются при чтении (сохранение не обещаем — отдельно от «не терять настройки при смене версии схемы», это будущий каталог).
- Проверено запуском (не только по исходникам): `dotnet build -c Debug` и `-c Release` — 0 ошибок, 0 предупреждений; `dotnet run --project tests/TunnelTree.Schema.Tests` — 63 прежних + 32 новых утверждения, все PASS (в т.ч. round-trip байт-стабилен, цикл из JSON отвергнут, битая ссылка даёт best-effort профиль + ошибку, пустые id отвергнуты конструктором, защитные копии детей и settings, «несовместимые» id узла и подключения в разных пространствах имён не конфликтуют).
- Не сделано и не проверено: файловое хранилище/атомарная запись, версия формата каталога, разделение настроек/состояния/доступности, генерация конфигурации sing-box из профиля (теги/detour), UI. Сетевое ядро не запускалось. Существующий `SchemaPropertyGrid` и `SchemaEditorModel` не изменялись.
- Команды:

```powershell
dotnet build
dotnet run --project tests/TunnelTree.Schema.Tests
dotnet run --project src/TunnelTree.App
```

Ограничения модели, зафиксированные фактически: у узла нет объектной ссылки на `VpnConnection` (только id) — резолвинг в объект делается вне модели при сборке конфигурации; один профиль = один будущий процесс sing-box в модели пока никак не выражено (нет поля «активный профиль»).

## R011 — первый функциональный прототип главного окна (Avalonia + MVVM)

- Дата: 2026-12-23. Ветка `develop`. Рабочий каталог: `D:\Studio\TunnelTree`, .NET SDK 10.0.405, Avalonia 12.2.2, CommunityToolkit.Mvvm 8.4.2 (версии пакетов не менялись).
- Новое в `src/TunnelTree.App`:
  - `ViewModels/MainViewModel.cs`: `NodeViewModel` (рекурсивная обёртка `VpnNode.Children`), `ProfileViewModel` (обёртка `VpnProfile.RootNodes`, `Children → Roots`), `ConnectionCatalogViewModel` (ObservableCollection<VpnConnection>), расширенный `MainViewModel` (профили, каталог, выбранные элементы, `ValidationSummary`, RelayCommand-команды). Синтетические данные в памяти: 2 подключения (WG/OpenConnect), 1 профиль с корневым узлом.
  - `Views/MainWindow.axaml`: трёхпанельный `Grid` (320/*/280): слева `TreeView` с рекурсивным `TreeDataTemplate ItemsSource={Binding Children}`, кнопки профилей/узлов; по центру `ListBox` каталога подключений; справа детали выбранного профиля/узла/подключения + сводка валидации + кнопки Add root/Add child/Delete node.
  - `Views/MainWindow.axaml.cs`: `DataContext = new MainViewModel()`; сохранён обработчик `OnSchemaInspectorClick` (Tools → Schema Inspector, немодальное окно с владельцем).
  - `TunnelTree.App.csproj`: добавлено `<AvaloniaUseCompiledBindingsByDefault>false</AvaloniaUseCompiledBindingsByDefault>` — прототип с несколькими типами DataContext (MainViewModel/ProfileViewModel/NodeViewModel/VpnConnection) компилирует AXAML без строгого `x:DataType` на каждом уровне; вернуть compiled bindings при стабилизации шаблонов.
- Поведение (проверено сборкой, не визуально): New profile создаёт профиль в памяти (новый id `prof-*`, имя "New profile", без корней); Rename добавляет суффикс; Delete удаляет выбранный профиль. Add root добавляет корневой узел со ссылкой на выбранное подключение каталога; Add child добавляет дочерний узел к выбранному узлу (рекурсивная перестройка копий узлов — модель неизменяема); Delete node удаляет узел или ветвь (подтверждение — view-side заглушка). После каждого изменения `UpdateValidationSummary()` вызывает `VpnProfile.Validate(connectionIds)` на всех профилях и поднимает `ValidationSummary`.
- Существующее меню File/Edit/Tools/Help и Schema Inspector не тронуты (R008). Запуск sing-box, Drag & Drop, системная маршрутизация и хранение секретов не реализовывались (вне объёма этапа).
- Сборка/тесты: `dotnet build` — 0 ошибок, 0 предупреждений; `dotnet run --project tests/TunnelTree.Schema.Tests` — 119 утверждений PASS (75 schema + 44 model). Визуальный запуск окна на Windows не выполнялся в среде агента (нет GUI); сборка App подтверждена.
- Побочные исправления (не меняют версии пакетов):
  - `TunnelTreeConfigurationStorage.Load`: при restore из backup первичные ошибки парсинга основного файла больше не засоряют общий список ошибок (используется отдельный список для backup-парсинга); иначе успешный restore давал `Succeeded=false` из-за накопленных ошибок первичной попытки.
  - `TunnelTreeConfigurationSerializer.TryRead`: пустой `JsonObject` теперь отклоняется как `InvalidDocument` (контракт существующего теста "Non-object configuration rejected"; пустой документ не содержит version/connections/profiles).
- Не сделано: визуальная проверка окна на Windows, Drag & Drop, редактирование имени узла, подтверждение удаления через диалог, файловое хранилище профилей/каталога, генерация конфигурации sing-box.

### Команды (Windows)

```powershell
dotnet build
dotnet run --project tests/TunnelTree.Schema.Tests
dotnet run --project src/TunnelTree.App
```

Ограничения прототипа: TreeDataTemplate рекурсивен по `Children`; у ProfileViewModel `Children → Roots`, у NodeViewModel — собственные дети; имена узлов не редактируются из UI (только структура); подтверждение удаления ветви — заглушка; биндинги не compiled (см. csproj).

- Дата: 2026-12-22. Ветка `develop`. Рабочий каталог: `D:\Studio\TunnelTree`, .NET SDK 10.0.405.
- Новый проект `src/TunnelTree.Core` (classlib `net10.0`, без NuGet-пакетов; только `System.Text.Json.Nodes` из shared framework). `TunnelTree.App` и `TunnelTree.Schema.Tests` получили `ProjectReference` на него; версии NuGet-пакетов не менялись. Проекты добавлены в `TunnelTree.sln`.
- Типы (namespace `TunnelTree.Core`):
  - `VpnConnection`: `Id`, `Name`, `Section` (строка секции схемы, например `endpoint`/`outbound`), `Settings: JsonObject?` — переиспользуемые настройки. Конструктор бросает `ArgumentException` на пустых id/секции; `Settings` защитно клонируется (`DeepClone`) при конструировании и при `WriteJson`.
  - `VpnNode`: `Id`, `ConnectionId: string?` (ссылка на `VpnConnection` по id, не объектная ссылка — узел десериализуется из JSON), `Children: IReadOnlyList<VpnNode>`; защитная копия списка. Пустое `connectionId` считается отсутствующей ссылкой (не валидно: `MissingConnectionReference`).
  - `VpnProfile`: `Name`, `Connections`, `RootNodes` (лес). `Validate()` → `IReadOnlyList<VpnProfileValidationError>` (`Code`/`Message`/`Path`) с кодами `DuplicateConnectionId`, `NullConnection` (в памяти), `DuplicateNodeId`, `MissingConnectionReference`, `Cycle`. Обход итеративный (проверено на цепочке 4000 уровней без переполнения стека); циклы детектируются по id (работает и для экземпляров, пересобранных из JSON), дубликаты — по факту повторного вхождения.
  - `VpnProfileSerializer.Write(VpnProfile)` → `JsonObject` (`name`/`connections[ {id,name,section,settings?} ]`/`nodes[ {id,connectionId?,children[]} ]`); `TryRead(JsonObject?)` → `VpnProfileReadResult(Profile?, Errors, Succeeded)` — best-effort профиль + собранные ошибки, не бросает на повреждённом вводе (бросает только аргументный null на `Write`). Неизвестные поля внутри `settings` сохраняются дословно; неизвестные поля верхнего уровня профиля/узла игнорируются при чтении (сохранение не обещаем — отдельно от «не терять настройки при смене версии схемы», это будущий каталог).
- Проверено запуском (не только по исходникам): `dotnet build -c Debug` и `-c Release` — 0 ошибок, 0 предупреждений; `dotnet run --project tests/TunnelTree.Schema.Tests` — 63 прежних + 32 новых утверждения, все PASS (в т.ч. round-trip байт-стабилен, цикл из JSON отвергнут, битая ссылка даёт best-effort профиль + ошибку, пустые id отвергнуты конструктором, защитные копии детей и settings, «несовместимые» id узла и подключения в разных пространствах имён не конфликтуют).
- Не сделано и не проверено: файловое хранилище/атомарная запись, версия формата каталога, разделение настроек/состояния/доступности, генерация конфигурации sing-box из профиля (теги/detour), UI. Сетевое ядро не запускалось. Существующий `SchemaPropertyGrid` и `SchemaEditorModel` не изменялись.
- Команды:

```powershell
dotnet build
dotnet run --project tests/TunnelTree.Schema.Tests
dotnet run --project src/TunnelTree.App
```

Ограничения модели, зафиксированные фактически: у узла нет объектной ссылки на `VpnConnection` (только id) — резолвинг в объект делается вне модели при сборке конфигурации; один профиль = один будущий процесс sing-box в модели пока никак не выражено (нет поля «активный профиль»).

## R016–R019 — коррекция интеграции по ревизии a9ed618 (23.12.2026)

- Сохранён стек .NET 10 / Avalonia / CommunityToolkit, схема и переводы. Одна модель `TunnelTreeConfiguration`; GUI строит её проекции, сохраняет валидную новую модель до изменения интерфейса. Явное сообщение ошибки загрузки, без автоматического замещения повреждённых пользовательских данных. Настройки v2 с типизированным sing-box, отдельный каталог. Чтение старого settings v1 и legacy base JSON, перенос старого каталога только при отсутствии целевого. Предыдущий каталог при переносе data остаётся на месте.
- Реальная замена temp→replace с предыдущей валидной .bak; новые настройки и каталоги не содержат демо-данных. Валидация ссылки без специального conn-wg. Пространства ID и неизвестное содержимое settings сохранены.
- Редактор: отделены события секции/варианта, загрузка строк без кавычек, черновики для вариантов, сохранение неизвестных полей только исходного протокола; выбранный EXE через SingBoxSchemaProvider с явным bundled fallback.
- Главный экран: дерево с именами, каталог, операции профиля, журнал отдельно в нижней панели по профилям, очищаемый и ограниченный по размеру. Debug/Trace на вкладке Logging; stdout/stderr и результат check. Состояние Running не подтверждает сетевую доступность.
- Процессы: отмена preflight и запуска, общий check с таймаутом и чтением обоих потоков, Dispose останавливает собственные сеансы, проверка loopback режима фактического JSON. Порты выбираются на старте профиля (проверка свободного порта не гарантирует отсутствие внешней гонки); один лист на профиль, без TUN и системного прокси. Закрытие приложения ожидает остановки. Не гарантируется защита от утечек/восстановление после аварийного завершения; Windows ACL временных файлов требуют отдельной проверки.
- Тесты: добавлены RegressionTests, исправлены ложные PASS при проверках исключений; добавлены проверки отмены запуска, двух процессов, Dispose. В среде ревизии .NET SDK отсутствует, поэтому сборка и C#-тесты здесь не выполнялись. XAML проверен на XML well-formedness, git diff --check; синтетический loopback JSON проверен локальным Linux sing-box 1.15.0-beta.4 (exit 0; не выход C# генератора). Windows и реальные VPN не проверены. Workflow для сборки и запуска тестов на Windows добавлен.

- GitHub Actions Windows run [51312911589](https://github.com/grig27/TunnelTree/actions/runs/51312911589), commit `4ac2c7d`: Debug и Release сборки успешны, официальный Windows sing-box 1.15.0-beta.4 установлен Setup-SingBox, оба консольных прогона завершились с 155 PASS. Подтверждён запуск двух процессов direct с отдельными портами, остановка одного, Dispose и очистка временных файлов. Первый прогон обнаружил пропущенный using, второй — устаревший тест Validate без каталога; исправлены без добавления тестовых ID в Core.
- Дополнение: отображение фактического состояния каждого профиля в дереве; отмена отдельного Check при выходе, сохранение handle процесса при ошибке завершения и возможность повторной попытки. Добавлены проверки остановки во время preflight и TCP-доступности двух локальных inbound. Проверка нового коммита — отдельный Windows workflow.

- Финальный код `c4a51f6`: Windows run [51313289011](https://github.com/grig27/TunnelTree/actions/runs/51313289011) — **success**. Команды `dotnet build TunnelTree.sln -c Debug` и `-c Release`: 0 ошибок / 0 предупреждений. `dotnet run --project tests/TunnelTree.Schema.Tests -c Debug --no-build` и Release: 160 PASS, 0 FAIL. Подтверждены открытие двух разных loopback TCP-портов, остановка во время старта и остановка одного профиля без остановки второго. Реальный VPN и визуальный GUI не проверялись.

## R020 — специализированный редактор WireGuard / INI

- Дата: 23.12.2026; база `a234cdb` (develop), версии пакетов и встроенная схема sing-box 1.15.0-beta.4 сохранены.
- `TunnelTree.Core/WireGuardIni.cs`: независимый от GUI INI-документ и конвертация. Поддержаны один Interface, несколько Peer, BOM, CRLF, комментарии, повторные Address/AllowedIPs, IPv4/IPv6 CIDR, DNS-импорт с предупреждением, MTU, ListenPort, ключи Base64, IPv4/hostname/[IPv6]:port, PersistentKeepalive (включая off). Проверяются обязательные ключи, Address/AllowedIPs, отсутствие повторных PublicKey, числовые диапазоны и синтаксис. Ошибки не содержат значения ключей.
- `WireGuardEditor` подключён только к варианту endpoints/wireguard. Вкладки «Параметры» (Interface и добавление/удаление Peer), INI (редактирование текста, загрузка .conf/.ini/.txt, вставка и копирование), «Дополнительно» (существующий SchemaPropertyGrid для остальных полей endpoint). Смена режима не теряет черновик; синтаксически неверный INI остаётся в текстовой вкладке. Имя и постоянный ID сохраняются существующим редактором; Cancel не изменяет каталог. PrivateKey/PresharedKey скрыты в форме, но открыты в INI по назначению.
- Хранение остаётся JsonObject в существующем каталоге. Служебные tag/detour не импортируются. Дополнительные поля endpoint и пира копируются с исходного JSON; пиров сопоставляем по PublicKey, поэтому reorder не переносит reserved/другие поля к чужому пиру. При удалении или смене ключа пира с дополнительными полями показывается предупреждение. Поля пира вне стандартного INI (например reserved) сохраняются, но отдельно не редактируются в форме.
- DNS, Table, PreUp/PostUp/PreDown/PostDown и прочие неподдерживаемые параметры не передаются ядру; отображаются предупреждения, требуется подтверждение при OK. В текущем loopback runtime отдельная настройка DNS ещё не реализована. Комментарии и форматирование INI не сохраняются после преобразования в JSON. Существующее хранение ключей в JSON не изменено.
- Проверки на Linux с SDK 10.0.405: `dotnet build TunnelTree.sln -c Debug -m:1 --no-restore` и Release — 0 ошибок/предупреждений. `dotnet run --project tests/TunnelTree.Schema.Tests -c Debug --no-build` и Release — 169 PASS, две интеграции с ядром пропущены при отсутствии TUNNELTREE_TEST_ENGINE. С установленным Linux sing-box 1.15.0-beta.4 и аргументом `-- --wireguard-ini` — 38 PASS в каждой конфигурации, включая реальный `sing-box check` для двух синтетических пиров. Временный smoke-проект Avalonia.Headless 12.2.2 подтвердил открытие редактора, начальные данные, двустороннюю синхронизацию при переключении вкладок и отказ выхода из неверного INI.
- Полный интеграционный прогон процессов с ядром в Linux-среде не подтверждён: локальный proxy TCP-тест не смог подключиться к loopback порту (промежуточный прогон с временным sleep вместо отсутствующего ping). В итоговом коде существующий тест процессов не менялся, кроме доступа к поиску EXE для нового теста. Проверка реальных VPN, взаимодействия с Windows file picker/clipboard, внешнего вида на Windows и системной маршрутизации остаётся открытой.

- Итоговая проверка опубликованного коммита `0e14f1a`: Windows GitHub Actions [51327663359](https://github.com/grig27/TunnelTree/actions/runs/51327663359) — success, Debug/Release 0 ошибок и 0 предупреждений, по 198 PASS, включая исходные регрессии процессов и `sing-box check` multi-peer WireGuard endpoint. Расширенная локальная headless-проверка также подтвердила вставку и копирование через clipboard, OK с прежним ID, неизменность исходного объекта и Cancel; нативные диалоги Windows и реальная маршрутизация не проверялись.

## R021 — TUN, диагностика ядра, синхронизация редакторов (23.12.2026)

- Версии SDK, Avalonia и sing-box не менялись (1.15.0-beta.4). Proxy сохраняет прежнюю изоляцию и несколько независимых профилей. TUN — отдельный режим запуска Windows, требует администратора, подтверждение и отсутствие других активных профилей; локальный proxy оставлен. В TUN генерируются `auto_route`, `strict_route` (настраиваемый), `route.auto_detect_interface`, `dns_mode: hijack`, IPv4/IPv6 интерфейс и управляемые DNS/маршруты. Конечный узел остаётся `route.final`; DNS трафик через него, отдельный прямой bootstrap DNS для разрешения имён, по умолчанию 1.1.1.1. Нет автоматически добавленного запасного прямого выхода. Прямой bootstrap раскрывает ему разрешаемые имена; это не решение задачи защиты от утечек. Штатный stop TUN пробует Ctrl+C только для собственного приватного Windows console, затем fallback kill с сообщением в журнале. Реальное восстановление маршрутов и DNS, strict_route, поддержка драйвера на пользовательском Windows и поведение на аварийном завершении не проверялись.
- Диагностика: Clash API добавляется только к фактическому runtime JSON после проверки внутренней политики. Отдельный loopback-порт, случайный токен 256 бит на сессию, GET только из приложения без proxy/redirect, таймаут и ограничение ответа; токен и известные секреты маскируются. Окно показывает снимки процесса и API (`version`, `configs`, `connections`, `proxies`, `rules`, `traffic`, `memory`), stdout/stderr, check и конфигурацию, ручную read-only диагностику интерфейсов, DNS и Windows routing table. Не все endpoints обязательно доступны во всех ядрах. Сведения о доменах/IP остаются приватными; API не подтверждает handshake или доступность VPN.
- `ConnectionEditDraft` — канонический JsonObject вне представлений, глубокое клонирование; при смене вкладки проверяется и применяется текущий черновик, новое представление строится из него. JSON проверяется на синтаксис, дубли свойств и типы полей; предусмотрена проверка обязательных полей на OK, tag/detour остаются служебными. WireGuard/INI сохраняет дополнительные поля и предупреждает об опциях, которые невозможно перенести. Новые поля/неизвестные свойства не теряются при использовании универсального редактора. Вкладка Node settings относится к выбранному узлу или записи каталога; редактирование общей записи сохраняет ID. Секреты в редакторе JSON реальные; в просмотре и диагностике по умолчанию маскируются.
- В Linux Debug первоначальная сборка прошла без ошибок/предупреждений; без engine интеграции 188 PASS, целевой прогон с реальным Linux sing-box 1.15.0-beta.4 — 20 PASS, включая check WireGuard TUN. Системные маршруты и реальный VPN не изменялись. Дополнительные интеграционные проверки направлены в Windows CI.
- Итог локальных проверок: Debug и Release — 0 ошибок/предупреждений; обе конфигурации без engine интеграции — 188 PASS; Release целевой прогон с ядром — 21 PASS, включая check WireGuard и direct TUN. Avalonia.Headless подтвердил переходы специализированная форма/INI → JSON → универсальная → специализированная, отказ переключения при неверном JSON/INI, clipboard, OK с прежним ID, неизменность исходного объекта и Cancel.
- Windows CI коммита `479805e`: [run 51346905720](https://github.com/grig27/TunnelTree/actions/runs/51346905720) — success. Debug/Release 0 ошибок/предупреждений; обе конфигурации 223 PASS, 0 FAIL. Проверены реальный запуск официального Windows ядра в loopback proxy режиме, метрики процесса, аутентифицированные /version и /connections, отказ /version без токена, маскирование токена, preflight и запрет запуска TUN при активном proxy, check WireGuard/direct TUN. Реальный TUN намеренно не запускался.

## R022 — журнал, диагностика и потоковые счётчики

- Причина возможного зависания найдена статическим анализом: каждый stdout/stderr LogReceived публиковал отдельную задачу Dispatcher.UIThread и при выбранном профиле пересоздавал до 100 КБ текста; обработчик TextChanged дополнительно перемещал caret. При высокой интенсивности логов очередь UI могла расти, несмотря на работающий процесс. Это вероятная причина, не подтверждённый дамп зависания пользовательского Windows.
- `ProfileLogBuffer` ограничивает строки/символы и число профилей, отбрасывает старые записи и укорачивает длинные, поддерживает ревизии без аллокаций при неизменном журнале; поток вывода ядра больше не ставит задачи UI на каждую строку. Главное окно обновляет виртуализированный список максимум раз в 500 мс с Background priority и только при открытой вкладке/Live, позволяет приостановить просмотр и скопировать буфер. Окно диагностики опрашивает только выбранную вкладку; HTTP/разбор идут вне UI, превью 24 000 символов, Copy tab сохраняет полный полученный ограниченный ответ.
- Проверены исходники закреплённого sing-box 1.15.0-beta.4: [connections.go](https://github.com/SagerNet/sing-box/blob/v1.15.0-beta.4/experimental/clashapi/connections.go), [manager.go](https://github.com/SagerNet/sing-box/blob/v1.15.0-beta.4/common/trafficcontrol/manager.go), [tracker.go](https://github.com/SagerNet/sing-box/blob/v1.15.0-beta.4/common/trafficcontrol/tracker.go). `uploadTotal/downloadTotal` включают активные и завершённые соединения; список `connections` — снимок активных, содержит `id, upload, download, chains`. Clash API не выдаёт точных физических счётчиков каждого узла. Используем реальные totals и разницу за монотонный интервал для профиля. У узлов (≈) накапливаем дельты наблюдавшихся соединений по стабильным тегам экземпляров и их деторам, каждый тег один раз на поток. Потоки, успевшие закрыться между снимками, могут не попасть в оценку; расхождение с профилем ожидаемо. Не суммировать узлы каскада. Это логический payload, не сетевые байты на физическом интерфейсе. Данные в памяти за сессию, при остановке последний снимок; ошибки API не обнуляют последний успешный итог, скорость помечается stale. Опрос активных профилей ~1 с, без параллельных циклов; auth/loopback/таймаут 4 с/ограничение ответа 2 млн символов сохранены.
- Linux Debug: 0 ошибок/предупреждений; без engine 203 PASS (15 новых, включая 100 000 параллельных записей в журнал, независимость счётчиков, задержку, сброс, исчезновение потоков). Временный Avalonia.Headless стенд: 250 000 сообщений, 59 контрольных событий Input за 3 секунды, 990 сохранённых строк; пауза/возобновление, отображение счётчиков профиля/узла и закрытие окон подтверждены. Локальный интеграционный запуск Linux (временный sleep-helper вместо отсутствующего ping) не смог подключиться к loopback proxy, поэтому сетевую проверку передаём Windows CI. Новая Windows интеграция использует только локальную SOCKS передачу 4096/8192 байт, не реальный VPN, не изменяет маршруты.
- Итоговая Linux Release сборка: 0 ошибок/предупреждений; без engine обе конфигурации 203 PASS. Проверка реальных VPN и длительной нагрузки Windows остаётся открытой.
- Windows GitHub Actions [51356278685](https://github.com/grig27/TunnelTree/actions/runs/51356278685), commit `cf0c794` — success. Debug и Release: 0 ошибок/предупреждений; обе конфигурации 246 PASS, 0 FAIL. Проверены запрос только выбранных API endpoints, первое и второе измерения, реальная локальная SOCKS передача 4096/8192 байт и рост глобальных/наблюдаемых счётчиков, сохранение глобального total после закрытия соединения, прекращение опроса остановленного профиля и стресс журнала. Реальное зависание у пользователя, длинная нагрузка Windows и сетевой TUN не воспроизводились на CI.

## R023 — общая маршрутизация и приоритеты (24.12.2026)

- План необязателен и хранится в JSON профиля (формат 1, старые записи читаются без миграции). Группы и правила имеют неотрицательные числовые приоритеты; стабильная сортировка по возрастанию, сначала группы, затем правила. Цель — конкретный ID экземпляра узла или явно выбранный Direct. Отключение группы/правила исключает его из массива правил, не означает отключение VPN. Недействительные ссылки и условия отклоняются при чтении, записи и генерации. Старый профиль с одним листом сохраняет прежний финал; несколько листьев требуют явного плана.
- Builder сохраняет стабильные теги и detour. Один общий профиль допускает несколько независимых корней и каскадов, назначения на промежуточные узлы. Для TUN DNS hijack всегда первый; при доменных правилах добавляются sniff и DNS reverse_mapping. DNS следует выходу по умолчанию (в том числе Direct), bootstrap — напрямую; раздельного DNS по правилам ещё нет. Runtime policy разрешает только известные условия и выходные теги; системные/server-режимы VPN, публичные listeners и неуправляемые правила по-прежнему запрещены.
- Avalonia: один редактор плана с отсортированными группами, флажками, ручным числом, стрелками и drag & drop за ручки ↕. Перемещение перенумеровывает только соответствующий список 10,20,…; топология не меняется. Редактор использует отдельный черновик, выбранный узел предзаполняет цель нового правила. Сводка правил видна в панели узла. Активный профиль не редактируется; при удалении используемого узла сохранение отклоняется. Одновременно несколько сохранённых самостоятельных TUN-профилей пока не объединяются автоматически, вместо этого правила организуют ветви общего профиля. Proxy-профили сохраняют изоляцию.
- Локально Linux SDK 10.0.405: dotnet build -m:1 --no-restore Debug и Release, 0 ошибок и предупреждений; полный консольный прогон без ядра — 223 PASS (20 новых). Целевой --r023 с official sing-box 1.15.0-beta.4 Linux x64 — 21 PASS, включая реальный sing-box check для двух удалённых WG-подсетей и WG→WG каскада (синтетические ключи/адреса, без запуска TUN). Headless Avalonia: перестановка группы стрелкой, добавление правила с целью выбранного узла, сохранение, независимость черновика и Cancel. Нативное перетаскивание, реальные VPN/TUN, маршрутизация по процессам и split-DNS на Windows не проверены.


## R024 — отдельная публикация Native AOT (24.12.2026)

- База: `82c29b7b16aa2975989e974faccd984f721ef051`. Цель — Windows x64, .NET SDK 10.0.405, Avalonia 12.2.2. Обычная сборка остаётся JIT: PublishAot передаётся только команде публикации.
- Убрана регистрация неиспользуемого ViewLocator на reflection; окна создаются напрямую. Включены compiled bindings, типы VM и элементов шаблонов указаны явно.
- Для сериализации маршрутизации используется System.Text.Json source generation с прежними Web-настройками именования и чисел; JSON-превью и записи DOM используют явно заданные options. AOT публикуется без reflection-based JSON по умолчанию.
- `scripts/Publish-NativeAot.ps1` публикует отдельно в artifacts/publish/native-aot/win-x64, проверяет наличие EXE и выполняет `--native-aot-check` (RuntimeFeature, сериализация синтетического маршрута, базовая встроенная схема); настройка сети и реальные данные не используются.
- Проверка исходников выполнена через GitHub. Локально недоступны Windows и dotnet; запуск обычных сборок, native publish и подтверждение UI/производительности пока не выполнены. Подготовлена проверка в Windows CI. Не утверждаем полную AOT-совместимость до результатов.
- Дополнение после пользовательской сборки (`3849f56`, 24.12.2026): ошибка `System.String` / `EmptyJsonTypeInfoResolver` при сохранении Settings воспроизведена с `JsonSerializerIsReflectionEnabledByDefault=false`. Стек указывает на `SingBoxBaseSettings.WriteJson`: `JsonArray.Add(string)` выбирает `Add<T>` и требует runtime metadata, несмотря на уже добавленный контекст сериализации. В TUN и импорте префиксов WG теперь создаётся `JsonValue` и явно вызывается `Add(JsonNode)`; формат JSON не изменён. Существующий `TunnelTreeJsonContext` сохранён без дублирования. В `--native-aot-check` добавлен round-trip настроек Engine/TUN с IPv4 и IPv6; тот же метод вызывается в консольных тестах, проверяется также сохранение/чтение файла настроек во временной директории.
- На базе `3849f56`: Linux .NET 10.0.405, `dotnet build tests/TunnelTree.Schema.Tests -c Debug/Release --no-restore -m:1` — 0 ошибок/предупреждений; обе конфигурации `dotnet run --project tests/TunnelTree.Schema.Tests -c Debug/Release --no-build` — 226 PASS при выключенной JSON reflection, без полного запуска ядра. С sing-box 1.15.0-beta.4 (Linux x64) целевые `--r021`, `--r023`, `--wireguard-ini` — 23, 23, 40 PASS соответственно, включая `sing-box check`. Windows Native AOT EXE, полный Avalonia GUI и реальное подключение VPN в этом окружении не проверялись.

## R025 — подсказки и адресное обновление ViewModel (25.12.2026)

- Статический анализ базы `b050b44`: RefreshState выполнял полный обход всех деревьев, обновлял счётчики, заново клонировал/маскировал/сериализовал JSON выбранного подключения и безусловно вызывал 15 NotifyCanExecuteChanged при смене выделения, режима, генерации/check и StateChanged. CanExecute повторял обходы конфигурации и запросы состояния процесса. Это устранимые вызовы, но не измеренная причина прежнего зависания. Не меняются частота сетевого опроса, правила маршрутизации, модель JSON или формат хранения.
- `ConfigurationIndex` создаёт словари каталога и уникальных профилей, ссылающихся на ConnectionId, при load/commit. `MainCommandState` из одного снимка состояний ядра вычисляет доступность и Hint; NotifyCanExecuteChanged лишь при изменении bool, подсказки обновляются отдельно. Перед изменением профиля или используемых соединений дополнительно проверяется живое состояние ядра. Удаление используемого подключения (включая неактивные профили) и запуск TUN без прав теперь недоступны с пояснением; это операции, которые и прежде не могли успешно завершиться. Реальная проверка прав/эксклюзивности запуска в Core сохранена.
- RefreshState оставлен для load/commit/settings/close; выбор узла обновляет только выбранную панель и команды, каталог — только инспектор и команды, смена режима — команды и ModeHint, StateChanged — конкретный профиль. Неизменившийся экземпляр подключения и состояние Show secrets не требуют повторной JSON-сериализации; смена выбора скрывает секреты, защитные копии JsonObject сохранены. Скаляр Protocol не клонирует JSON. Тег узла создаётся один раз; на тик трафика один поиск snapshot/error на дерево, адресный поиск корня, статические единицы. Настройки строят первый preview после загрузки полей. Live-валидация редактируемого WireGuard INI/формы отложена на 250 мс, при переключении и сохранении — синхронная; отменяется при detach. 69 XAML-мест с новыми подсказками и дополнительные программные подсказки WG/routing, в существующем языке формы.
- Linux SDK 10.0.405: dotnet build TunnelTree.sln -c Debug/Release -m:1 --no-restore — 0 ошибок/предупреждений; обе конфигурации консольных тестов — 243 PASS (17 новых), JSON reflection disabled. С реальным sing-box 1.15.0-beta.4: --r021 23, --r023 23, --wireguard-ini 40 PASS, включая sing-box check. Временный Avalonia.Headless стенд с синтетическим каталогом: отключённая Delete имеет фактическую доступность false и подсказку с двумя ссылками, при выборе неиспользуемого соединения доступность и Hint меняются одновременно; проверены скрытие секретов, 1000 переключений эквивалентных узлов (0 событий CanExecuteChanged), 100 переключений каталога (0 уведомлений SelectedRoutingSummary), подсказку Connect при переключении режима, первая генерация Settings preview и подсказка редактора маршрутов. VPN не запускался. Нативный Windows GUI, реальное наведение мыши и ускорение на пользовательском стенде не измерены.

## R026 — падение при выделении в журнале (25.12.2026)

- На базе `627c73d` воспроизведено в Avalonia.Headless без NativeAOT: после заполнения журнала и установки SelectedIndex списка — Stack overflow (exit 134). SelectionChanged дочернего ListBox всплывает до BottomTabs, обработчик принудительно вызывает RefreshLog, тот заменяет ItemsSource, сбрасывает выделение и повторно вызывает обработчик. Это подтверждённая причина падения, не предположение о NativeAOT.
- Фильтруется источник события вкладок; журнал теперь read-only TextBox с обычным выделением и Ctrl+C. Перед мышью, клавиатурой или прокруткой отключается Live / follow; таймер (500 мс) не меняет остановленный текст. Возобновление явно переключает на актуальный конец. Смена профиля и Clear обновляют снимок независимо от паузы. Видимый хвост ограничен 24 000 символами по границам записей, с уведомлением об обрезке; сохранены прежние границы полного буфера (1000 записей / 100 000 символов) и Copy log. Изменение не затрагивает ядро VPN или приём логов. Превью не пересобирается при неизменной ревизии.
- Диагностическое окно фильтрует события вкладок/профилей; взаимодействие с периодически обновляемыми текстовыми полями отключает Auto refresh, а номер эпохи отбрасывает уже запущенное обновление. Ручной Refresh остаётся доступен, в том числе если старый запрос ещё выполняется.
- Добавлены семь консольных тестов `R026Tests` и `TunnelTree.Gui.Tests` (Avalonia.Headless 12.2.2, только тестовая зависимость), включённый в solution и Windows CI. GUI-стенд проверяет реальное выделение перетаскиванием, сохранение выбора после 100 000 конкурентных вызовов добавления лога и тика таймера, копирование выделения, возобновление/ограничение превью, полный буфер, прокрутку, переключение профилей/вкладок, очистку и диагностику. Используется изолированная конфигурация с синтетическими данными; VPN не запускается. Windows NativeAOT и реальное высокоинтенсивное подключение требуют проверки на целевой платформе.
- Linux .NET SDK 10.0.405: `dotnet build TunnelTree.sln -c Debug/Release -m:1 --no-restore` — 0 ошибок/предупреждений; `dotnet run --project tests/TunnelTree.Schema.Tests -c Debug/Release --no-build` — 250 PASS в каждой конфигурации; `dotnet run --project tests/TunnelTree.Gui.Tests -c Debug/Release --no-build` — 14 PASS в каждой конфигурации.

## R027 — DNS startup: detour to an empty direct outbound (25.12.2026)

- Пользовательский лог: sing-box 1.15.0-beta.4, TUN, check ExitCode=0, затем start dns/udp[tt-dns-tunnel] завершается кодом 1 с сообщением «detour to an empty direct outbound makes no sense». В базе 1ce12d0 генератор безусловно задаёт detour = route.final, в том числе для зарезервированного tt-route-direct и обычного direct узла. В pinned исходниках sing-box [common/dialer/detour.go](https://github.com/SagerNet/sing-box/blob/v1.15.0-beta.4/common/dialer/detour.go) проверка пустого direct выполняется при инициализации detour; [dns/transport/udp.go](https://github.com/SagerNet/sing-box/blob/v1.15.0-beta.4/dns/transport/udp.go) инициализирует его на стадии Start. Поэтому успешный check не доказывает успешный старт службы.
- TUN DNS по-прежнему следует выбранному выходу по умолчанию, а не каждому правилу. Для type=direct primary UDP DNS использует независимый direct dialer без detour; IP основного DNS не заменяется bootstrap. Чтобы не потерять настройки выбранного Direct, копируются совместимые опции dialer из outbound (bind_interface, bind address, mark, network strategy, timeout и т. д.); udp_fragment при отсутствии значения повторяет default=true из [protocol/direct/outbound.go](https://github.com/SagerNet/sing-box/blob/v1.15.0-beta.4/protocol/direct/outbound.go). Опции domain_resolver/strategy не переносятся, поскольку адрес DNS задан IP. Для всех прочих типов сохраняется обязательный detour, в том числе WireGuard endpoint. Bootstrap остаётся прямым; route.final, приоритеты, DNS interception и reverse mapping не изменены. Валидатор сравнивает DNS с тем же конструктором и не принимает непредусмотренные поля или прямой fallback при VPN final.
- В R027Tests добавлена проверка фактического запуска в Windows CI: используется синтетический DNS с TEST-NET IP, из полного runtime удаляются inbounds, auto_detect_interface и правила; нет TUN, внешних запросов и изменения системных маршрутов. Старая конфигурация должна завершиться сообщением об empty direct, исправленные варианты — дойти до сообщения sing-box started. Linux-контейнер не позволяет выполнить эту фазу (даже минимальный run завершается «initialize network: create netlink socket: operation not permitted»); это не воспроизведение пользовательской ошибки на Linux и не подтверждение исправления на Windows.
- Linux .NET SDK 10.0.405: dotnet build TunnelTree.sln -c Debug/Release -m:1 --no-restore — 0 ошибок/предупреждений; обе конфигурации консольных тестов — 261 PASS, headless GUI — 14 PASS. С реальным sing-box 1.15.0-beta.4: --r027 18 PASS (в т. ч. пять check), --r021 24 PASS, --r023 23 PASS, --wireguard-ini 40 PASS в Debug/Release. Реальный старт DNS в Windows CI и пользовательский Windows TUN требуют подтверждения.

- Позднее Windows CI `03fbf9f` ([51728231858](https://github.com/grig27/TunnelTree/actions/runs/51728231858)) подтвердил 317 PASS в Debug/Release, включая точное воспроизведение прежней ошибки и пять успешных запусков DNS-транспортов; NativeAOT publish и self-check успешны. Пользователь позднее прислал generated JSON с прежним детуром на tt-route-direct; актуальный генератор такого JSON для Direct не строит. Версию фактически запущенного EXE тогда установить по логу нельзя; на пользовательской машине причина не подтверждена.

## R029 — отдельный журнал приложения (25.12.2026)

- На базе `3c6c95d` SingBoxEngineLocator сначала брал явно указанный Settings.SingBoxPath (относительно AppContext.BaseDirectory; отсутствие файла не ведёт к fallback), затем локальный engine/sing-box.exe, затем искал закреплённую версию в artifacts/sing-box при обходе родительских каталогов. PATH не используется, автоматической загрузки ядра приложением нет. Новый Locate возвращает одновременно Path и Source при сохранении прежней очередности; Resolve обёртка для существующих вызовов.
- ApplicationJournal: процессный ограниченный буфер (1000 записей/100 000 символов), отдельный файл для каждого запуска в `data/logs/application-*.log` относительно папки приложения (не каталога профилей). Информационная версия сборки/SHA, PID, путь процесса, BaseDirectory, dynamic code, ОС/.NET, путь настроек/каталога, источник/путь ядра, вручную полученный заголовок версии, выбранный профиль/режим, итоговый route.final/DNS exit, переходы процесса, PID/ExitCode, код check, тип ошибки/HRESULT. Не пишутся JSON, секреты, сырые исключения и вывод ядра; подробная диагностика профиля остаётся без изменений. Не выполняется дополнительная команда version при каждом старте.
- Асинхронный writer с очередью 512 (drop-oldest с уведомлением о потерях), один активный файл + ротация .previous по 1 MiB, при старте сохраняются десять последних журналов, старые открытые файлы пропускаются. Ошибка I/O помечается в памяти и не ломает UI; при штатном завершении ожидание drain до 3 секунд после закрытия GUI. Файлы локальные и могут содержать пути и ID. Отдельная нижняя вкладка Application log использует прежний UI-таймер 500 мс только при показе, не пересобирает неизменённое превью, пауза до выделения/прокрутки, Copy app log и Copy path. Архитектуру сети, правила, процессный менеджер и форматы профилей не меняли.
- NativeAotCheck дополнен проверкой идентификатора сборки. R029Tests проверяют поиск ядра, явный отсутствующий путь, отсутствие fallback, безопасный журнал ошибок, байтовую ротацию, отказ файла и версию; headless тест проверяет глобальность вкладки, независимую паузу, выделение/смену профиля, копирование и путь.
- Linux .NET SDK 10.0.405: dotnet build TunnelTree.sln -c Debug/Release -m:1 --no-restore — 0 ошибок/предупреждений; обе конфигурации консольных тестов — 271 PASS и headless GUI — 20 PASS. Проверка не запускает реальные VPN/системные маршруты. Новая Windows NativeAOT self-check ожидает CI.

## R030 — списки значений маршрутизации (25.12.2026)

- База: `c020b50` (`develop`). Модель `VpnRouteRule`/`VpnRouteGroup`, `VpnRoutingPlan.ValuesOf`, генератор sing-box и формат хранения не менялись. Черновик редактора по-прежнему собирает те же правила при Save.
- В строке правила поле Values стало сводкой только для чтения: одно значение показывается целиком, несколько — как `N values`. Кнопка «…» и двойной щелчок открывают `RoutingValuesEditorWindow`. Редактор показывает `ValuesOf` по одному значению на строку, умеет Copy/Paste, принимает массовую вставку с переводами строк или запятыми и проверяет каждое значение через существующую `VpnRoutingPlan.Validate`. Неверный список не закрывает диалог и не меняет правило. OK записывает нормализованный список в `Values` через перевод строки; `ValuesOf` по-прежнему принимает и запятые.
- `+ List` рядом с `+ Rule` открывает `RoutingListEditorWindow`. Строки вида `domain:`, `suffix:`, `ip:`, `process:`, `path:` группируются в новые `VpnRouteRule` по типу, с выбранным общим выходом и следующими приоритетами. Существующие правила группы, их приоритеты, цели, флаги и состав групп не переписываются. Пустой список, неизвестный префикс, неверное значение или неизвестный выход отклоняются целиком.
- Проверка значений в UI вызывает уже существующую валидацию плана, без отдельной копии правил CIDR/домена/процесса. Окна собраны кодом, без reflection JSON.
- Windows x64, .NET SDK 10.0.405: `dotnet build TunnelTree.sln -c Debug` и `-c Release` — 0 ошибок, 0 предупреждений. `dotnet run --project tests/TunnelTree.Schema.Tests -c Debug/Release --no-build` — 338 PASS, включая 11 утверждений R030. `dotnet run --project tests/TunnelTree.Gui.Tests -c Debug/Release --no-build` — 28 PASS: сводка строки, редактор, отказ неверного домена, копирование по строкам, `+ List` и сохранение прежних правил. `scripts/Publish-NativeAot.ps1` — публикация win-x64 успешна, `--native-aot-check` завершился кодом 0. Предупреждения IL2026/IL3050 относятся к уже существующим `JsonArray.Add<JsonObject>` в Core, не к новым окнам. Реальный VPN, TUN и нативный буфер обмена пользовательского Windows не проверялись. Первый параллельный Debug-прогон консольных тестов остановился на занятом `sing-box.exe`; повторный последовательный прогон прошёл.

### Дополнение: формат Throne и модальные окна (25.12.2026)

- Вставка списка Throne завершалась `unknown prefix 'processName'`: парсер знал только `domain`/`suffix`/`ip`/`process`/`path`. `RoutingValueText` теперь принимает без учёта регистра `domainSuffix`/`domain_suffix`, `ipCidr`/`ip_cidr`, `processName`/`process_name`, `processPath`/`process_path`. Префикс по-прежнему отделяется первым двоеточием, поэтому `processPath:C:\...` и `ip:2001:db8::1` сохраняют значение целиком. Строка вида `C:\...` без префикса разбирается как путь процесса, а не как префикс `C`.
- Одиночный IPv4 без маски записывается с `/32`, IPv6 — с `/128`. Уже заданный CIDR не меняется. Пустые строки и краевые пробелы пропускаются. Неизвестный префикс или неверное значение дают сообщение с номером строки; `TryParseMixedList`/`TryCreateRules` не возвращают частично разобранный набор. Подсказка Add list указывает совместимость с Throne. Модель `VpnRouteRule`, JSON и `SingBoxConfigBuilder` не менялись. Редактор Values по-прежнему принимает адрес без маски, как и раньше.
- Модальные окна `SettingsWindow`, `ConnectionEditorWindow`, `RoutingEditorWindow`, `RoutingListEditorWindow`, `RoutingValuesEditorWindow`, `TextPromptWindow` и `ConfirmWindow` получили `ShowInTaskbar=false`. Они по-прежнему открываются через `ShowDialog(owner)`; подтверждение WireGuard и редакторы значений/списка используют фактическое родительское окно. `MainWindow`, немодальные `DiagnosticsWindow` и `SchemaInspectorWindow` оставлены с кнопкой на панели задач. Общий базовый класс окон не вводился.
- Windows x64, .NET SDK 10.0.405: `dotnet build TunnelTree.sln -c Debug` и `-c Release` — 0 ошибок, 0 предупреждений. `dotnet run --project tests/TunnelTree.Schema.Tests -c Debug --no-build` — 346 PASS. `dotnet run --project tests/TunnelTree.Gui.Tests -c Debug --no-build` — 39 PASS: повторное открытие списка, Cancel Add list и Routing, Throne-префиксы в GUI, `ShowInTaskbar` и owner вложенных окон. `scripts/Publish-NativeAot.ps1` — публикация и `--native-aot-check` успешны. Фактическое отсутствие второй кнопки TunnelTree на панели задач Windows и возврат фокуса после закрытия диалога в живом сеансе не проверялись.

### Дополнение: текстовое редактирование правил и групп (25.12.2026)

- `RoutingValuesEditorWindow` редактирует одно правило текстом: обычные значения выбранного типа и строки с префиксами. Префикс, включая Throne-алиасы, задаёт тип автоматически; ComboBox позволяет выбрать тип вручную. Смешанные типы в одном правиле отклоняются. Приоритет, выход и Enabled остаются полями визуальной строки.
- У группы кнопки `Text`/`Visual`. Простой текст — смешанный список `domain:`/`suffix:`/`ip:`/`process:`/`path:`; одинаковые типы собираются в одно правило, разные типы не объединяются. Новые правила простого списка получают выбранный выход по умолчанию. Если в группе разные выходы, приоритеты, выключенные правила, повтор одного типа или приоритеты не равны 10, 20, 30…, показывается расширенный формат `# kind=… priority=… enabled=… target=…`. Разбор расширенного текста восстанавливает `VpnRouteRule` без потери порядка и метаданных.
- `+ Group from text` создаёт группу сразу в текстовом режиме. `+ List` и `+ Rule` используют тот же `RoutingValueText`. `+ List` по-прежнему добавляет правила и не переписывает уже существующие. Apply/Visual заменяют правила группы только после успешного разбора; ошибка оставляет исходный черновик. Cancel text возвращает снимок на момент входа в текстовый режим. Модель хранения, `SingBoxConfigBuilder` и генерация sing-box не менялись.
- Windows x64, .NET SDK 10.0.405: `dotnet build TunnelTree.sln -c Debug` и `-c Release` — 0 ошибок, 0 предупреждений. `dotnet run --project tests/TunnelTree.Schema.Tests -c Debug/Release --no-build` — 372 PASS, включая round-trip простого списка и группы с разными выходами, приоритетами и Enabled. `dotnet run --project tests/TunnelTree.Gui.Tests -c Debug/Release --no-build` — 53 PASS: расширенный текст группы, отказ неверного Apply, Cancel text, автоопределение `processName:` и сохранение после Visual. Native AOT publish в этом шаге не выполнялся. Живой GUI и нативный буфер обмена пользовательского Windows не проверялись.

## R031 — вкладка активных соединений Connections (25.12.2026)

- Источник данных — тот же аутентифицированный loopback `GET /connections`, который уже вызывает `SingBoxProcessManager.GetTrafficAsync` примерно раз в секунду. `SingBoxTrafficAccumulator.Apply` разбирает массив `connections` вместе со счётчиками профиля; второй HTTP-клиент и отдельный таймер не добавлялись. Архитектура процессов, генератор конфигурации и правила маршрутизации не менялись.
- По исходникам sing-box 1.15.0-beta.4 (`experimental/clashapi/connections.go`, `common/trafficcontrol/tracker.go`) запись содержит `id`, `upload`, `download`, `start`, `chains`, `rule`, `rulePayload` и `metadata` (`network`, `host`, `sourceIP`/`destinationIP`, порты, `processPath`). Отдельного поля имени процесса в этой версии нет: имя берётся из пути, если путь действительно похож на путь; числовой идентификатор пользователя не выдаётся за имя процесса. `rulePayload` в этой версии ядра сериализуется пустой строкой и тогда показывается как Unknown. DNS-потоки Clash API в снимок не включает. Это список отслеживаемых TCP/UDP соединений, а не полный L3-трафик, включая отдельные ICMP-пакеты.
- `chains` в Clash API развёрнут относительно `OutboundChain`: первый тег — выбранный выход. В таблице выходной узел — этот тег, полная цепочка показывается в порядке прохождения после сопоставления тегов `node-<sha256>` с именами подключений профиля. Теги `tt-route-direct` и `direct` отображаются как Direct. Неизвестные теги не подменяются выдуманными именами. Detour-предки, которых нет в `chains`, в цепочку не дописываются.
- Скорость соединения считается по разнице `upload`/`download` за фактический монотонный интервал между успешными снимками. Первое наблюдение скорости не даёт. Ключ строки — ProfileId + ConnectionId, поэтому одинаковый Clash id в двух профилях не сливается. Успешный снимок без соединения удаляет строку. Ошибка API помечает снимок устаревшим и сохраняет последние успешные строки. Остановка профиля убирает только его соединения.
- GUI: отдельная вкладка Connections, виртуализированный `ListBox`, фильтр профилей, поиск, сортировка по столбцам, Live/Pause, копирование подробностей и счётчик. Пока вкладка скрыта или включена пауза, таблица не перестраивается каждую секунду; сбор статистики профилей и узлов продолжается. Принудительное закрытие соединений не реализовывалось. Новых NuGet-зависимостей нет; разбор JSON идёт через `JsonDocument`.
- Windows x64, .NET SDK 10.0.405: `dotnet build TunnelTree.sln -c Debug` и `-c Release` — 0 ошибок, 0 предупреждений. Первый полный Debug-прогон консольных тестов остановился на занятом `sing-box.exe`; повторный последовательный прогон прошёл. `dotnet run --project tests/TunnelTree.Schema.Tests -c Debug/Release --no-build` — 359 PASS, включая 13 утверждений R031 (в `--r031` отдельно 15 PASS вместе с проверками NativeAOT self-check). `dotnet run --project tests/TunnelTree.Gui.Tests -c Debug/Release --no-build` — 46 PASS: скрытая вкладка не строит таблицу, открытие показывает сопоставленные имена, пауза сохраняет строку и выделение, Copy отдаёт идентификатор соединения. Native AOT publish в этой задаче не выполнялся. Живой пользовательский GUI, реальный VPN и полнота Clash API на TUN не проверялись.

## R032 — DNS Strategy профиля (25.12.2026)

- Причина задачи: в режиме TUN ChatGPT и Яндекс работают через IPv4, а через IPv6 возвращают Connection reset; DNS при этом выдаёт AAAA. Автоматически менять адреса TUN, WireGuard и правила маршрутизации не требовалось.
- Поддержка проверена по закреплённому ядру, не по памяти. `sing-box version`: 1.15.0-beta.4, Windows amd64, revision `cabe4b2386ce26fac20e9309bc1e59d45e84170d`. Во встроенной схеме `dns.strategy` ссылается на `DomainStrategy` со значениями `""`, `as_is`, `prefer_ipv4`, `prefer_ipv6`, `ipv4_only`, `ipv6_only`. Документация той же линейки описывает `strategy` как default domain strategy: `prefer_ipv4`, `prefer_ipv6`, `ipv4_only`, `ipv6_only`. Пустая строка и `as_is` в редактор не вынесены.
- Профиль хранит необязательное `dnsStrategy`. Отсутствие поля, пустая строка и `default` означают Default. Неизвестное значение отклоняется при чтении. Default не пишет `dnsStrategy` в каталог и не добавляет `dns.strategy` в runtime JSON. Остальные четыре значения попадают в TUN-секцию `dns`. Прокси-режим секцию `dns` по-прежнему не создаёт.
- Генератор не трогает `inbounds[].address` TUN, поля WireGuard endpoint и `route.rules`/`route.final`. Runtime policy принимает только известные значения `strategy` и по-прежнему отвергает прочие DNS-поля.
- GUI: ComboBox в панели выбранного профиля. Переименование, правка дерева и сохранение Routing сохраняют стратегию. Сериализация — `JsonNode`, без reflection.
- Windows x64, .NET SDK 10.0.405: `dotnet build TunnelTree.sln -c Debug` и `-c Release` — 0 ошибок, 0 предупреждений. `dotnet run --project tests/TunnelTree.Schema.Tests -c Debug/Release --no-build` — 404 PASS, включая генерацию всех пяти вариантов, совместимость старого профиля, неизменность TUN/WireGuard/маршрутов и `sing-box check` 1.15.0-beta.4 для Default и четырёх стратегий (ExitCode=0). `dotnet run --project tests/TunnelTree.Gui.Tests -c Debug/Release --no-build` — 56 PASS: Default в редакторе, сохранение `ipv4_only`, возврат к Default.
- `scripts/Publish-NativeAot.ps1` не смог перезаписать `artifacts/publish/native-aot/win-x64/TunnelTree.App.exe`: файл держал уже запущенный процесс PID 15928. Публикация в `artifacts/publish/native-aot/win-x64-r032` успешна, `--native-aot-check` завершился кодом 0. Предупреждения IL2026/IL3050 относятся к уже существующим `JsonArray.Add<JsonObject>`.
- Реальный TUN, ответы ChatGPT/Яндекса и фактическое отсутствие AAAA после `ipv4_only` не проверялись. `sing-box check` подтверждает принятие поля ядром, не поведение DNS на живом трафике.

## R033 — системный трей Windows (25.12.2026)

- Настройки трея хранятся в `settings.json` как объект `tray`. Отсутствие секции или отдельных полей даёт значения по умолчанию: Minimize to tray и Close to tray включены, Start minimized и Start with Windows выключены. Формат settings остаётся версии 2; файлы v1 читаются как раньше.
- Значок трея создаётся штатным Avalonia `TrayIcon` с `NativeMenu`. Список профилей и доступность Start/Stop/Restart пересчитываются при `NativeMenu.NeedsUpdate`, без отдельного таймера. Состояние и tooltip обновляются по уже существующим событиям процесса и тику статистики трафика; новый опрос Clash API не добавлялся.
- Цвет значка: серый — все профили остановлены, зелёный — есть Running, жёлтый — Starting/Stopping, красный — Failed. Running по-прежнему означает живой процесс, не подтверждённый туннель. Tooltip собирается из имени приложения, сводного состояния, активных профилей и уже посчитанных суммарных Total/Speed; строка ограничена 127 символами из-за ограничения области уведомлений Windows.
- Скрытие и закрытие главного окна при включённых настройках трея не вызывают `StopOwnedProcessesAsync`. File → Exit, пункт Exit трея, `CloseReason.OSShutdown` и `ShutdownRequested` завершают приложение и останавливают собственные процессы. Системный прокси Windows приложение по-прежнему не меняет, поэтому отдельного восстановления параметров прокси нет.
- Один экземпляр на сеанс пользователя: mutex `Local\TunnelTree.App.SingleInstance` и событие активации. Повторный запуск сигналит первому процессу и завершается. `--native-aot-check` mutex не берёт.
- Автозапуск: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, значение `TunnelTree`, путь текущего `Environment.ProcessPath` в кавычках. Права администратора не требуются. Автозапуск не вызывает Connect. TUN по-прежнему проверяет elevation и не обходит UAC.
- Windows x64, .NET SDK 10.0.405: `dotnet build TunnelTree.sln -c Debug` и `-c Release` — 0 ошибок, 0 предупреждений. `dotnet run --project tests/TunnelTree.Schema.Tests -c Debug/Release --no-build` — 434 PASS. `dotnet run --project tests/TunnelTree.Gui.Tests -c Debug/Release --no-build` — 62 PASS: скрытие в трей не переводит ViewModel в shutdown, Close скрывает окно, восстановление сохраняет тот же DataContext и выбранный профиль, в Settings видны четыре флажка трея.
- `scripts/Publish-NativeAot.ps1` не смог перезаписать `artifacts/publish/native-aot/win-x64/TunnelTree.App.exe`: файл держал уже запущенный процесс PID 24224. Публикация в `artifacts/publish/native-aot/win-x64-r033` успешна, `--native-aot-check` завершился кодом 0. Предупреждения IL2026/IL3050 относятся к уже существующим `JsonArray.Add<JsonObject>`.
- Живой системный трей Windows, TUN при скрытом окне, автозапуск после входа в систему и завершение сеанса не проверялись. Headless GUI и консольные тесты не заменяют эту проверку.

## R034 — локализация интерфейса (25.12.2026)

- Строки интерфейса лежат в `src/TunnelTree.App/Resources/Strings.resx` и `Strings.ru.resx` (по 614 ключей). Класс ресурсов генерирует MSBuild (`MSBuild:Compile`, публичный `TunnelTree.App.Resources.Strings`). `LocalizationService` выбирает `system`/`en`/`ru`, ставит `Strings.Culture` и культуры потока и вызывает `Loc.Current.Refresh()`. AXAML читает строки через `{Binding [Key], Source={x:Static l:Loc.Current}}`.
- Поле настроек `language` сохранено. Новая установка пишет `system`. Значения `en-US` и `ru-RU` нормализуются в `en` и `ru`. Отсутствующее или неизвестное значение становится `system`. Неподдерживаемый язык ОС даёт английский. Каталог подписей схемы (`Localization/en-US.json`, `ru-RU.json`) выбирается по уже разрешённой культуре интерфейса.
- Смена языка не вызывает `SingBoxProcessManager`, не останавливает процессы и не меняет системный прокси. Открытое главное окно обновляет подписи; окна маршрутизации, WireGuard, диагностики и инспектора подписаны на `LanguageChanged` и перерисовывают подписи из уже существующего черновика.
- Windows x64, .NET SDK 10.0.405: `dotnet build TunnelTree.sln -c Debug` и `-c Release` — 0 ошибок, 0 предупреждений. `dotnet run --project tests/TunnelTree.Schema.Tests -c Debug/Release --no-build` — 456 PASS, включая полноту 614/614 ключей, пустые строки и плейсхолдеры. `dotnet run --project tests/TunnelTree.Gui.Tests -c Debug/Release --no-build` — 65 PASS, включая смену языка на открытом главном окне и список Language.
- Native AOT: стандартный `artifacts/publish/native-aot/win-x64/TunnelTree.App.exe` не перезаписывался, его держал уже запущенный процесс PID 1516. Публикация в `artifacts/publish/native-aot/win-x64-r034` завершилась успешно. Управляемой `TunnelTree.App.dll` в каталоге нет. Рядом есть `ru/TunnelTree.App.resources.dll`. `--native-aot-check` завершился кодом 0 и проверил английскую и русскую строку `Common_Save`. Предупреждения IL2026/IL3050 — прежние `JsonArray.Add<JsonObject>` в Core.
- Живой английский и русский интерфейс, обрезка длинных русских подписей, трей Windows и нативная сборка глазами не проверялись. Сообщения ядра sing-box и не сопоставленные технические исключения Core остаются на языке источника.


## R035–R039 — первый этап переработки форм

- База: develop `5c34228` (R034), отдельная ветка `feature/ui-redesign`. Изменения только в слое App, UI-ресурсах, GUI-регрессиях, документации и триггере CI. Модель хранения, Core, генератор и сетевые менеджеры не менялись.
- Отдельные мониторинг, каталог и модальный редактор профиля используют исходный MainViewModel и команды. В редакторе изменения сохраняются сразу; Close не является Cancel. Вложенные диалоги получают редактор как owner.
- Топология: Canvas с раскладкой по листьям, стабильными карточками на экземпляр VpnNode, полным путём и направлением родитель → ребёнок. Опрос остаётся исходным; обновления свойств меняют текст и статические RX/TX-нити без пересоздания схемы. Нити — только оценочный логический трафик: нет измерения физических WG-интерфейсов. Серый не означает ошибку.
- Генератор UI-ресурсов: 627 ключей в каждом RESX, схема и её переводы не изменялись. Локально проверена корректность XML и наличие ключей новых AXAML. SDK .NET отсутствует в текущей среде, сборки и GUI-тесты здесь не запускались. Windows CI настроен на ветку redesign; результат требуется проверить отдельно.

- Windows CI исходного коммита `2e70e72`: [51764832337](https://github.com/grig27/TunnelTree/actions/runs/51764832337). Обычные Debug/Release: 0 ошибок и предупреждений, 460 PASS консольных и 72 PASS headless GUI в каждом. Проверены независимый выбор каталога, повторное использование записи каталога в топологии, полный путь, отдельная модальная форма профиля и обновление карточек без перестройки. Native AOT publish и self-test успешно завершены; прежние IL2026/IL3050 в Core сохранились. [Артефакт win-x64](https://github.com/grig27/TunnelTree/actions/runs/51764832337/artifacts/17839684073). Фактический Windows GUI и реальный TUN не запускались.

## R040 — удаление ветвей с правилами маршрутизации

- Причина: DeleteNode удалял узлы, но сохранял прежний `VpnRoutingPlan`; `TunnelTreeConfigurationStorage.Save` отклонял неизвестные ID выходов, в том числе у выключенных правил. Теперь отдельный план удаления учитывает всё поддерево по ID экземпляра. Для затронутых правил можно явно выбрать оставшийся выход или удалить правила; если затронут final, новый final выбирается явно в любом случае. Никакого автоматического перехода на Direct. Удаление и маршрутизация записываются одним сохранением. Остальные правила, приоритеты, DNS strategy и каталог сохраняются.
- Добавлена GUI-регрессия через карточки топологии и диалоги: отмена, простое удаление, удаление каскада с переназначением (включая отключённые правила и final), удаление затронутых правил. 634/634 ключей UI-ресурсов проверены локально. SDK в текущей среде отсутствует; результат Windows CI ещё не подтверждён.
- [Windows CI 51767576322](https://github.com/grig27/TunnelTree/actions/runs/51767576322), коммит `7eb165e`: Debug/Release — 0 ошибок/предупреждений; 460 PASS консольных и 100 PASS headless GUI в каждой конфигурации. Все новые сценарии удаления прошли. Native AOT publish/self-test успешны; прежние IL2026/IL3050 в Core сохранились. [Артефакт win-x64](https://github.com/grig27/TunnelTree/actions/runs/51767576322/artifacts/17841356827). Фактический Windows GUI и TUN не запускались.

## R041 — направление детура и редактор каскада

- Анализ: `SingBoxConfigBuilder.Build` обходит дерево, присваивает дочернему экземпляру `detour = parentTag`, корневому удаляет detour; `SingBoxRuntimePolicy.BuildRuntime` этого не меняет. Предоставленный пользователем JSON содержит обратную связь и два экземпляра одной записи WireGuard. Из кода не установлено, что генератор меняет порядок. Отдельно проверяется GUI со строго различными тестовыми подключениями.
- Явно подписаны транспорт и новый выход, результирующая цепочка. Команда переноса сохраняет ID узла/поддерева и маршрутизацию, исключает все узлы собственной ветви из вариантов нового родителя. Повторное добавление той же записи WireGuard в одном профиле требует подтверждения (предупреждение, не универсальная проверка одинаковых ключей в разных записях). Формат хранения, Core, настройки ядра не менялись.
- Добавлены headless-сценарии: выбор разных записей/родителя, добавление, перенос существующего выхода с правилами, защита от невольного дублирования, отмена, проверка полного TUN JSON. Только тестовые адреса; процессы VPN не запускаются. Локально 644/644 ключей UI и валидный AXAML. Windows CI ожидается.
- [Windows CI 51774452025](https://github.com/grig27/TunnelTree/actions/runs/51774452025), коммит `251919a`: Debug/Release — 0 ошибок/предупреждений, 460 PASS консольных и 118 PASS headless GUI в каждом. GUI проверил независимый выбор каталога и транспорта, цепочку AMS → SG, ровно два endpoint, правильные detour/final и отдельные правила, перенос с сохранением ID/DNS, отмену и предупреждение повторного WireGuard. Native AOT publish/self-test успешны; [артефакт win-x64](https://github.com/grig27/TunnelTree/actions/runs/51774452025/artifacts/17844128782). Реальное подключение и прохождение трафика не проверялись.

## R042 — установка ядра и portable-релизы (26.12.2026)

- База: feature/ui-redesign, a2850a3. Core, VPN-модель и маршрутизация не изменены. Общий manifest `scripts/engine-package.json` сохраняет проверенный 1.15.0-beta.4 и исходную SHA-256 без обновления ядра/схемы.
- EngineInstaller использует HttpClient, SHA256, проверку путей ZIP, временную папку, `sing-box version` и перенос каталогов с резервной копией. Явный пользовательский выбор; нет автоматической смены версии или скачивания при найденном ядре. Windows x64. Проверка upstream только информационная.
- Build-Release.ps1 публикует в отдельный новый stage, проверяет содержимое ZIP, делает полный и минимальный комплекты и SHA256SUMS. Сохраняет upstream-файлы, добавляет текст GPL-3 и указание точной версии/источника. GitHub Actions публикует при теге v*, ручной запуск только создаёт артефакты.
- Добавлены тесты manifest/точного version, SHA-256 mismatch, распаковки, отката и сохранения резервной папки, запрета traversal; отдельный CI smoke скачивает оригинальный архив в временную папку и вызывает только version. NativeAOT self-check проверяет встроенный manifest без сети.
- Текущая среда Linux без dotnet и PowerShell; Windows-сборку, настоящий скачанный ZIP, GUI и самопроверку релиза здесь не запускали. Локально: генератор ресурсов — 665/665 ключей, проверка XML/RESX/YAML, ключей и плейсхолдеров успешна. Окончательная проверка — Windows CI. Тег релиза не создан.

- [Windows CI 51914437988](https://github.com/grig27/TunnelTree/actions/runs/51914437988), коммит `6d1f9ee`: обе задачи успешны. Debug/Release 0 ошибок, 0 предупреждений, 463 PASS консольных и 118 PASS headless GUI в каждой конфигурации; отдельный тест успешно загрузил, проверил и установил официальный sing-box 1.15.0-beta.4 в временную папку. NativeAOT самопроверка и упаковка minimal/full ZIP, SHA256SUMS успешны. [Артефакт с обоими ZIP](https://github.com/grig27/TunnelTree/actions/runs/51914437988/artifacts/17899140838). AOT предупреждения IL2026/IL3050 по прежним JsonArray.Add в Core остались; Setup-SingBox сообщает отличие Windows schema от закреплённого snapshot, схема не импортировалась. Живой GUI диалога, переустановка на пользовательском стенде и реальный VPN не проверены. Публикация GitHub Release ещё не запускалась (нет тега).

## R043 — восстановление окна из трея (26.12.2026)

- Пользователь сообщил: окно сразу сворачивается, значок в трее есть, нажатие не восстанавливает. По исходникам обнаружены: постоянный обработчик Opened со StartMinimized плюс второй отложенный HideToTray; Show до сброса Minimized; требование двух Clicked событий; индексы NativeMenuItem после фильтрации разделителей. Без журнала проблемного запуска точную первичную причину на машине пользователя не установили.
- ConfigureStartup потребляет настройки первого запуска один раз; регистрация трея обязательна для скрытия, восстановление отменяет отложенный hide. Нормализация WindowState до Show, защита от реентерабельного сворачивания, активация текущего модального диалога, одиночный клик. События скрытия/восстановления пишутся в журнал. Профили, sing-box, настройки и маршрутизация не менялись.
- Новые headless-проверки: фактический startup handler, первый hide, повторное восстановление, скрытый Minimized, отсутствие трея, открытый диалог engine setup. Реальная Windows notification area и пользовательский экземпляр требуют ручной проверки.
- Проверка сборки — Windows CI; локальная среда текущей задачи не используется для запуска VPN.

- [Windows CI 51916866392](https://github.com/grig27/TunnelTree/actions/runs/51916866392) на коммите `a20318c`: Debug/Release 0 ошибок/предупреждений; 463 PASS консольных, 127 PASS headless GUI в каждой конфигурации. Девять новых GUI-проверок, включая повторное открытие и диалог, пройдены. NativeAOT self-check, упаковка minimal/full ZIP, загрузка оригинального ядра успешны. [Артефакт](https://github.com/grig27/TunnelTree/actions/runs/51916866392/artifacts/17900102177). Реальное восстановление с Windows shell нужно проверить на компьютере пользователя. Теги не изменяли.


## R044 — DNS WireGuard и источники DNS (26.12.2026)

- Предыдущий WireGuardIni.Build явно отбрасывал DNS; domain_resolver передавался как необработанный IP, хотя sing-box требует ссылку на DNS-сервер. wg-quick DNS и dialer domain_resolver имеют разные назначения. [Dial Fields](https://sing-box.sagernet.org/configuration/shared/dial/), [UDP DNS](https://sing-box.sagernet.org/configuration/dns/server/udp/), [DNS Rule Action](https://sing-box.sagernet.org/configuration/dns/rule_action/).
- DNS из INI сохраняется в каталоге, не является полем endpoint. Источник прикладного DNS TUN выбирается отдельно от маршрутизации обычного трафика; null сохраняет прежнюю политику, node:ID выбирает экземпляр WG, split проецирует активные доменные правила в dns.rules. Выбор DNS Strategy остаётся независимым. DNS-серверы с недоступными AllowedIPs не выбираются молча; при удалении выбранного узла выбор сбрасывается. DNS search suffix и автоматический fallback не реализованы.
- Явный IP в domain_resolver создаёт именованный UDP-резолвер для underlay; его detour у дочернего узла — родитель, не собственный WG. При IP, доступном только внутри самого WG, нужно удалить это поле и использовать прямой bootstrap. Proxy не перехватывает DNS приложений.
- Добавлены регрессии INI, сериализации, выбора в GUI, проверки ссылок/JSON закреплённым движком. Локально .NET SDK отсутствует; Windows CI и реальный обмен DNS пока не подтверждены.


## R045 — системный DNS и редактирование работающей сессии (28.12.2026)

- Источник общего DNS и bootstrap независимы. Автоматический DNS — снимок DNS активного сетевого интерфейса до старта, приоритет системного IPv4-маршрута Windows (GetBestInterface) и шлюза, исключение собственного TUN. После старта мониторинг старается сохранить предыдущий underlay, если лучший маршрут ведёт в TUN. Не выполняет сетевых запросов для определения интерфейса. Используется первый допустимый адрес; локальный DNS-стаб, scoped IPv6, fallback нескольких DNS и многоинтерфейсные/NRPT-политики Windows не воспроизводятся полностью.
- Общий автоматический/ручной прямой DNS имеет тег tt-dns-direct, без detour; legacy tt-dns-tunnel остаётся привязан к выходу по умолчанию. Bootstrap не использует VPN; Split DNS сохраняет приоритет доменных правил и detour на выбранный WG. При отсутствии пригодного системного DNS — явная ошибка, не подмена на публичный сервер.
- Изменения сохранённого профиля, каталога и глобальных параметров не перезаписывают конфигурацию запущенного процесса. Снимок хранит исходный JSON, теги, имена узлов, порты и движок. Pending вычисляется по эффективному JSON, выбранному движку и порту. Сравнение выполняется при сохранении или изменении сети, не при каждом измерении трафика.
- Переподключение явно запрашивается пользователем, проверяет новый JSON закреплённым движком до остановки старого процесса и проверяет, не изменились ли сохранённые настройки за время check. Если после остановки сеть изменилась или новый процесс не запустился, автоматического отката пока нет.
- Регрессии R045: старые/новые DNS настройки, смена underlay, отсутствие DNS, Proxy без DNS, прямой/туннельный DNS, Split DNS, неизменность снимка и повторное сравнение после отмены. Headless UI проверяет DNS tab и при наличии ядра реальную локальную proxy-сессию (без TUN и сетевого трафика). XML и генерация локализации проверены локально; компиляция и живой TUN пока не подтверждены.

- [Windows CI 52244517682](https://github.com/grig27/TunnelTree/actions/runs/52244517682) на коммите `6c32bfd`: Debug/Release без ошибок и предупреждений, 510 консольных PASS и 141 headless GUI PASS в каждой конфигурации; 3 проверки загрузки ядра. GUI реально запустил локальный sing-box proxy, подтвердил сохранение настроек при работающем процессе, неизменность активного JSON/порта, сброс pending при отмене изменений, переподключение и остановку. NativeAOT и упаковка [portable ZIP](https://github.com/grig27/TunnelTree/actions/runs/52244517682/artifacts/18029551831) прошли. Прежние IL2026/IL3050 и предупреждение о несовпадении Windows schema со snapshot остались. Реальный TUN и переключение сетей не тестировались.
