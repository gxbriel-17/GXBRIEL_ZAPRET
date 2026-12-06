# Публичный канал релизов и безопасные обновления (#6)

## Архитектура

- **Приватный репозиторий разработки**: `gxbriel-17/GXBRIEL_ZAPRET` (исходный код, CI, тесты).
- **Публичный бинарный канал релизов**: `GxbrieL9/GXBRIEL_ZAPRET` (или заданный в `vars.PUBLIC_RELEASE_REPO`) — содержит только подписанные выпуски без необходимости авторизации на GitHub для конечных пользователей.

## Гарантии безопасности обновлений (`AppUpdateService`)

1. Каждая сборка подписывается закрытым ключом `RELEASE_SIGNING_KEY` (RSA-2048 SHA-256) с проверкой встроенным `Assets/release-public-key.pem`.
2. Манифест `app-update.json` проверяется на:
   - совпадение `Version` и тега `v{Version}` (отклонение downgrade);
   - точный `Sha256` и `Size`;
   - x64 PE-заголовок и `FileVersionInfo` внутри EXE.
3. Перед заменой EXE сохраняется предыдущая копия для автоматического/ручного отката (`AppUpdateTransaction` + `AppUpdateInstaller`).

## Настройка автозеркалирования в публичный репозиторий

В `.github/workflows/release.yml` при публикации тега `v*` можно задать:
- Variable `PUBLIC_RELEASE_REPO` (например, `GxbrieL9/GXBRIEL_ZAPRET`)
- Secret `PUBLIC_RELEASE_TOKEN` (PAT с правом `contents: write` на публичный release-only репозиторий)

Тогда workflow автоматически опубликует те же подписанные артефакты (`GXBRIEL_ZAPRET.exe`, `GXBRIEL_ZAPRET-win-x64.zip`, `app-update.json`, `app-update.sig`, `SHA256SUMS.txt`, `third-party-sources.zip`) в публичный канал без раскрытия приватного дерева исходников.
