# Исследование #7: Разделение обычного WPF UI и привилегированного WinDivert helper

> Статус: **Research Spike (без немедленного rewrite для v1)**. Цель — оценить целесообразность разделения `app.manifest` (`requireAdministrator` на весь WPF UI) на user-mode UI + минимальный elevated helper.

## Текущая архитектура в GXBRIEL_ZAPRET

- `ui/GxbrielZapret/app.manifest` запрашивает `requireAdministrator` для всего процесса `GXBRIEL_ZAPRET.exe`.
- Причины:
  1. `EngineService` / `ProbeEngineRunner` запускают `winws2.exe`, который открывает драйвер `WinDivert64.sys` (требует SeLoadDriverPrivilege / Admin).
  2. `BypassCleanupService` / `AutostartService` / `ExclusionService` / опциональный `RiotRoutingService` выполняют привилегированные операции (Task Scheduler, Firewall, `hosts`).
- Ограничения текущего подхода:
  - Каждый интерактивный запуск показывает UAC на весь UI.
  - Вся поверхность WPF (XAML, WebView/сложные диалоги, HTTP-пробы) работает с elevated-токеном.

## Оценка разделения (User-mode UI + Scoped Helper/Service)

| Критерий | Единый elevated EXE (текущий) | User-mode UI + Elevated Helper |
|---|---|---|
| Число UAC-запросов | 1 при первом старте (0 при автозапуске через Task Scheduler) | 0 при старте UI, но 1 при старте обхода (если helper не установлен как Windows Service) |
| Поверхность атаки | Весь WPF процесс elevated | Только allowlist IPC (`Start`, `Stop`, `Cleanup`, `Status`) в helper |
| Надёжность WinDivert | Прямой `JobObject` (`EngineService.JobObject.cs`) + `KillOrphanedBypassProcesses` | Требуется authenticated Named Pipe (ACL: `LocalSystem` / `Administrators` + текущий SID), защита от orphan при падении UI |
| Сложность поддержки и размер | Минимальная (1 бинарник) | +1 исполняемый файл/служба, усложнение auto-update (`AppUpdateInstaller`) и rollback |
| Антивирус / репутация | Простая подпись 1 EXE | Двойная подпись (UI + Service/Helper), выше риск ложных срабатываний на IPC-service |

## Вывод

- Для **v1 / v4.0.x** оставляем текущий единый `GXBRIEL_ZAPRET.exe` + `AutostartService` (задача в Task Scheduler с highest privileges даёт **0 UAC-запросов** после установки).
- Переход к split-архитектуре имеет смысл только в v2 после стабилизации `AppUpdateService` и подписания бинарников EV/OV-сертификатом, строго по схеме:
  - Named Pipe с SDDL ACL (запрет доступа другим пользователям);
  - Строгий enum-протокол команд (без произвольных аргументов командной строки `winws2`);
  - Проверка SHA-256 `engine-manifest.json` на стороне helper перед каждым запуском.
