# GXBRIEL_ZAPRET — Runtime Manifest & Supply-Chain Integrity Report (Stage B)

## 1. Overview
GXBRIEL_ZAPRET operates as a truly installerless single-file executable (`GXBRIEL_ZAPRET.exe`). It embeds the complete zapret2 native engine runtime directly within its assembly resources (`GXBRIEL_ZAPRET.engine.zapret2-runtime.zip`).

The runtime is protected by an embedded, cryptographically validated manifest (`ui/GxbrielZapret/engine/engine-manifest.json`). At runtime, before any native executable or driver (`WinDivert64.sys`) is registered or invoked, GXBRIEL validates file existence and SHA-256 integrity against this manifest.

---

## 2. Embedded Runtime Manifest Specifications

| Component | Target Location | Architecture / Type | SHA-256 Checksum |
| :--- | :--- | :--- | :--- |
| `winws2.exe` | `%ProgramData%\GXBRIEL_ZAPRET\runtime\winws2.exe` | x64 PE Executable | `eb9807972c15f05a00416b0549d766a71c9186f8101d406e3cc6c16278164d9e` |
| `WinDivert.dll` | `%ProgramData%\GXBRIEL_ZAPRET\runtime\WinDivert.dll` | x64 Native DLL | `92c7fa4f00bb078440539f045c7fe9b9195b6c9343caee6a7aeec263eb4cba6c` |
| `WinDivert64.sys` | `%ProgramData%\GXBRIEL_ZAPRET\runtime\WinDivert64.sys` | x64 Kernel Driver | `52fa4c03d360db9fdc4c7943fa1bc9bc5618fb8fceca55a306c59c5d011fbcf8` |
| `cygwin1.dll` | `%ProgramData%\GXBRIEL_ZAPRET\runtime\cygwin1.dll` | x64 Native Library | `b856c22f03f368bb3f721ea1b263b610c3cf7b243be1ea1f93498b5840cb0359` |
| `ip2net.exe` | `%ProgramData%\GXBRIEL_ZAPRET\runtime\ip2net.exe` | x64 PE Executable | `03bb61e8c617904cb5da2a98f1681b9b2ff8dbd8b5eb6046e01a182be572e90f` |
| `mdig.exe` | `%ProgramData%\GXBRIEL_ZAPRET\runtime\mdig.exe` | x64 PE Executable | `68c07d3b28b76fc87db11b212fefc2be89798e9803b984577884144415cf9c09` |
| `zapret-antidpi.lua`| `%ProgramData%\GXBRIEL_ZAPRET\runtime\lua\` | Lua Script | Embedded in `lua/` directory |
| `zapret-auto.lua` | `%ProgramData%\GXBRIEL_ZAPRET\runtime\lua\` | Lua Script | Embedded in `lua/` directory |
| `zapret-lib.lua`  | `%ProgramData%\GXBRIEL_ZAPRET\runtime\lua\` | Lua Script | Embedded in `lua/` directory |
| `windivert.filter`| `%ProgramData%\GXBRIEL_ZAPRET\runtime\windivert.filter\` | Filter rules | Embedded directory |
| `files/`          | `%ProgramData%\GXBRIEL_ZAPRET\runtime\files\` | Payloads/Blobs | Embedded directory |

---

## 3. Storage Layer Partitioning & Elevation Fallback

In compliance with Master ТЗ v2:
- **System / Runtime Binaries (Elevated layer)**: `%ProgramData%\GXBRIEL_ZAPRET\runtime\`
- **Runtime Hostlists/Ipsets (Compiled winws input)**: `%ProgramData%\GXBRIEL_ZAPRET\runtime\lists\`
- **User Memory / Source-of-Truth**: `%LOCALAPPDATA%\GXBRIEL_ZAPRET\`
- **Fallback Rule**: If writing to `%ProgramData%` fails (e.g. non-elevated sandbox without admin rights), `AppPaths.cs` dynamically tests directory write access and falls back to `%LOCALAPPDATA%\GXBRIEL_ZAPRET\runtime\` without crashing.

---

## 4. Verification Evidence

Executed in automated test suite `tools/verify-stage-b.ps1`:
```text
[TEST 1] True Single-EXE Offline Verification
  Runtime deployed at: C:\ProgramData\GXBRIEL_ZAPRET\runtime
  [OK] winws2.exe hash verified: eb9807972c15f05a00416b0549d766a71c9186f8101d406e3cc6c16278164d9e
  [PASS] Test 1: True Single-EXE Offline Verification Passed!
```

Supply-chain integrity gate:
1. `EngineValidator.ValidateInstalledEngine()` computes the SHA-256 of all binaries on disk before launching `winws2.exe`.
2. Any hash mismatch or missing file triggers immediate atomic re-extraction from the embedded assembly resource.
3. No external internet access or GitHub repository downloads are required for bootstrap.
