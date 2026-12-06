# Матрица совместимости ядра zapret2: v1.0.5.2 ↔ v1.0.7 (GXB-210)

> Статус: **зафиксирован pin `v1.0.5.2`**, автоматическое обновление ядра отключено (`EngineValidator` + `engine-manifest.json`).

## Текущий pinned runtime (`v1.0.5.2`)

Источник: [`ui/GxbrielZapret/engine/engine-manifest.json`](../ui/GxbrielZapret/engine/engine-manifest.json)

| Артефакт | Версия / Примечание |
|---|---|
| `winws2.exe` | `v1.0.5.2` (SHA-256 закреплён в `engine-manifest.json`) |
| `WinDivert.dll` / `WinDivert64.sys` | Подписанный драйвер из комплекта `v1.0.5.2` |
| `cygwin1.dll`, `ip2net.exe`, `mdig.exe` | SHA-256 закреплены в `engine-manifest.json` |
| Lua (`zapret-lib.lua`, `zapret-antidpi.lua`, `zapret-auto.lua`) | Обязательная загрузка через `--lua-init=@...` |

## Ключевые отличия upstream `bol-van/zapret2` `v1.0.7` (05.11.2026)

1. **`--wf-priority`** — приоритет WinDivert-фильтра при наличии других WinDivert-инструментов в системе.
   - В `v1.0.5.2`: флаг не поддерживается; конфликт с чужим WinDivert определяется через `ConflictScanService` / stderr `winws2`.
   - При переходе на `v1.0.7`: требуется проверка совместимости приоритетов и отсутствие регрессий на одиночном запуске.
2. **Запрет повторного одного `--hostlist` файла в одном профиле**
   - В `v1.0.7` повторное указание одного и того же пути `--hostlist` в одном профиле вызывает ошибку запуска.
   - Проверено автотестом `ReferenceStrategies_DoNotDuplicateHostlistPathsInSingleProfile` для всех 39 эталонных стратегий (`GX-B01..GX-B09`, `GX-C01..GX-C30`).
3. **Локальные `!` hostlist excludes**
   - В `v1.0.7` поддерживаются встроенные исключения `!domain` внутри hostlist-файлов.
   - В `v1.0.5.2` исключения передаются отдельным `--hostlist-exclude=...`.
4. **Сокращение WinDivert text filter до 16K**
   - В `v1.0.7` уменьшен максимальный размер текстового фильтра WinDivert.
   - Текущие `--wf-tcp-out` / `--wf-udp-out` фильтры GXBRIEL_ZAPRET компактны и укладываются в лимит с запасом.

## Политика обновления

- Ядро **не обновляется автоматически**.
- Переход на `v1.0.7` допустим только после живого matrix-прогона всех 39 стратегий (YouTube + Discord + LoL), обновления SHA-256 в `engine-manifest.json` и подписанного релиза с возможностью отката.
