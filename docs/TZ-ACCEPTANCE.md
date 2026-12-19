# Приёмка ТЗ GXBRIEL ZAPRET

## Изменения

| Область | PR | Подтверждённый объём |
|---|---|---|
| Аудит | [#114](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/114) | Матрица источников и манифест ревизий |
| Ранжирование | [#116](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/116) | Хронологический jitter, измерения и устойчивость |
| PoE 2 | [#118](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/118), [#126](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/126) | Поиск инстанса, TCP-наблюдения и экспорт |
| YouTube | [#112](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/112), [#128](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/128) | Генератор режимов и независимое управление окном TCP |
| Discord, Telegram | [#122](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/122), [#130](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/130) | Временные показатели Gateway, HTTPS и обмен MTProto resPQ |
| Движок | [#124](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/124) | Проверка закреплённых зависимостей перед запуском |
| Интерфейс | [#131](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/131), [#137](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/137) | Адаптивная главная, темы, приоритеты, график TCP и сортировка сравнений |
| Компоновка | [#145](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/145) | Боковая навигация и тема по референсам Purge и Zapret-Manager, [снимки](issue-143-composition/README.md) |
| Свои цели | [#140](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/140) | Выбор сохранённых целей на главной с применением после остановки обхода |
| YouTube WS | [#146](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/146) | Опциональные действия Flowseal для явных YouTube TLS-блоков, проверка Lua и одинаковые параметры пробы и запуска |
| Тесты | [#148](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/148) | Проверка приватности Telegram без обращения к внешней сети |
| Расписание | [#134](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/134) | Периодическая диагностика с согласием пользователя |

Матрица источников и лицензий находится в [аудите](TZ-AUDIT.md) и [манифесте](tz-source-manifest.json).

Снимки диагностики также доступны [до](tz-acceptance/diagnostics-before.png) и [после](tz-acceptance/diagnostics-after.png).


## Windows

Локальный прогон main на e09e2a7 дал 872 успешных и 7 пропущенных тестов. Публикация Release win-x64 self-contained завершилась успешно. Результаты Windows CI отдельных PR доступны по ссылкам выше.

```powershell
dotnet test ui/GxbrielZapret/tests/GxbrielZapret.Tests/GxbrielZapret.Tests.csproj -c Release
dotnet publish ui/GxbrielZapret/GxbrielZapret.csproj -c Release -r win-x64 --self-contained true
```

Снимки главной до и после при 1280×720 и 1920×1080, светлая и тёмная темы, масштаб 125–200% находятся в [визуальном отчёте](issue-109-dashboard/README.md). Использован WPF harness с остановленным движком. Масштаб приложения проверяет компоновку. Работа при реальном per-monitor DPI и полная клавиатурная приёмка требуют интерактивной проверки.

## Сетевая проверка

19 декабря 2026, 19:10 UTC выполнен отдельный `--connectivity-report` на Windows без запущенного winws2. Продолжительность около 11 секунд. Обезличенные наблюдения сохранены в [JSON](tz-acceptance/live-baseline.json). Команда изолирует каталоги приложения и не переключает обход.

```powershell
dotnet GXBRIEL_ZAPRET.dll --connectivity-report <absolute-report-path> --lang ru
```

HTML и JavaScript YouTube загрузились. Подходящий поток видео не получен, объём 0 байт, скорость и время первого байта неизвестны. Discord Gateway вернул Hello за 907 мс. Голос не проверялся. Единичное наблюдение не устанавливает причину ограничения.

## Оставшаяся приёмка

- Сравнение выбранного профиля и базового режима по одинаковым окнам на сети пользователя требует запуска production-движка и проверки влияния на текущие соединения.
- TCP connect PoE 2 не измеряет игровой RTT и потери игровых пакетов. Нужна активная игровая сессия.
- Для YouTube нужны реальные видеоданные и длительное воспроизведение через разные CDN и IPv4/IPv6. Режимы [YouTube WS](YOUTUBE-WS.md) используют совместимые действия без retry/fixer Flowseal. Автоматическое сравнение всех WS-режимов и сохранение победителя по сети остаются открытыми.
- Discord Voice UDP требует активной голосовой сессии. Telegram resPQ подтверждает транспортный обмен. Доставка сообщений и медиа через выбранную стратегию требует авторизованного клиента.
- Автоматические тесты не подтверждают работу у конкретного провайдера. Пропущенные live-тесты требуют отдельного запуска.
- Дополнительный игровой relay требует инфраструктуры, согласия и сравнения маршрутов.

