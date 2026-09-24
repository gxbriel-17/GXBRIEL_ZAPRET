# GXBRIEL_ZAPRET — Persistence & Rebuild Verification Report (Stage B)

## 1. Objectives & Principles
Under Master ТЗ v2, GXBRIEL_ZAPRET enforces strict persistence guarantees:
1. **EXE is Not Identity Storage**: The executable can be moved, renamed, upgraded, or deleted. All user configuration, strategy history, discovery candidates, custom lists, and network knowledge live strictly in `%LOCALAPPDATA%\GXBRIEL_ZAPRET\`.
2. **Rebuild Test (Build A -> Build B)**: Upgrading the EXE binary must never reset, overwrite, or lose user configuration or network learning.
3. **Atomic File Writes & Crash Safety**: All state/config serialization uses temporary staging files with explicit OS disk flushes (`FileStream.Flush(flushToDisk: true)`) followed by atomic replacement. Zero zero-byte corrupted files.
4. **Rolling Backups & Self-Recovery**: Up to 5 rolling backups (`.bak1` ... `.bak5`) are maintained in `%LOCALAPPDATA%\GXBRIEL_ZAPRET\backups\`. Corrupted files automatically fail over to the latest healthy backup.

---

## 2. Test Execution & Evidence

### Stage B Tail: Isolated Build A -> Build B Desired-State Smoke
- **Procedure**:
  1. Build A was copied to `C:\GX_STAGEB_BUILDAB2_APP_20260924111356\GXBRIEL_ZAPRET.exe`.
  2. Build A executed `--enginedump` with isolated roots:
     - `C:\GX_STAGEB_BUILDAB2_APPDATA_20260924111356`
     - `C:\GX_STAGEB_BUILDAB2_PROGRAMDATA_20260924111356`
  3. Desired state was written:
     - `BypassDesired = true`
     - `AutostartEngine = true`
     - `TgProxyAutostart = true`
     - `TgProxyPort = 19443`
     - selected strategy: `Комбо — Flowseal ALT11 (fake+ts → seqovl)`
  4. Only the EXE was replaced with Build B.
  5. Build B executed `--enginedump`.
- **Observed result**:
  ```json
  {
    "BypassDesired": true,
    "TgProxyAutostart": true,
    "RuntimeWinwsExists": true,
    "DumpBUsesProgramDataRuntime": true,
    "DumpBContainsRuntimeLists": true
  }
  ```
- **Verdict**: **PASS for headless persistence/runtime path replacement**.
- **Remaining live acceptance**: a real admin cold boot/login test must still verify hidden startup, network wait, actual `winws2` process/arguments, WinDivert health, Telegram MTProto/WSS health, and no main window appearance.

### Test A: Rebuild Persistence Test (Build A -> Build B)
- **Procedure**:
  1. A standalone EXE (Build A) was deployed into isolated test directory `C:\GX_CLEAN_TEST_2\`.
  2. Configuration marker was recorded (`ActivePresetName = TEST_REBUILD_PERSISTENT_STRATEGY_549807333`).
  3. A persistent network profile was created in `%LOCALAPPDATA%\GXBRIEL_ZAPRET\networks\rebuild_fp_test.json`.
  4. Build A executable was forcibly overwritten with a new binary build (Build B) from `artifacts\GXBRIEL_ZAPRET-release\GXBRIEL_ZAPRET.exe`.
  5. Build B was launched with `--enginedump`.
  6. Configuration and network profile were verified on disk after execution.
- **Log Output**:
  ```text
  [TEST 2] Rebuild Persistence Test (Build A -> Build B)
    [OK] Preserved ActivePresetName: TEST_REBUILD_PERSISTENT_STRATEGY_549807333
    [OK] Preserved NetworkProfile: Rebuild Test Network -> TEST_REBUILD_PERSISTENT_STRATEGY_549807333
    [PASS] Test 2: Rebuild Persistence Test Passed!
  ```
- **Verdict**: **PASS**. 100% data preservation across binary executable replacement.

---

### Test B: EXE Location Independence Test
- **Procedure**:
  1. Standalone `GXBRIEL_ZAPRET.exe` was copied to an arbitrary new directory: `C:\GX_LOCATION_INDEPENDENCE_TEST\`.
  2. Executed with `--enginedump`.
  3. Directory contents were audited to ensure zero portable/temporary files were leaked into the executable's directory.
- **Log Output**:
  ```text
  [TEST 3] EXE Location Independence Test
    [OK] Zero unintended files created in new EXE directory
    [PASS] Test 3: EXE Location Independence Passed!
  ```
- **Verdict**: **PASS**. Zero pollution next to EXE. All runtime operations route strictly via `AppPaths`.

---

### Test C: Atomic Writes & Rolling Backups
- **Code Audit & Verification**:
  - `SettingsService.cs`: Implements schema versioning (`SchemaVersion = 2`), rolling backup rotation (`settings.json.bak1` through `.bak3`), `FileStream.Flush(true)`, atomic replace, and auto-recovery from healthy backups.
  - `NetworkKnowledgeStore.cs`: Implements atomic temp files, 5-level rolling backup rotation (`.bak1` through `.bak5`), `FileStream.Flush(flushToDisk: true)`, atomic move, and corrupted profile recovery.
  - `PresetService.cs`: Implements 5 rolling backups (`presets.json.bak1` through `.bak5`).
- **Unit Test Evidence (`dotnet test`)**:
  - `SettingsService_AtomicWrite_AndRollingBackups_WorkCorrectly`: **PASSED**.
  - `PresetService_AtomicWrite_CreatesRollingBackups`: **PASSED**.
  - `NetworkKnowledgeStore_RollingBackups_And_CorruptionRecovery`: **PASSED**. Deliberate corrupt JSON injection (`{ corrupted json...`) was auto-recovered from `.bak1` with zero data loss.

---

### Test D: Network Knowledge & DHCP Tolerance (`NET-01`, `NET-03`)
- **Composite Fingerprint Composition**:
  - Active IPv4 Gateway address
  - Gateway MAC (queried locally via `SendARP` without external telemetry)
  - `/24` Subnet mask of local IP (e.g. `192.168.1.0` instead of `192.168.1.45`)
- **DHCP Resilience**:
  - Normal DHCP lease renewals changing local IP (e.g. `.45` -> `.112`) do not alter the `/24` subnet or the gateway MAC.
  - Fingerprint remains stable, ensuring that per-network learned strategy verdicts (`WORK`, `BROKEN`, `UNKNOWN`) and average latencies persist across network reconnections.
- **Unit Test Evidence**:
  - `NetworkKnowledgeStore_Saves_Loads_AndPersistsProfile`: **PASSED**.
