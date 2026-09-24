# GXBRIEL_ZAPRET — Current Storage & Architecture Audit (Stage A)
**Дата проведения:** 2026-09-24  
**Версия спецификации:** MASTER ТЗ v2  
**Статус этапа:** STAGE A COMPLETE / BASELINE ESTABLISHED

---

## 1. Введение и цели аудита

Главная цель аудита — инвентаризация всех точек файлового ввода-вывода, структур данных, внешних зависимостей и выявление всех привязок к каталогу разработки (`ProjectRoot`). 

### Ключевое правило архитектуры GX:
1. **EXE (`GXBRIEL_ZAPRET.exe`)** — полностью самодостаточный исполняемый файл. Содержит код программы, встроенные factory-стратегии, seed-списки, манифест движка, UI-ресурсы и встроенный runtime. EXE является immutable и никогда не пишет сам в себя.
2. **`%LOCALAPPDATA%\GXBRIEL_ZAPRET\`** — память программы (пользовательские настройки, состояние сетей, проверенные WORK/BROKEN профили, история автоподбора, Discovery, пользовательские списки).
3. **`%ProgramData%\GXBRIEL_ZAPRET\runtime\`** — управляемый изолированный runtime для нативных бинарных компонентов (`winws2.exe`, `WinDivert.dll`, `WinDivert64.sys`, `lua/*.lua`, `files/*`, `windivert.filter/*`). Извлекается программой автоматически при первом запуске или обновлении версий. Никаких ручных копирований.

---

## 2. Полный реестр каталогов и компонентов репозитория

| Каталог / Файл | Назначение | Кто читает | Кто записывает | Мутабельность | Нужен пользователю | Нужен runtime | Текущее расположение | Целевое архитектурное расположение |
|---|---|---|---|---|---|---|---|---|
| **`config/`** (17 файлов) | Устаревшие файлы состояния старого PowerShell CLI (`autostart-state.json`, `events.jsonl`, `managed-winws-options.txt`, `profiles-by-network.json`) | Старый PS-движок (`services/*.ps1`) | Старый PS-движок | Mutable | Нет (legacy CLI) | Нет | `<repo>\config\` | **Архив / Удаление из prod**. Все актуальные настройки перенесены в `%LOCALAPPDATA%\GXBRIEL_ZAPRET\config\settings.json` и `discovery-targets.json`. |
| **`core/`** (435 файлов) | Устаревшие нативные бинарники zapret v1 / v2 (`cygwin1.dll`, `nfqws.exe`, `winws.exe`, `blockcheck.cmd`, старые бинарные блобы) | Старый PS-движок | Ручная распаковка | Immutable | Нет | Нет (устарели) | `<repo>\core\` | **Архив**. Актуальный zapret2 runtime управляется через встроенные ресурсы / `%ProgramData%\GXBRIEL_ZAPRET\runtime\`. |
| **`services/`** (7 файлов) | PowerShell модули управления CLI (`control-center.ps1`, `gx-base-source.ps1`, `gx-core.psm1`, темы терминала) | Старый PS-движок | Не перезаписывается | Immutable | Нет | Нет | `<repo>\services\` | **Архив / CLI tools**. Для C# Single-EXE не требуется. |
| **`tools/`** (11 файлов) | Инструменты сборки и скрипты обслуживания (`build-ui-release.ps1`, `update-lists.ps1`, `import-blitzfix.ps1`) | Разработчик / CI | Разработчик | Immutable | Нет | Нет | `<repo>\tools\` | **Dev / Build tools only**. В релизный EXE не попадают. |
| **`diagnostics/`** (4 файла) | Диагностические PS-скрипты (`gx-strict.ps1`, `network-probes.ps1`) | Разработчик | Логи | Immutable | Нет | Нет | `<repo>\diagnostics\` | **Dev tools only**. Вся диагностика перенесена в C# (`DiagnosticsService`, `NetProbe`). |
| **`utils/`** (3 файла) | Вспомогательные файлы тестовых проверок | Разработчик | Разработчик | Immutable | Нет | Нет | `<repo>\utils\` | **Dev tools only**. |
| **`BlitzFix/`** (159 файлов) | Спарсенные дампы сетевой активности процессов (Discord, LeagueClient, Rockstar, TCPView) | `HostlistService`, `LiveCaptureService` | Разработчик / Live Capture | Mutable (при захвате) | Нет | Опционально (offline seed) | `<repo>\BlitzFix\` | **Seed-знания встраиваются в EXE / `%LOCALAPPDATA%\GXBRIEL_ZAPRET\discovery\`**. Живые дампы сохраняются в `%LOCALAPPDATA%\GXBRIEL_ZAPRET\cache\blitzfix\`. |
| **`profiles/lists/`** | Исходные списки доменов и IP (`list-discord.txt`, `list-youtube.txt`, `list-general.txt`, `list-lol.txt`, `ipset-discord.txt`, `list-exclude.txt`) | `HostlistService`, `PresetService` | `HostlistService` (при обновлении) | Mutable | Да (редактирование) | Да | `<repo>\profiles\lists\` | **Встроенные seed-списки в EXE + `%LOCALAPPDATA%\GXBRIEL_ZAPRET\lists\`**. Директория репозитория больше не опрашивается. |
| **`profiles/work/`** | Исторические .bat-профили с подтверждённым статусом WORK (`general (ALT).bat`, `general (ALT11).bat` и др.) | `PresetService` | `PresetService` | Mutable | Нет | Да (как источник стратегий) | `<repo>\profiles\work\` | **`%LOCALAPPDATA%\GXBRIEL_ZAPRET\strategies\user\` и `networks\`.** Заводские комбинации вшиты в `PresetService.BuiltIns()` и `ComboStrategyCatalog`. |
| **`profiles/broken/`** | Профили без доказанной работоспособности | `PresetService` | `PresetService` | Mutable | Нет | Нет | `<repo>\profiles\broken\` | **`%LOCALAPPDATA%\GXBRIEL_ZAPRET\strategies\`**. В чистом EXE не нужны как внешние файлы. |
| **`logs/`** | Логи консоли и отладки winws | Скрипты | Скрипты | Mutable | Пользователю (для отладки) | Нет | `<repo>\logs\` | **`%LOCALAPPDATA%\GXBRIEL_ZAPRET\logs\`**. |
| **`temp/` / `tmp/`** | Скриншоты и временные файлы тестов | Harness | Harness | Mutable | Нет | Нет | `<repo>\tmp\` | **`%LOCALAPPDATA%\GXBRIEL_ZAPRET\temp\`**. |
| **`artifacts/`** | Собранные релизы и дампы | Разработчик | `dotnet publish` | Mutable | Пользователю (релиз) | Нет | `<repo>\artifacts\` | **Выходная папка сборки**. |
| **`ui/GxbrielZapret/`** | Исходный код C# WPF .NET 9 приложения | Сборщик .NET | Разработчик | Source | Разработчику | Да | `<repo>\ui\GxbrielZapret\` | **Основной проект**. |

---

## 3. Аудит файлового I/O в C# кодовой базе

Проведен полный парсинг всех вызовов `File.*`, `Directory.*`, `FileStream`, `Path.*`, `Environment.*` в проекте `ui/GxbrielZapret`. Выявлено **224 вызова I/O операций** в 32 файлах.

### 3.1. Анализ по ключевым сервисам

#### `AppPaths.cs` (38 операций)
- **Текущее состояние:** Определяет `AppDataRoot` как `%LOCALAPPDATA%\GXBRIEL_ZAPRET` и `SystemRuntimeDir` как `%ProgramData%\GXBRIEL_ZAPRET\runtime`.
- **Проблема 1 (Уязвимость изоляции):** `FindProjectRoot()` выполняет поиск по родительским каталогам (`depth < 10`) в поисках `profiles/` или `GX_ENGINE.ps1`. Если EXE запущен внутри репозитория или рядом с ним, он привязывается к репозиторию. Если EXE запущен на чистой машине (`C:\GX_CLEAN_TEST\`), `ProjectRoot` становится равным `AppDataRoot`.
- **Проблема 2 (Отсутствие встроенного runtime):** `SeedBundledEngineIfMissing()` ищет нативные файлы `winws2.exe`, `WinDivert.dll`, `WinDivert64.sys` в `candidateSourceDirs`:
  - `AppDomain.CurrentDomain.BaseDirectory\engine`
  - `ProjectRoot\artifacts\GXBRIEL_ZAPRET-release\engine`
  - `ProjectRoot\engine`
  - `ProjectRoot\tools\engine`
  **На чистом ПК друга ни одной из этих папок нет!** В EXE эти бинарники не были упакованы в качестве Embedded Resource.
- **Решение:** Внедрить упаковку runtime-файлов в виде сжатого ресурса внутри сборки или автоматическое извлечение встроенного архива в `%ProgramData%\GXBRIEL_ZAPRET\runtime\`.

#### `PresetService.cs` (23 операции)
- **Текущее состояние:** 
  - Читает `profiles/work` и `profiles/broken` из `AppPaths.ProjectRoot`.
  - Затем считывает `BuiltIns()` (9 стратегий) и `ComboStrategyCatalog.All` (28 стратегий) — всего 37 стратегий.
  - Сохраняет пресеты пользователя в `AppPaths.PresetsFile` (`%LOCALAPPDATA%\GXBRIEL_ZAPRET\state\presets.json`) и канонические `.gxprofile.json` в `ProfilesWorkDir` и `ProfilesBrokenDir`.
- **Проблема:** Зависимость от сканирования `ProjectRoot/profiles/work` приводит к тому, что на машине разработчика 6 bat-файлов подгружаются как WORK, а на чистой машине друга `profiles/work` пуста, и все 37 стратегий оказываются в BROKEN ("unproven"), пока не будет запущен автоподбор.
- **Решение:** Полноценный `NetworkKnowledgeStore` в `%LOCALAPPDATA%\GXBRIEL_ZAPRET\networks\`. Каждая сеть хранит привязанные результаты тестирования (WORK / BROKEN / UNKNOWN) и лучшую стратегию. Исходные заводские стратегии загружаются напрямую из встроенного каталога (immutable).

#### `HostlistService.cs` (36 операций)
- **Текущее состояние:** 
  - Разрешает пути через `ResolveListFilePath(name)`, проверяя по очереди: `AppPaths.ListsDir`, `ListsUserDir`, `ListsKnownDir`, `ListsDiscoveredDir`, `ProfilesListsDir` (`ProjectRoot/profiles/lists`).
  - Имеет жестко закодированные в коде массивы: `DefaultYoutube`, `DefaultDiscord`, `DefaultGeneral`, `DefaultExclude`, `DefaultLol`.
  - При вызове `SeedDefaults()` создает `.txt` файлы в `AppPaths.ListsDir`.
- **Проблема 1:** Привязка к `ProfilesListsDir` (`ProjectRoot/profiles/lists/`) заставляет движок предпочитать файлы из репозитория файлам в `AppData`, если репозиторий найден.
- **Проблема 2:** Не реализована концепция List Compiler:
  `Builtin + Discovered + User - Excludes -> Runtime TXT`.
  Сейчас запись в custom list или discovery пишет прямо в `list-<name>.txt` или создаёт неструктурированный `.txt`.
- **Решение:** Единый компилятор списков: source-of-truth хранится в `%LOCALAPPDATA%\GXBRIEL_ZAPRET\lists\` (`user`, `discovered`, `excludes`), а runtime TXT/IPSET, непосредственно используемые `winws2`, генерируются в `%ProgramData%\GXBRIEL_ZAPRET\runtime\lists\`. Никаких чтений из репозитория.

#### `DiscoveryService.cs` (12 операций) и `LiveCaptureService.cs` (10 операций)
- **Текущее состояние:**
  - `DiscoveryService` хранит цели в `%LOCALAPPDATA%\GXBRIEL_ZAPRET\config\discovery-targets.json`.
  - `LiveCaptureService` ищет `tcpvcon.exe` в `BlitzFixDir` (`ProjectRoot/BlitzFix/TCPView/tcpvcon64.exe`). Если `tcpvcon` не найден, использует fallback на `IPGlobalProperties.GetActiveTcpConnections()` и чтение DNS-кэша (`dnsapi.dll` / `ipconfig /displaydns`).
- **Проблема:** Зависимость от внешней утилиты `tcpvcon64.exe` в папке `BlitzFix`. Если EXE запущен отдельно, внешний захват через tcpvcon не работает, работает только нативный сканер сокетов и DNS-кэш.
- **Решение:** Включить базовый захват сетевых соединений через нативные Win32 API (`GetExtendedTcpTable`, `GetExtendedUdpTable`) в C# без необходимости внешних бинарников sysinternals, либо встроить микро-утилиту в управляемый runtime.

#### `AutostartService.cs` (9 операций)
- **Текущее состояние:** Создает задачу в Task Scheduler через `schtasks.exe /Create /TN "GXBRIEL_ZAPRET Autostart" /TR "\"<ExePath>\" --tray" /SC ONLOGON /RL HIGHEST /F`.
- **Проблема в UX:** В `App.xaml.cs` при старте с аргументом `--tray` окно создаётся и вызывается `window.Show()`. Только внутри обработчика `Loaded` вызывается `HideToTray()`. Это вызывает визуальное мерцание/всплытие окна на экране при входе в Windows.
- **Решение:** В `App.xaml.cs` проверять флаг `--tray` ДО показа окна. Если `--tray` активен — окно вообще не показывается (`Show()` не вызывается), создаётся только NotifyIcon в трее.

#### `TelegramProxyService.cs`
- **Текущее состояние:** Полностью управляемый C# код (WebSocket + SslStream + MTProto-протокол). Не зависит от WinDivert, winws2, прав администратора или внешних файлов.
- **Оценка:** Архитектурно автономен. Требует только корректного сохранения состояния (ON/OFF, выбранный порт, секрет, маршруты) в `%LOCALAPPDATA%\GXBRIEL_ZAPRET\telegram\state.json`.

---

## 4. Результаты Baseline-проверки Single-EXE в `C:\GX_CLEAN_TEST\`

Согласно разделу 2 Master ТЗ:
1. Создана изолированная директория `C:\GX_CLEAN_TEST\`.
2. Туда скопирован **ТОЛЬКО** один файл `GXBRIEL_ZAPRET.exe` (173,912,548 байт, self-contained single file publish).
3. Никаких папок `config`, `profiles`, `services`, `strategies`, `lists`, `tools`, `runtime`, `repo`, `SOURCE AND REFERENCE` рядом с EXE не помещалось.

### Фактические результаты Baseline-запуска:

| Функция / Компонент | Результат проверки | Причина / Доказательства | Статус |
|---|---|---|---|
| **Открытие UI** | Работает при обычном запуске. При headless-режимах (`--enginedump`, `--autoselect-test`, `--screenshot`) выполняет задачу и корректно выходит. | Сгенерирован `C:\GX_CLEAN_TEST\dump.txt`. | **PASS** |
| **Отображение стратегий** | Видит 37 стратегий из встроенного каталога (`BuiltIns()` + `ComboStrategyCatalog`). | В dump.txt зафиксирована выбранная стратегия `Комбо (рекомендуемый)`. | **PASS** |
| **Доступность списков (lists)** | `HostlistService.SeedDefaults()` генерирует `list-discord.txt`, `list-youtube.txt`, `list-general.txt`, `list-lol.txt`, `list-exclude.txt` в `AppData`. | В аргументах команды сгенерированы валидные пути к `AppData\Local\GXBRIEL_ZAPRET\lists\list-*.txt`. | **PASS** |
| **Поведение runtime (winws2 / WinDivert)** | **КРИТИЧЕСКИЙ ДЕФЕКТ НА ЧИСТОЙ СИСТЕМЕ**. На текущей машине тест прошёл только потому, что в `%ProgramData%\GXBRIEL_ZAPRET\runtime` уже лежали файлы от предыдущей разработки. **На чистой машине друга `%ProgramData%\GXBRIEL_ZAPRET\runtime` пуст**, а в самом single-file EXE файлы `winws2.exe`, `WinDivert.dll`, `WinDivert64.sys`, `lua/*.lua`, `files/*`, `windivert.filter/*` **НЕ ЗАШИТЫ КАК РЕСУРСЫ**. При первом запуске на чистой машине `AppPaths.SeedBundledEngineIfMissing()` не находит папки `engine` рядом с EXE и запуск winws2 падает с ошибкой `FileNotFoundException`. | Изучение `GxbrielZapret.csproj` показало отсутствие `<EmbeddedResource>` для бинарников zapret2. Скрипт `build-ui-release.ps1` просто копирует папку `engine\` рядом с exe. | **FAIL [!]** |
| **Telegram Engine** | Полностью автономен. Поднимается на `127.0.0.1:1443`, соединяется с Cloudflare WSS upstream, выполняет MTProto ретрансляцию без внешних файлов. | C# код `TelegramProxyService` не имеет файловых зависимостей. | **PASS** |
| **Автоподбор (AutoSelect)** | На чистой машине без предзаполненного `%ProgramData%\runtime` автоподбор не может запуститься, так как `winws2.exe` отсутствует. Если runtime предварительно присутствует в ProgramData, автоподбор функционален. | Зависимость от наличия нативного runtime в ProgramData. | **BLOCKED BY RUNTIME [!]** |
| **Discovery / Live Capture** | На чистой машине `tcpvcon64.exe` отсутствует (он лежал только в `repo\BlitzFix\TCPView`). Работает только fallback через сканирование TCP-таблицы .NET и DNS кэш. | `LiveCaptureService.FindTcpvconExe()` возвращает пустую строку на чистой машине. | **DEGRADED [~]** |
| **Single-Instance / Мультизапуск** | Мутекс и IPC работают: второй запуск передает фокус первому процессу и завершается с кодом 0. | `SingleInstance.Claim()` проверен в коде и на практике. | **PASS** |
| **Поведение при автозапуске (`--tray`)** | Окно кратковременно мигает/показывается перед сворачиванием в трей, так как в `App.xaml.cs` безусловно вызывается `window.Show()`. | `App.xaml.cs:40` вызывает `window.Show()`. | **NEEDS FIX [!]** |

---

## 5. Целевая архитектурная матрица данных (To-Be)

```
GXBRIEL_ZAPRET.exe (Single-file Self-Contained)
  ├── Встроенные ресурсы (Embedded Resources):
  │     ├── zapret2_runtime.zip (winws2.exe, WinDivert.dll, WinDivert64.sys, lua, files, filters)
  │     ├── strings.en.json (локализация)
  │     ├── engine-manifest.json (контрольные суммы SHA-256)
  │     ├── seed_hostlists / seed_ipsets
  │     └── 37 factory strategies (Builtins + Catalog)
  │
  ├── %ProgramData%\GXBRIEL_ZAPRET\runtime\ (Извлекается автоматически при первом запуске / обновлении)
  │     ├── winws2.exe
  │     ├── WinDivert.dll
  │     ├── WinDivert64.sys
  │     ├── lua\ (zapret-lib.lua, zapret-antidpi.lua, zapret-auto.lua)
  │     ├── files\fake\ (*.bin)
  │     ├── windivert.filter\ (*.txt)
  │     └── lists\ (скомпилированные runtime hostlists/ipsets для winws2)
  │
  └── %LOCALAPPDATA%\GXBRIEL_ZAPRET\ (Память программы — сохраняется при замене EXE)
        ├── config\
        │     ├── settings.json (настройки UI, автозапуск, автоподбор)
        │     └── discovery-targets.json (цели обнаружения)
        ├── state\
        │     └── runtime-state.json (активный пресет, состояние байпаса ON/OFF, Telegram ON/OFF)
        ├── networks\ (NetworkKnowledgeStore)
        │     └── <network_fingerprint>.json (WORK / BROKEN / UNKNOWN, лучшая стратегия, задержки)
        ├── strategies\
        │     ├── user\ (*.gxprofile.json)
        │     └── generated\ (*.gxprofile.json)
        ├── lists\
        │     ├── user\ (пользовательские добавления)
        │     ├── discovered\ (принятые из Discovery)
        │     └── excludes\ (пользовательские и системные исключения)
        ├── telegram\
        │     └── routes.json (состояние маршрутов WSS, кэш задержек, статистика DC)
        ├── telemetry\ (Network Health — реальные пробы и события)
        │     └── health_history.json
        ├── logs\ (ротируемые логи движка и прокси)
        └── backups\ (автоматические бэкапы перед миграциями)
```

---

## 6. Выводы и план действий для Stage B и Stage C

1. **Решить проблему Single-EXE (Stage B):**
   - Упаковать нативные файлы zapret2 (`winws2.exe`, `WinDivert.dll`, `WinDivert64.sys`, `lua/`, `files/`, `windivert.filter/`) в единый встроенный ресурс проекта `GxbrielZapret.csproj`.
   - Обновить `AppPaths.SeedBundledEngineIfMissing()`, чтобы при отсутствии runtime в `%ProgramData%\GXBRIEL_ZAPRET\runtime` он распаковывался напрямую из сборки с валидацией SHA256 по манифесту.
   - Устранить зависимость `AppPaths.ProjectRoot` от внешних каталогов репозитория: приложение должно работать полностью автономно, когда `ProjectRoot` отсутствует.

2. **Реализовать единый `AppPaths` и `NetworkKnowledgeStore` (Stage B):**
   - Создать каталоги `networks\`, `strategies\user\`, `strategies\generated\`, `lists\compiled\`.
   - Привязать историю тестирования к сетевому отпечатку (SSID, Gateway MAC, DNS), чтобы результаты тестов сохранялись при обновлении EXE.

3. **Провести аудит 37 стратегий и составить `STRATEGY_PROVENANCE.md` (Stage C):**
   - Документировать каждую стратегию: ID, имя, источник (UPSTREAM_ZAPRET2, FLOWSEAL_ADAPTED, ZAPRET2UI_ADAPTED, GX_CUSTOM), совместимые списки, параметры десинка.

---

## 7. Stage B Addendum — 2026-09-24

Выполнено в Stage B:

- Runtime package `zapret2-runtime.zip` встроен в `GXBRIEL_ZAPRET.exe` как embedded resource.
- `AppPaths.SeedBundledEngineIfMissing()` больше не использует adjacent/repo `engine\` как production bootstrap. Runtime извлекается из embedded resource.
- Runtime verification выполняется по embedded `engine-manifest.json` и SHA256 для обязательных компонентов.
- Runtime target: `%ProgramData%\GXBRIEL_ZAPRET\runtime\`.
- Runtime hostlists/ipsets for launch are materialized under `%ProgramData%\GXBRIEL_ZAPRET\runtime\lists\`.
- LocalAppData skeleton expanded: `config`, `state`, `networks`, `strategies`, `tests`, `discovery`, `lists`, `telemetry`, `telegram`, `logs`, `cache`, `backups`, `temp`, `profiles`.
- Settings now include `schemaVersion`, desired/actual state fields, flush-backed atomic save, rolling backups, and recovery from backup.
- `--tray` startup no longer shows the main window before hiding.

Evidence:

- `C:\GX_CLEAN_TEST_2\GXBRIEL_ZAPRET.exe`
- `C:\GX_CLEAN_TEST_2\dump.txt`
- `C:\GX_STAGEB_PROGRAMDATA\runtime\`
- `C:\GX_STAGEB_PROGRAMDATA\runtime\lists\`
- `C:\GX_STAGEB_APPDATA\`
- `RUNTIME_MANIFEST_REPORT.md`
- `PERSISTENCE_TEST.md`
- `FRIEND_SINGLE_EXE_TEST.md`
- `LEGACY_MIGRATION_TEST.md`

Current Stage B tail status:

- `STO-01` is localized: `ProjectRoot` no longer scans current/base directories and only honors explicit `GXBRIEL_ZAPRET_ROOT`; production runtime, hostlists, Telegram, preset fallback, and BlitzFix paths route through LocalAppData/ProgramData/cache. The remaining `ProjectRoot` references are harness/dev-maintenance only, with `GX_ENGINE.ps1` guarded behind explicit development root.
- Build A -> Build B headless replacement passed with desired main/Telegram state preserved and Build B command lines using ProgramData runtime lists.
- Legacy settings migration fixture passed for no-schema, partial, corrupt+backup, unknown/repo-path, and false/false cases.
- Still pending before closing Stage B: live admin integration test for cold boot/login/zero manual interaction/real winws2 + WinDivert + Telegram health.
