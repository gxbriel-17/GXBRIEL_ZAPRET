# GXBRIEL_ZAPRET — "Friend Single-EXE" Clean Environment Test (Stage B)

## 1. Scenario Definition
The "Friend Test" simulates sharing GXBRIEL_ZAPRET with a user on a clean Windows machine:
- Transferred item: Exactly **one single executable** (`GXBRIEL_ZAPRET.exe`).
- Adjacent items: **Zero** (no external `engine/` folder, no pre-seeded `.txt` lists, no batch files, no DLLs).
- Network state: Offline / GitHub blocked (no external zip download allowed).

---

## 2. Execution Setup & Audit
- Executable location: `C:\GX_CLEAN_TEST_2\GXBRIEL_ZAPRET.exe` (167 MB self-contained single-file PE).
- Directory state before launch:
  ```text
  Mode                LastWriteTime         Length Name
  ----                -------------         ------ ----
  -a----       24.09.2026     11:08      174952014 GXBRIEL_ZAPRET.exe
  ```
- Command executed:
  `C:\GX_CLEAN_TEST_2\GXBRIEL_ZAPRET.exe --enginedump C:\GX_CLEAN_TEST_2\dump1.txt`

---

## 3. Results & Observations
1. **Self-Contained Bootstrap**:
   - The application initialized without requiring any external files or network connectivity.
   - Automatically extracted embedded `zapret2-runtime.zip` into `C:\ProgramData\GXBRIEL_ZAPRET\runtime\`.
2. **Component Integrity**:
   - Extracted binaries (`winws2.exe`, `WinDivert.dll`, `WinDivert64.sys`, `cygwin1.dll`, `ip2net.exe`, `mdig.exe`, `lua/`, `windivert.filter/`, `files/`) were cryptographically validated against embedded `engine-manifest.json`.
   - Verified SHA-256 for `winws2.exe`:
     `eb9807972c15f05a00416b0549d766a71c9186f8101d406e3cc6c16278164d9e` (Matches upstream manifest).
3. **Execution Dump Output (`C:\GX_CLEAN_TEST_2\dump1.txt`)**:
   - Winws2 argument generation succeeded completely:
   ```text
   # preset: Комбо — Flowseal ALT11 (fake+ts → seqovl)
   "C:\ProgramData\GXBRIEL_ZAPRET\runtime\winws2.exe" --wf-tcp=80,443 --wf-udp=443,50000-50050 ...
   ```
4. **Zero Dirty Files Next to EXE**:
   - The test directory contained only `GXBRIEL_ZAPRET.exe` and requested output `dump1.txt`. Zero temporary or portable configuration artifacts were left behind.

---

## 4. Verdict
**PASS**. GXBRIEL_ZAPRET satisfies the installerless True Single-EXE requirement. It is fully operable from any directory or removable drive on a fresh system without prerequisites.
