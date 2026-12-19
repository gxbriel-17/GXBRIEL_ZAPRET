# Приёмка ТЗ GXBRIEL ZAPRET

## Изменения

- [#114](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/114) фиксирует ревизии источников и аудит.
- [#116](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/116) учитывает временной порядок jitter, исключает кандидатов без измерений и учитывает стабильность в рейтинге.
- [#118](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/118) определяет инстанс PoE 2 по журналу и TCP, экспортирует обезличенные замеры.
- [#122](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/122) измеряет Gateway и проверяет nonce ответа Telegram.
- [#124](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/124) проверяет зависимости движка перед запуском.
- [#126](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/126) продолжает запущенную пользователем диагностику PoE 2 во время игры.
- [#128](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/128) добавляет независимый режим окна YouTube.
- [#130](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/130) разделяет HTTPS/Gateway Discord и исключает p95 из коротких серий.
- [#134](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/134) добавляет периодическую диагностику с явным согласием.

- [#137](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/137) добавляет график TCP и сравнение измеренных этапов.
- [#145](https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/145) уточняет компоновку и тему по референсам Purge и Zapret-Manager. [Снимки](issue-143-composition/README.md).
## Проверки

Полный локальный прогон дал 861 успешный и 7 пропущенных тестов. Публикация Release для win-x64 завершилась успешно. Целевые прогоны проверили диагностику сервисов, параметры YouTube и политику расписания. Пропущенные тесты требуют отдельного live-запуска. Результаты Windows CI указаны в соответствующих PR.

Команды из каталога ui/GxbrielZapret

```powershell
dotnet test tests/GxbrielZapret.Tests/GxbrielZapret.Tests.csproj -c Release
dotnet publish GxbrielZapret.csproj -c Release -r win-x64
```

Снимки диагностической панели получены штатным WPF screenshot harness при 1280×720.

- [До](tz-acceptance/diagnostics-before.png)
- [После](tz-acceptance/diagnostics-after.png)

## Ограничения приёмки

- TCP connect показывает время установления соединения. Игровой RTT, потеря игровых IP-пакетов и поведение карты требуют измерений в активной сессии.
- YouTube проверяет короткую передачу видео. Длительное воспроизведение и все варианты CDN требуют проверки в сети пользователя.
- Discord Gateway Hello не подтверждает голосовой вызов. Для UDP нужны параметры активной голосовой сессии.
- Telegram resPQ подтверждает обмен транспортного уровня. Реальные сообщения и медиа требуют авторизованного клиента. Привязка локального моста к конкретному профилю остаётся неподтверждённой.
- Применение профилей и сравнение до/после на одинаковых окнах у конкретного провайдера требуют живой проверки. Проверки CI не подтверждают работу у провайдера.
- Визуальная проверка всех экранов при масштабе 125–200% и клавиатурной навигации остаётся открытой.
- Дополнительный relay не включён. Он требует инфраструктуры, согласия и оценки маршрута и стоимости.
