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
| Process route | A prior login-attempt snapshot associated active Antigravity and Language Server TCP connections with `AmneziaVPN` using their owner PIDs and the Windows route table. This establishes the selected Windows route for those observed sockets, not packet capture through WFP or model access. The updated checker uses each socket's local source address for its route lookup; the client must be running to remeasure. |

The inspector validates the ASAR Pickle bounds, rejects unsafe paths and links, reads the package version, verifies each file's SHA-256 whole-file and block hashes, and reports Electron fuses from the executable. When the client reports an ASAR, the WPF component row retains the existing unsupported-for-write state and displays this audit in its details. Restore remains governed by the pre-existing path-bound backup hash checks.

The two fuse values are evidence about Electron's packaged runtime settings, not evidence of Google account eligibility or model access. The SHA-256 entry checks are performed by this tool; the Electron embedded ASAR header validation is disabled in this installed build. The inspector does not modify the archive.

The Release headless status harness independently classified a fresh official `ACCOUNT_INELIGIBLE` event at `2026-12-15T13:29:00.4981877Z` with direct confidence. This establishes that the local Language Server log contains an official eligibility denial; it does not establish why Google denied the account, does not prove the state of a separate later login, and does not count as a model request. No auth/session data was extracted. The Antigravity process-route check is time-bound: during the user login attempt, established TCP connections owned by the selected app and Language Server resolved to `AmneziaVPN`; later, while the client was idle or closed, no live route could be re-measured. No request payload, token, cookie, or prompt was inspected.

## Follow-up Windows measurement (2026-12-15 14:13–14:15 UTC)

The current Release build's transport-only relay harness was run without credentials, account login, settings changes, or installed-file writes. Its relay started; TLS verification succeeded for `cloudcode-pa.googleapis.com`, `daily-cloudcode-pa.googleapis.com`, and `cloudaicompanion-pa.googleapis.com`. Each anonymous `GET /` returned HTTP 404, which establishes TLS transport to those hosts only; it is not an authenticated API or model response.

While the harness ran, Windows reported an established TCP connection owned by the harness PID to the Google peer on port 443. `Find-NetRoute` for that observed peer selected interface `AmneziaVPN` (interface index 8). This is live route evidence for GX's diagnostic relay process on this machine. No Antigravity process existed during this measurement, so the official client's route remains unverified.

A separate Release `--antigravity-status` run completed read-only against installed Antigravity 2.40.0.0: aggregate `READ_ONLY_DIAGNOSTIC`, ASAR 1,197/1,197 verified, and `HashesUnchanged=true`. Language Server and CLI were detected as original/unpatched with no valid GX backup; ASAR writes remain unsupported. The model remains untested and this status run did not inspect account logs.

The process-route checker now pairs Windows `GetExtendedTcpTable` owner-PID rows with the selected installation and asks `GetBestRoute2` using that connection's local source address and remote peer. TCP/IPv6 parsing follows the documented `MIB_TCP6ROW_OWNER_PID` layout. IPv4 and IPv6 loopback route tests pass without requiring an internet or IPv6 default route. A fresh read-only run at `2026-12-15T14:40:17Z` again found Antigravity 2.40.0.0 and unchanged file hashes, but returned `APP_NOT_RUNNING`; therefore the new source-bound checker has not yet remeasured the official client route on this machine.

## Upstream format and version references

- Electron ASAR documents the Pickle header and per-file integrity structure: [electron/asar format](https://github.com/electron/asar/blob/main/README.md#format).
- Electron documents the embedded header hash and Windows executable integrity resource separately from per-file hashes: [ASAR Integrity](https://github.com/electron/website/blob/main/docs/latest/tutorial/asar-integrity.md).
- The current `antigravity-cn-community/Antigravity-Chinese-Localization` v2.40.0 release describes a version-specific file audit and localized archive workflow. It is useful as evidence of upstream file movement, not as evidence of account/model access, and its archive-writing workflow is outside this read-only change: [v2.40.0 release](https://github.com/antigravity-cn-community/Antigravity-Chinese-Localization/releases).
- `RendeRR/antigravity-patcher` changes auth and eligibility predicates and has no declared repository license in the audited snapshot. Do not reuse that patch logic: [repository](https://github.com/RendeRR/antigravity-patcher).
- `pdnczone/open-antigravity-patcher` is GPL-3.0 and changes eligibility/auth behavior; neither its code nor its bypass semantics are adopted: [repository](https://github.com/pdnczone/open-antigravity-patcher).
- `confeden/Antigravity` has no recognized open-source license in the audited snapshot and its local proxy has a separate security surface; no implementation is reused: [repository](https://github.com/confeden/Antigravity).

## Scope boundary

This change makes the existing status report more accurate for current packed installs. It does not patch Google auth, eligibility checks, account/region restrictions, model responses, or app.asar. The current installation is not modified while its processes are running. A future archive-writing feature would require a narrowly specified, non-auth change, a closed client, verified backup/rollback, and its own version-specific review and test evidence.
## Release 4.0.15 read-only acceptance

The Release self-contained EXE was built from the current PR branch and run in headless read-only status mode against the installed Antigravity 2.40.0 path. It exited with code 0 and reported `Mode=ReadOnly`, ASAR v2.40.0, 1,197/1,197 verified files, zero failures, `CanPatch=false`, and `HashesUnchanged=true` for all discovered components. This confirms the Release inspector ran on the real installation and did not change it. The report contains no model response.

The resulting GXBRIEL_ZAPRET 4.0.15.0 EXE also launched as a responding Windows window from `%LOCALAPPDATA%\GXBRIEL_ZAPRET-4.0.15-final`. The protected `Program Files` installation was not replaced because this process did not have an elevated token. This is a user-profile run, not an administrator installation or screenshot acceptance.

At the latest idle headless check, `ProcessRoute=APP_NOT_RUNNING`; the earlier active-login sample remains the only direct route evidence in this audit. A fresh official `ACCOUNT_INELIGIBLE` server event was observed during the user's login attempt. No model request was accepted, so model access remains untested. Issue #80 remains open.

## Follow-up read-only inventory (2026-12-15 14:38 UTC)

A new run of the installed 4.0.15 Release harness reported Antigravity `2.40.0.0` x64 and `HashesUnchanged=true`. The Language Server and standalone `agy.exe` both classify as original/unpatched; `LanguageServer.TargetMatchesSavedOriginal=true`; no component has an applicable write plan or a restorable GX backup. `app.asar` remains byte-for-byte unchanged, SHA-256 `2B9919D7AFADF9209FECBDFF9EC967CD601A68FC562A14521AD866A99270E396`, 1,197/1,197 file integrity checks pass, and no write rule is enabled. PowerShell Authenticode checks returned `Valid`, signer `Google LLC`, for `Antigravity.exe`, `language_server.exe`, and `agy.exe`. Their hashes were unchanged from the previously recorded originals. At this observation Antigravity was closed, so `ProcessRoute=APP_NOT_RUNNING`; no model request was made.

The 4.0.16 route diagnostic now resolves a route using both the local source and remote destination addresses from each established public TCP socket, and verifies that each owning process belongs to the selected installation. This is stronger than a destination-only route lookup, but it remains a Windows route calculation; it is not packet capture or proof of TLS/API success. Proxy-to-loopback traffic is not inferred from the direct-socket result. The code also reports unverified process ownership instead of treating an inaccessible process path as proof that the client is stopped.

## Follow-up eligibility classification and live client observation

The official Antigravity 2.40.0 client later opened its plan-selection page and displayed: “Your current account is not eligible for Antigravity, because it is not currently available in your location.” No UI action was taken. While that page was open, the current Release read-only harness found 9 processes but 0 established TCP web connections owned by the selected installation (`NO_ACTIVE_WEB`). That is consistent with an onboarding page without an active web request; it is not evidence of a failed or verified route for a model request.

The same harness reported `READ_ONLY_DIAGNOSTIC`, `HashesUnchanged=true`, Language Server `Unpatched`, packed IDE writes unsupported, and no standalone `agy.exe` or VS Code component. ASAR remained read-only. No model request was sent.

Commit `a128ef9` recognizes the exact `ACCOUNT_INELIGIBLE` token and classifies the official location-availability sentence as `RegionNotSupported` before the general account-ineligible phrase. The Health Check page now surfaces that official-client eligibility state in a visible card, separate from network route and model availability. Local verification: 751 passed, 7 skipped, 0 failed; Release WPF build 0 warnings/errors. Windows CI passed at run 49569231879.

No compatible non-auth local change has been confirmed or applied, and model access remains untested. Issue #80 remains open.

## Release 4.0.16 current verification

The 4.0.16 self-contained build from commit `d48cc92` is running on the Windows desktop. Its SHA-256 is `F991133AFD10FCABA800BBCA8E1C8A37BC34EBF38AD4BF0546A87F2FC6EB7729`. A fresh headless status run exited with code 0 and found the installed Antigravity 2.40.0 files unchanged. Language Server and `agy.exe` are classified as `eligibility-read-only-v1`, `app.asar` passes 1,197/1,197 integrity checks, and `ProcessRoute=APP_NOT_RUNNING` because Antigravity was closed for the isolated read-only check. The patch button correctly reports zero applicable changes for this installation.

At 2026-12-15 15:07 UTC, a separate no-auth system transport check resolved `cloudaicompanion-pa.googleapis.com` to eight IPv4 records (no AAAA records returned), connected to TCP/443, and completed normal TLS certificate validation. No HTTP request, credentials, account data, or model prompt were sent. This establishes system-route DNS/TCP/TLS reachability only; it does not prove the Antigravity process's route, account eligibility, or model availability.

## Windows visual QA, 2026-12-16

The WPF Release window was rendered against the installed Antigravity using an isolated GX data profile and an `asInvoker` manifest for this QA run. The shipping manifest remains unchanged. The visual harness does not run startup maintenance or write Antigravity files. Both 1280×720 and 880×580 window sizes opened and rendered successfully. The path in the 1280×720 image is redacted.

![1280×720](images/antigravity-qa/antigravity-1280x720.png)

![880×580](images/antigravity-qa/antigravity-880x580.png)

The screenshots show real diagnostic data with no applicable patch. They do not establish patch application, an authenticated model response, or installation of the shipping build. Issue #80 remains open pending functional acceptance.
