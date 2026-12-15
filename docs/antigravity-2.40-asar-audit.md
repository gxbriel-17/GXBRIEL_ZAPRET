# Antigravity 2.40.0 ASAR audit

Audit date: 2026-12-15. The installed client remained running during inspection; its files were opened read-only.

## Local evidence

| Check | Result |
| --- | --- |
| Client version | 2.40.0.0 |
| `resources/app.asar` size | 7,635,095 bytes |
| `resources/app.asar` SHA-256 | `2B9919D7AFADF9209FECBDFF9EC967CD601A68FC562A14521AD866A99270E396` |
| ASAR package version | 2.40.0 |
| ASAR file entries | 1,197 |
| Per-file integrity | 1,197 verified, 0 failed, 0 skipped |
| GX component aggregate | `READ_ONLY_DIAGNOSTIC` (Language Server read-only schema + packed UI) |
| Electron `EnableEmbeddedAsarIntegrityValidation` fuse | Disabled |
| Electron `OnlyLoadAppFromAsar` fuse | Disabled |
| Archive mutation | None |
| Official eligibility evidence | `ACCOUNT_INELIGIBLE`, direct, fresh at 2026-12-15 13:29:00 UTC in an official Language Server log |
| Model request / model access | Not tested |
| Process route | Not verified; `AG_LS_PROXY` is unset and the physical snapshot had no established non-loopback TCP connections owned by Antigravity |

The inspector validates the ASAR Pickle bounds, rejects unsafe paths and links, reads the package version, verifies each file's SHA-256 whole-file and block hashes, and reports Electron fuses from the executable. When the client reports an ASAR, the WPF component row retains the existing unsupported-for-write state and displays this audit in its details. Restore remains governed by the pre-existing path-bound backup hash checks.

The two fuse values are evidence about Electron's packaged runtime settings, not evidence of Google account eligibility or model access. The SHA-256 entry checks are performed by this tool; the Electron embedded ASAR header validation is disabled in this installed build. The inspector does not modify the archive.

The Release headless status harness independently classified a fresh official `ACCOUNT_INELIGIBLE` event at `2026-12-15T13:29:00.4981877Z` with direct confidence. This establishes that the local Language Server log contains an official eligibility denial; it does not establish why Google denied the account, does not prove the state of a separate later login, and does not count as a model request. No auth/session data was extracted. A current process-route measurement was unavailable because the Antigravity process tree had zero established non-loopback TCP connections at inspection time; the installed app was idle on its plan-selection screen.

## Follow-up Windows measurement (2026-12-15 14:13–14:15 UTC)

The current Release build's transport-only relay harness was run without credentials, account login, settings changes, or installed-file writes. Its relay started; TLS verification succeeded for `cloudcode-pa.googleapis.com`, `daily-cloudcode-pa.googleapis.com`, and `cloudaicompanion-pa.googleapis.com`. Each anonymous `GET /` returned HTTP 404, which establishes TLS transport to those hosts only; it is not an authenticated API or model response.

While the harness ran, Windows reported an established TCP connection owned by the harness PID to the Google peer on port 443. `Find-NetRoute` for that observed peer selected interface `AmneziaVPN` (interface index 8). This is live route evidence for GX's diagnostic relay process on this machine. No Antigravity process existed during this measurement, so the official client's route remains unverified.

A separate Release `--antigravity-status` run completed read-only against installed Antigravity 2.40.0.0: aggregate `READ_ONLY_DIAGNOSTIC`, ASAR 1,197/1,197 verified, and `HashesUnchanged=true`. Language Server and CLI were detected as original/unpatched with no valid GX backup; ASAR writes remain unsupported. The model remains untested and this status run did not inspect account logs.

## Upstream format and version references

- Electron ASAR documents the Pickle header and per-file integrity structure: [electron/asar format](https://github.com/electron/asar/blob/main/README.md#format).
- Electron documents the embedded header hash and Windows executable integrity resource separately from per-file hashes: [ASAR Integrity](https://github.com/electron/website/blob/main/docs/latest/tutorial/asar-integrity.md).
- The current `antigravity-cn-community/Antigravity-Chinese-Localization` v2.40.0 release describes a version-specific file audit and localized archive workflow. It is useful as evidence of upstream file movement, not as evidence of account/model access, and its archive-writing workflow is outside this read-only change: [v2.40.0 release](https://github.com/antigravity-cn-community/Antigravity-Chinese-Localization/releases).
- `RendeRR/antigravity-patcher` changes auth and eligibility predicates and has no declared repository license in the audited snapshot. Do not reuse that patch logic: [repository](https://github.com/RendeRR/antigravity-patcher).
- `pdnczone/open-antigravity-patcher` is GPL-3.0 and changes eligibility/auth behavior; neither its code nor its bypass semantics are adopted: [repository](https://github.com/pdnczone/open-antigravity-patcher).
- `confeden/Antigravity` has no recognized open-source license in the audited snapshot and its local proxy has a separate security surface; no implementation is reused: [repository](https://github.com/confeden/Antigravity).

## Scope boundary

This change makes the existing status report more accurate for current packed installs. It does not patch Google auth, eligibility checks, account/region restrictions, model responses, or app.asar. The current installation is not modified while its processes are running. A future archive-writing feature would require a narrowly specified, non-auth change, a closed client, verified backup/rollback, and its own version-specific review and test evidence.
