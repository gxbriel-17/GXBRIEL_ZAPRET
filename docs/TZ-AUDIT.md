# Проверка ТЗ GXBRIEL ZAPRET

Источники и зафиксированные ревизии указаны в [манифесте](tz-source-manifest.json). Рабочие копии находятся вне репозитория. Исполняемые файлы источников не запускались. Лицензии отдельных компонентов проверяются перед переносом.

| Источник и файл | Возможность GX | Состояние | Реализация и ограничения |
|---|---|---|---|
| zapret2: docs/manual.en.md, lua/zapret-lib.lua | Совместимость Lua и профилей | Частично | Services/Engine/EngineValidator.cs, Services/Strategies/ReferenceStrategyCatalog.cs. Версии Lua и движка должны совпадать |
| zapret2: blockcheck2.sh | Проверка кандидатов | Есть | Services/Strategies/Blockcheck2Runner.cs, ServiceAwarePipeline.cs |
| zapret-win-bundle: readme.md | Жизненный цикл Windows | Есть | Services/Engine/EngineService.cs, Services/Infrastructure/RecoveryCoordinator.cs |
| zapret: docs/readme.en.md | Старые профили | Частично | Services/Strategies/PresetImporter.cs. Совместимость с каждым старым профилем требует проверки |
| Flowseal: service.bat, lua/wssize-retry.lua | Фильтры и YouTube WS | Частично | Services/Strategies/ReferenceStrategyCatalog.cs, Services/Engine/HostlistService.cs. Независимая проверка всех режимов WS остаётся |
| Zapret-Manager: Strategies.md, NOTICE | Обслуживание и подбор | Частично | Services/Strategies/StrategyOptimizationCoordinator.cs, Services/Infrastructure/BackupService.cs. OpenWrt-обслуживание неприменимо |
| dpi-checkers: ru/dpi-ch/checkers/dns/dns.go | DNS и диагностика | Частично | Services/Network/DohResolver.cs, DiagnosticsService.cs. Полная паритетная матрица проверок отсутствует |
| tg-ws-proxy: proxy/tg_ws_proxy.py | Telegram транспорт | Частично | Services/Telegram/TelegramProxyService.cs, TelegramTransportRouter.cs. Сквозной чат и медиа требуют проверки |
| zapret4rocket: lib/strategies.sh | Каталог кандидатов | Частично | Services/Strategies/ReferenceStrategyCatalog.cs. GPL-3.0 код не переносился |
| lowpath: cmd/relay/main.go | Дополнительный игровой relay | Не применимо по умолчанию | Нужны собственная инфраструктура, согласие и сравнение маршрутов |
| PoE 2 | Адрес инстанса, TCP, маршрут | Частично | Services/Network/Poe2DiagnosticsService.cs, PoeInstanceEndpoint.cs. TCP connect не измеряет игровой RTT |
| YouTube | Видео и скорость | Частично | Services/Network/ApplicationFlowProbe.cs, YouTubeMediaSession.cs. Длительное воспроизведение требует проверки |
| Discord | HTTPS и Gateway | Частично | Services/Network/ApplicationFlowProbe.cs. Голосовой UDP без сессии не проверен |
| Выбор сервисов | Приоритеты и доказательства | Есть | Services/Strategies/ServiceAwarePipeline.cs |
| Восстановление и UI | Отмена, восстановление и масштабирование | Частично | Services/Infrastructure/RecoveryCoordinator.cs, ViewModels/MainViewModel.AutoSelect.cs. Визуальная приёмка 125–200% остаётся |

Статус «есть» описывает наличие реализации в исходниках. Проверка реальной сети, активной игры и голоса требует отдельных наблюдений. Приложение не должно объявлять эти проверки успешными без данных.
