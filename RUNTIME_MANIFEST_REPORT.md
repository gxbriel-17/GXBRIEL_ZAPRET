# RUNTIME MANIFEST REPORT - Stage B

Date: 2026-09-24

## Result

GXBRIEL_ZAPRET now embeds the zapret2 runtime package as:

- `GXBRIEL_ZAPRET.engine.zapret2-runtime.zip`
- `GXBRIEL_ZAPRET.engine.engine-manifest.json`

Runtime extraction target:

- `%ProgramData%\GXBRIEL_ZAPRET\runtime\`
- Test override used for evidence: `C:\GX_STAGEB_PROGRAMDATA\runtime\`

## Embedded Components

Runtime package source:

- `artifacts\GXBRIEL_ZAPRET-release\engine`

Manifest-pinned required components:

- `winws2.exe`
- `WinDivert.dll`
- `WinDivert64.sys`
- `cygwin1.dll`
- `ip2net.exe`
- `mdig.exe`

Runtime package also includes required support folders:

- `lua\`
- `files\`
- `windivert.filter\`

## Verification Evidence

Clean single-EXE run:

- EXE: `C:\GX_CLEAN_TEST_2\GXBRIEL_ZAPRET.exe`
- Dump: `C:\GX_CLEAN_TEST_2\dump.txt`
- Extracted runtime: `C:\GX_STAGEB_PROGRAMDATA\runtime\`

Hash verification command checked all manifest-pinned binaries in:

- `C:\GX_STAGEB_PROGRAMDATA\runtime\engine-manifest.json`

All manifest-pinned SHA256 checks passed.

## Behavior

Startup now checks:

1. Runtime exists.
2. Installed version matches manifest version.
3. Manifest-pinned files exist.
4. SHA256 hashes match.

If checks pass, runtime is reused.

If checks fail, embedded runtime is extracted to a temporary stage directory, verified, and then copied into the runtime directory. GitHub download is not required for first-run bootstrap.
