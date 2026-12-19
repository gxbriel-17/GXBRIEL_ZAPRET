# Аудит и матрица источников (2026-12-19)

Все источники клонированы в локальный каталог `references/` (вне отслеживаемых файлов репозитория).

## Зафиксированные репозитории

| Источник | URL | SHA | Лицензия | Назначение |
|---|---|---|---|---|
| `bol-van/zapret2` | https://github.com/bol-van/zapret2 | `b2be05b` | MIT / GPLv2 (docs) | Движок `winws2`, Lua-библиотеки, `blockcheck2` |
| `bol-van/zapret-win-bundle` | https://github.com/bol-van/zapret-win-bundle | `12ca924` | MIT | Windows-комплект, WinDivert, службы |
| `bol-van/zapret` | https://github.com/bol-van/zapret | `5fa754d` | MIT | Предыдущее поколение для сверки совместимости |
| `Flowseal/zapret-discord-youtube` | https://github.com/Flowseal/zapret-discord-youtube | `25e5ea9` | `LICENSE.txt` (MIT) | Стратегии, YouTube WS, Game Filter, IPSet, fake-файлы |
| `StressOzz/Zapret-Manager` | https://github.com/StressOzz/Zapret-Manager | `0943938` | `LICENSE` | Плотный дашборд, события, расписание проверок |
| `hyperion-cs/dpi-checkers` | https://github.com/hyperion-cs/dpi-checkers | `9bd3d28` | `LICENSE` | Типизированные проверки доступности, DNS, IP-ограничения |
| `Flowseal/tg-ws-proxy` | https://github.com/Flowseal/tg-ws-proxy | `22e3bb1` | `LICENSE` | WebSocket-прокси для Telegram Desktop |
| `IndeecFOX/zapret4rocket` | https://github.com/IndeecFOX/zapret4rocket | `3b7f302` | `LICENSE` | Каталог стратегий и кандидатов |
| `omdezo/lowpath` | https://github.com/omdezo/lowpath | `fbfdb7c` | `LICENSE` | Опциональная маршрутизация игр через relay |

## Матрица функций в `GXBRIEL_ZAPRET`

| Функция | Статус | Ссылки на файлы в `GXBRIEL_ZAPRET` |
|---|---|---|
| Движок `winws2` + Lua + `blockcheck2` | Есть | `Services/Engine/EngineService.cs`, `Services/Strategies/Blockcheck2Runner.cs` |
| Автоподбор с расчётом median / p95 / p99 / jitter | Есть | `Services/Strategies/IntelligentStrategySelector.cs`, `StrategyScoringEngine.cs` |
| Диагностика PoE 2 (процесс, `Client.txt`, TCP RTT, `TraceHopsAsync`) | Есть | `Services/Network/Poe2DiagnosticsService.cs`, `PoeNetworkDiagnostics.cs`, `TcpConnectionMonitor.cs` |
| Telegram WS-прокси и маршрутизация | Есть | `Services/Telegram/TelegramProxyService.cs`, `TgWebSocket.cs`, `RouteManager.cs` |
| Управление YouTube WS (`wssize`) из Flowseal 2.0 | Отсутствует | Требуется реализация по **Issue #106** |
| Плотный адаптивный дашборд WPF (1280×720 / 1920×1080) | Частично | `Views/MainWindow.xaml`, `Themes/Theme.xaml` — доработка по **Issue #109** |
| Опциональный relay для игр (`lowpath`) | Не применимо | Требует внешней серверной инфраструктуры; `zapret2` работает локально |
