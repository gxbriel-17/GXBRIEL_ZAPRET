# GXB-80/81/82/83 — Восстановление патчера Antigravity: инженерный контракт (16.12.2026)

> **Статус:** техническое ТЗ и начальный read-only модуль распознавания Go. Эта ветка **не** восстанавливает патч Language Server, не меняет eligibility и не подтверждает работу модели. Не выдавать прохождение тестов за готовый патчер.

## 0. Продуктовое решение владельца

Владелец GXBRIEL_ZAPRET **не согласовывал удаление ранее доступных операций патчера**. Отсутствие согласования не отменяет необходимости проверить совместимость и эффекты каждого правила, но является обязательным основанием для регистрации регрессии и восстановления функционального контракта.

- Репозиторий: https://github.com/gxbriel-17/GXBRIEL_ZAPRET
- Родительская задача: #80.
- #81: regression ledger, предыдущие версии, контракты UI и проверки.
- #82: декабрьские QNIX и vezlin1, Go/PE read-only версия/сигнатуры.
- #83: физическая Windows-приёмка и раздельные доказательства.
- PR #79: https://github.com/gxbriel-17/GXBRIEL_ZAPRET/pull/79 (временно read-only вместо старых eligibility write plans).

### Доказанная разница

В \`main\` \`AntigravityPatchEngine.cs\` ранее существовали:
\`authresult-schema-v1\` для LanguageServer, \`cli-eligibility-schema-v2\` для CLI, \`AnalyzeText\` с IDE JS modification и путь сохранения/применения/отката.

В PR #79:
- \`AntigravityPatcherService.AntigravityComponentStatus.CanPatch\` разрешает только \`VsCode\` с \`hub-installer-1.11-v1\`.
- \`AntigravityPatchEngine.Apply\` отказывает \`LanguageServer\`, \`Ide\`, \`Agy\`.
- \`app.asar\` анализируется для чтения, но не изменяется.
- \`Unpatched\` не является доказательством существования применимого правила.

Это сознательное отключение старых изменений клиентской eligibility, а не исключительно эффект переезда формата Go 2.40.0. Старые локальные подмены не считать доказательством серверного entitlement. Нельзя снова автоматически подменять auth/entitlement, подписку или серверные ответы. Нужно восстановить все подтверждённые безопасные локальные исправления и доказать их эффект отдельно.

## 1. Декабрьские upstream: обязательный кодовый аудит

### A. vezlin1/antigravity-bypass-russia
https://github.com/vezlin1/antigravity-bypass-russia
Релиз v3.2.1 (12.12.2026): https://github.com/vezlin1/antigravity-bypass-russia/releases/tag/v3.2.1

Проверить на точных upstream SHA:
- \`src/core/opcodes.rs\`, \`src/core/patcher.rs\`, \`src/core/asar.rs\`, \`src/doctor.rs\`.
- В версии 2.40.0 x64 сборка Go использует другое представление stack displacement, чем прежние сигнатуры. Отличать *версию и архитектуру* от *успешного применения*.
- В \`doctor --fix\` брать идеи staged/opt-in, действий с явным предпросмотром и статусами.
- Сравнить \`src/net/route_health.rs\`, \`src/net/routes.rs\` с диагностикой процесса в GX. DNS/TLS проверки отдельно от реального client socket route.
- Не запускать чужие EXE / PowerShell из интернета без review и не импортировать вслепую байтовые auth-gate изменения.

### B. QNIX-Dev/eligibility-antigravity-patcher (agy-manager)
https://github.com/QNIX-Dev/eligibility-antigravity-patcher
Коммиты 14.12.2026:
- \`b7f6c0dda6\`: адаптация Manager 2.40.0 / CLI 1.5.30.
- \`72a77792c9\`: function-scoped Go \`gopclntab\`, а не wildcard scan всего файла.

Данные из документации agy-manager, предоставленной владельцем:
- Разные компоненты \`manager\`, \`cli\`, \`ide\`, \`extension\` — не смешивать их версии и пути.
- Поиск одной точной сигнатуры только в исполняемых сегментах PE/ELF/Mach-O, отказ при неизвестном/неоднозначном результате.
- Отдельные признаки original/patched, backup \`*.agybak\`, обратимое восстановление, автоматический rollback при ошибке.
- Сигнатура \`patched\` по словам автора означает **только локальный статус**, а не серверный доступ, успешный запуск или доступность квот.
- Профили авторизации и квоты — независимый продуктовый scope; не копировать и не публиковать учётные данные.

**Запрещено отождествлять read-only Go format fingerprint с доказательством наличия пригодного patch site.**
Добавленный \`AntigravityGoPclnMetadata\` только определяет формат заголовка таблицы и сканирует ограниченными блоками, не парсит функции и не меняет бинарник.

### C. Независимые подтверждения и новые версии
- https://github.com/trustybird/AvenCores-open-antigravity-patcher/issues/23 — жалобы на исчезновение sig в 2.40.
- https://github.com/saber233-dot/Open-AG-Patcher-2.40 — narrow 2.40 x64 adaptation; GPL-3.0, не копировать код без отдельного решения по лицензии.
- https://github.com/dalroot/antigravity-cleaner/releases/tag/v5.6.0 — адаптивные Go-функции, но авторские заявления не являются E2E proof.
- К 16.12.2026 также встречаются Antigravity **2.41.1**, \`agy\` **1.5.31**. Матрица версии 2.40 **не распространяется** на них автоматически.
- Учитывать форки и разные ограничения: Github stars ≠ runtime evidence.

## 2. Фикстуры и анализ бинарников: архитектурные требования

1. Идентифицировать установку, точный файл, product type, версию, архитектуру, sha256 и доверенность подписи. Применение только к явно выбранной установке.
2. Перечислять штатные и legacy-modified состояния независимо от \`Patched\` в UI. Не объявлять статус аккаунта из локальной сигнатуры.
3. Использовать bounded stream reading и PE section limits; сканировать executable section для релевантных функций, а Go \`gopclntab\` использовать как техническую карту функций **после** полноценного parser validation.
4. Не искать строку \`hasValidAuth\` по всему файлу и не менять произвольные смещения. Hash и architecture нужны для каждого правила.
5. Функциональный read-only детектор должен различать: \`Original\`, \`GXLegacyModified\`, \`ThirdPartyModified\`, \`Mixed\`, \`Unknown\`, \`Corrupt\`.
6. Тесты: Go 1.16/1.18/1.20+, 32/64-bit pointer metadata, boundary crossing, garbage, truncated and multiple matches, version drift, фейковые заголовки в данных, exact old-file backup. Для fixture не нужны бинарники 220 МБ; использовать обезличенные синтетические материалы.
7. При диагностике 2.40.0 на физическом ПК снять hash/metadata без записи в оригинальный файл. Отдельно объяснить auth/eligibility результат.

## 3. Механизм локального исправления (не путать с диагностикой)

Вместо глобального переключателя \`CanPatch\` для компонентов требуется \`PatchPlan\`:
\`Target / ProductVersion / TargetHash / RuleId / Preconditions / Changes / ExpectedHash / Reversible / EffectTest\`.
Жизненный цикл:
- Scan → Detect → Plan → Preview → UserConfirm → CloseVerifiedProcesses → VerifyHash → Backup → Stage → VerifyStaged → AtomicReplace → VerifyTarget → EffectTest → Status.
- Restore: ExactBackup → VerifyPath/Hash → StopTarget → AtomicReplace → VerifyOriginal → PostRestoreInspection.
- \`Unknown\`, \`Mixed\`, \`WrongHash\`, \`UnsupportedVersion\`, \`RunningProcesses\`, \`InvalidBackup\` → NO WRITE с конкретной причиной.
- Не ослаблять ASAR Integrity, Electron fuse или цифровую подпись; не менять серверные ответы/права/подписку.
- Если подтверждённых non-auth local fixes для данной версии нет, показывать \`NO_COMPATIBLE_LOCAL_RULE\`, но не утверждать, что всё приложение исправлено.

## 4. Транспорт, Route и сервер — отдельные доказательства

Не смешивать:
- \`LOCAL_PLAN_AVAILABLE\`;
- \`LOCAL_FILE_MODIFIED_VERIFIED\`;
- \`PROCESS_ROUTE_VERIFIED\`;
- \`OFFICIAL_CLIENT_LOGIN_STATUS\`;
- \`MODEL_RESPONSE_CONFIRMED\` (или \`NOT_TESTED\`, \`SERVER_DENIED\`).

Системная проверка TCP/TLS к Google, даже успешная, не подтверждает сокеты Antigravity. Проверять PID + исполняемый путь, network adapter, effective proxy / WinINET / WinHTTP / PAC и наблюдаемые соединения **официального процесса**, без сбора секретов и без подмены официальных отказов. Реальное соединение нельзя объявлять доступом к модели.

## 5. UI: восстановить понятный пользовательский контракт

- Раздел \`Патчер → Antigravity\`: версия, выбранная установка, snapshot хэшей, component state и конкретные действия по каждому компоненту.
- Кнопки \`Проверить\`, \`Предпросмотр локальных изменений\`, \`Применить\`, \`Восстановить\`, \`Проверить маршрут\` — не подменять действия.
- \`Применить\` активна **только если** есть проверенный executable write plan для выбранного файла и пользователь дал подтверждение.
- Если 0 правил, показывать не только \`0\`, но отдельно \`почему\`, какой компонент не поддержан и что делать дальше.
- В интерфейсе явно отличать \`Agent refused to implement\` от \`no technical signature\`: это разные проблемы продуктовой разработки.
- WPF в стиле Purge, 1280×720 и масштаб 150%, keyboard focus и screen reader; без нефункциональных кнопок.

## 6. PR-план

1. **PR foundations (#82)**: upstream matrix, Go format metadata, deterministic fixtures, read-only version-aware scanner; не объявлять патчер готовым.
2. **PR compatibility (#81)**: verified local non-auth compatibility rules и plan registry, readable failure reasons; backup/dry-run/reversible apply.
3. **PR route+QA (#83)**: process-aware routing and real Windows acceptance, screenshots, CLI/IDE outcomes.
4. **PR UX (#80)**: separate statuses, no false positives, full layout, link to working tests.

Каждый PR: отдельная ветка, хороший дифф, unit/integration тесты, Windows CI, регрессионная матрица. Никакой автоматической публикации релиза, если claim \`patcher restored\` не подтвержден. Не затрагивать локальные незакоммиченные правки \`HostlistService.cs\` и \`blockcheck2.sh\`.

## 7. Физическая QA-приёмка

Кандидат: Windows 10/11 x64, 2.39/2.40/2.41.1 (версии выбираются по реально доступным официальным сборкам).
Сохранить в отчёте:
- baseline executable SHA/versions;
- открытое окно GX (версии процесса), до/после;
- read-only инспекцию;
- конкретный executable plan и его постусловия;
- эффект реально применённого локального исправления или отдельно подтверждённого route repair;
- успешный exact restore и повторный scan;
- запуск оригинального Antigravity;
- официальный \`ACCOUNT_INELIGIBLE\` / \`RegionNotSupported\`, если сохраняется, отдельно от локальных результатов;
- модельный ответ только при праве доступа, иначе \`NOT_TESTED\` / \`SERVER_DENIED\`.
Нельзя показывать токены, файлы профиля авторизации, историю переписок или персональные пути.

## 8. Definition of Done #80

- [ ] Владелец получил объяснение каждого отключённого старого действия и восстановленные подтверждённые локальные функции.
- [ ] Есть 2.40.0 version-aware recognition и regression fixtures; актуальная 2.41.1 явно отделена.
- [ ] Реальные действия Apply/Verify/Restore работают там, где есть проверенное правило; никаких фальшивых success.
- [ ] Встроенный/внешний route доказан на самом процессе или остаётся явно NOT_TESTED.
- [ ] E2E по физическому Windows и документированные ограничения, #80 открыта до фактической приёмки.
