# GXBRIEL_ZAPRET — Non-destructive Legacy Migration Report (Stage B)

## 1. Principles & Migration Rules
In accordance with Master ТЗ v2 (STO-07):
1. **Zero Data Loss Guarantee**: Original legacy files located adjacent to the executable (e.g. portable folders `settings.json`, `profiles/work/`, `lists/`) must **never be deleted**.
2. **Safe Relocation**: Useful user data from older builds is automatically detected and copied into the appropriate partitioned subdirectories under `%LOCALAPPDATA%\GXBRIEL_ZAPRET\`:
   - `settings.json` -> `config/settings.json`
   - `discovery-targets.json` -> `config/discovery-targets.json`
   - `presets.json` -> `state/presets.json`
   - `profiles/` -> `profiles/work/`, `profiles/broken/`, `profiles/lists/`
   - `lists/` -> `lists/`
3. **Auditability**: Successful migrations create a timestamped JSON audit log in `%LOCALAPPDATA%\GXBRIEL_ZAPRET\state\migration.json`.

---

## 2. Test Setup & Execution
Automated test executed via `tools/verify-stage-b.ps1` (Test 4):
- **Test Sandbox**: `C:\GX_LEGACY_MIGRATION_TEST\`
- **Pre-existing Legacy Artifacts Adjacent to EXE**:
  - `settings.json` (`{"ActivePresetName":"LEGACY_PRESET_TEST","SchemaVersion":1}`)
  - `profiles\work\legacy_custom.txt` (`winws2.exe --fake-arg=1`)
  - `lists\legacy_domains.txt` (`legacy-site.org`)
- **Action**: Single-EXE `GXBRIEL_ZAPRET.exe` executed with `--appdataroot "C:\GX_LEGACY_MIGRATION_TEST\isolated_appdata"` and `--enginedump`.

---

## 3. Results & Verification Log
```text
[TEST 4] Non-destructive Legacy Migration Test
  [OK] Legacy source files preserved untouched
  [OK] Successfully migrated into partitioned AppData: config/, profiles/, lists/
  [OK] Migration record written to state\migration.json
  [PASS] Test 4: Non-destructive Legacy Migration Passed!
```

### Stage B Tail: Settings Migration Fixture Matrix
Executed with the published Build B EXE and the headless `--settings-migration-test` harness.

| Case | Result |
| --- | --- |
| old file with no `schemaVersion`, `AutostartEngine=true`, `TgProxyAutostart=true` | migrated to `SchemaVersion=2`, `BypassDesired=true`, Telegram autostart preserved |
| partial `SchemaVersion=1` file | migrated to `SchemaVersion=2`, `AutostartEngine` mapped to desired bypass state |
| corrupted primary + valid `settings.json.bak1` | recovered from backup, corrupt primary archived to `backups\settings-corrupt-*.json` |
| unknown fields + old absolute repo path in `ActiveHostlist` | unknown field removed, repo path cleared, canonical settings saved |
| `main=false`, `telegram=false` | migrated to `SchemaVersion=2` without flipping disabled desired state |

Evidence roots:
- `C:\GX_STAGEB_LEGACY3_oldnoschema_true_APPDATA_20260924110948`
- `C:\GX_STAGEB_LEGACY3_partial_APPDATA_20260924110948`
- `C:\GX_STAGEB_LEGACY3_corrupt_backup_APPDATA_20260924110948`
- `C:\GX_STAGEB_LEGACY3_unknown_repo_path_APPDATA_20260924110948`
- `C:\GX_STAGEB_LEGACY3_false_false_APPDATA_20260924110948`
- follow-up fix smoke: `C:\GX_STAGEB_MIGFIX_oldnoschema_true_APPDATA_20260924111316`, `C:\GX_STAGEB_MIGFIX_unknown_repo_path_APPDATA_20260924111316`

### Detailed Verifications:
1. **Original Files Preserved**:
   - `C:\GX_LEGACY_MIGRATION_TEST\settings.json`: Exists, untouched.
   - `C:\GX_LEGACY_MIGRATION_TEST\profiles\work\legacy_custom.txt`: Exists, untouched.
   - `C:\GX_LEGACY_MIGRATION_TEST\lists\legacy_domains.txt`: Exists, untouched.
2. **Migrated Structure Created**:
   - `isolated_appdata\config\settings.json`: Successfully populated from legacy settings.
   - `isolated_appdata\profiles\work\legacy_custom.txt`: Successfully copied.
   - `isolated_appdata\lists\legacy_domains.txt`: Successfully copied.
3. **Migration Record (`isolated_appdata\state\migration.json`)**:
   ```json
   {
     "Timestamp": "2026-09-24T08:12:41.2291585Z",
     "MigratedFromBaseDir": "C:\\GX_LEGACY_MIGRATION_TEST",
     "AppDataRoot": "C:\\GX_LEGACY_MIGRATION_TEST\\isolated_appdata",
     "SystemRuntimeDir": "C:\\ProgramData\\GXBRIEL_ZAPRET\\runtime"
   }
   ```

---

## 4. Verdict
**PASS**. Non-destructive legacy migration is fully operational and meets all criteria for STO-07.
