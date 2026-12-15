# Antigravity Health Check: source audit and implementation decisions

**Reviewed:** 2026-12-15
**Scope:** source and test trees reachable from each named repository's current public default branch. This is a source review, not a runtime acceptance test. No competitor code was copied.

## Findings at a glance

| Capability | GXBRIEL (before this change) | Competitors (verified in source) | Conclusion |
|---|---|---|---|
| Installation discovery | Standard Windows locations, manual root and multiple-install selection; previously mixed read-only discovery with patch compatibility. | BenSouchet checks two Windows install paths and one workbench file. yhan-sun checks a few Unix paths and `PATH`. | Keep GX's manual and multi-install selection; report each component independently and never infer compatibility from discovery. |
| Version support | App executable version was displayed, but native component compatibility was inferred from byte signatures and could authorize writes. | yhan-sun scans x86-64 and ARM64 patterns; the inspected code does not establish compatibility with a product version. | Disable native/auth-gate writes; exact installer rule is the only remaining opt-in file mutation. Unknown schemas are `Unknown`/NO WRITE. |
| Modular checks | Separate patcher, discovery, proxy and route services existed; Doctor results were not shown as a dedicated UI flow. | Vezlin separates `collect -> analyze -> report -> render/repair`; BenSouchet uses typed blocks and a runner. | Add a Doctor stage list and pure evidence classification; retain component services instead of a rewrite. |
| Backups | GX stores a target-bound manifest and content-addressed original, checks SHA-256 and current target hash. | BenSouchet backs files up once and records timestamps/metadata, but inspected backup code has no digest or version validation. yhan-sun uses a `.bak` file and can scan it for the original pattern, without a hash or atomic restore in the inspected path. | Keep GX's exact-hash restore and strengthen its tests; never transplant weaker in-place backup patterns. |
| Safe restore / atomic writes | Temporary file plus same-volume replace; exact current and backup hashes required. | BenSouchet restore uses direct `copyFileSync`; yhan-sun writes the patched binary in place. | GX is stronger on integrity and write atomicity in the inspected paths. |
| Network diagnostics | Proxy test existed; new Doctor probes DNS, TCP, TLS and unauthenticated HTTP directly for IPv4/IPv6, and separately reports WinINET, WinHTTP default, and current-user auto-detect/PAC configuration without exposing endpoints. | Vezlin has bounded independent diagnostic collectors with transport-stage classification. | Adopt bounded independent evidence and distinguish transport from account/model access. VPN route and the effective Antigravity route remain unverified; a proxy configuration snapshot is not route evidence. |
| Eligibility analysis | Previously changed server-related fields and could treat local patch state as success. | Vezlin's Doctor defines a separate `GoogleAccount` diagnostic zone, but its patcher also performs eligibility bypasses. yhan-sun directly patches a native eligibility branch. | Keep Google denial explicit and diagnostic-only. No competitor bypass/ID/OAuth implementation is used. |
| Diagnostic reports | Existing product report; no dedicated Antigravity Doctor report in UI. | Vezlin uses an allowlist, bounded reads and suppresses raw errors; BenSouchet has structured runtime logs. | Add redacted Antigravity report with per-stage status, sanitized details and explicit `NOT_TESTED` model state. |
| Tests | GX has .NET tests for patch, recovery, monitor, routing and diagnostics; this change adds classifier/privacy cases. | BenSouchet includes Node tests for block order and retry behavior. Vezlin has a Rust `tests/` tree, fixtures and CI checks. The inspected yhan-sun root has no test directory. | Grow deterministic fixture coverage around state classification and backup integrity; do not claim every OS/network failure mode is simulated yet. |

## Project-by-project source notes

### `vezlin1/antigravity-bypass-russia`

- `src/doctor.rs` describes a deterministic pipeline that analyzes the same JSON diagnostics used by live collection and fixtures. It separates zones including `GoogleAccount`, and makes changes opt-in with backup/rollback expectations. Source: [doctor.rs](https://github.com/vezlin1/antigravity-bypass-russia/blob/main/src/doctor.rs).
- `src/diagnostics.rs` uses bounded reads, independent sections with a shared deadline, and omits raw error text from reports. It also inspects routes, DNS and local configuration, which are outside GX's Antigravity-only scope. Source: [diagnostics.rs](https://github.com/vezlin1/antigravity-bypass-russia/blob/main/src/diagnostics.rs).
- The repository has a `tests/` tree. The source additionally implements regional and network bypass behavior. We did **not** port those behaviors: their purpose includes bypassing Google-side eligibility, which conflicts with this task's invariant.
- The current branch has ongoing source/test activity in December 2026; repository history was inspected through the public commits endpoint. Activity is not evidence that a particular bypass works against Google's service.

### `BenSouchet/antigravity-patcher`

- `src/core/install.ts` has a small modular install detector, but only checks `%LOCALAPPDATA%\\Programs\\Antigravity` and `%PROGRAMFILES%\\Antigravity`; it uses forced `taskkill /F` before mutation. Source: [install.ts](https://github.com/BenSouchet/antigravity-patcher/blob/main/src/core/install.ts).
- `src/core/runner.ts` executes selected blocks in declared order and wires backup/restore helpers. Source: [runner.ts](https://github.com/BenSouchet/antigravity-patcher/blob/main/src/core/runner.ts).
- `src/core/backup-service.ts` saves file copies and timestamps, skipping a second backup when metadata already has an entry. The inspected implementation does not hash the copy or restore via an atomic replacement; it copies directly over the target. Source: [backup-service.ts](https://github.com/BenSouchet/antigravity-patcher/blob/main/src/core/backup-service.ts).
- The public tests include block-order and retry tests. They verify orchestration metadata/behavior, not real Google model access. The latest commit visible during review was a README update dated 2026-03-12; no claim is made about later private or unlisted work.

### `yhan-sun/antigravity-patcher`

- `patch_antigravity.py` searches a small set of Unix paths and `PATH`, scans native bytes for x86-64 and ARM64 patterns, and creates a `.bak` only if one does not already exist. The write path applies patch bytes to the live file rather than staging and atomically replacing it. Source: [patch_antigravity.py](https://github.com/yhan-sun/antigravity-patcher/blob/main/patch_antigravity.py).
- The inspected repository root has scripts and READMEs but no `tests/` directory. A backup filename and recognized byte pattern alone do not prove that the backup is intact or corresponds to the installed version.
- The latest public commit inspected was a README update dated 2026-07-16. This project directly alters an eligibility gate; none of that code is reused.

### `AvenCores/open-antigravity-patcher`

- The requested owner/repository returned GitHub 404 for metadata, commits and page access during this review. A similarly named `trustybird/AvenCores-open-antigravity-patcher` mirror/release exists, but its code cannot be attributed to the requested repository. No feature comparison is claimed for AvenCores.

### `daoif/anti-power`

- GitHub redirects the old repository to `mikessslxxx/anti-power`. Its current README describes a desktop session manager for App/CLI/VS Code, with session browsing, transcript export and cleanup; it is not currently an Antigravity patcher. The README says legacy patches were removed beginning with v4.0.0. Sources: [redirected repository](https://github.com/mikessslxxx/anti-power), [README section on legacy patches](https://github.com/mikessslxxx/anti-power#legacy-patches).
- Session export/cleanup is user-data management, not a feature to add to Health Check. Its GPL-3.0 license and separate MIT-licensed directory are not relevant because no code was copied.

## GXBRIEL changes informed by the audit

1. Pure classification of official-client evidence is separated from file mutation; log evidence is bounded and timestamped lines older than the freshness window are ignored.
2. Health Check exposes independent stage statuses and report copy, with IPv4/IPv6 DNS/TCP/TLS/HTTP transport separated from eligibility and model availability.
3. Report export is allowlist-shaped and sanitizes tokens, cookies, account identifiers, emails, URL credentials and local paths.
4. Recovery remains exact-hash based and uses temporary files, per-target OS file locks and atomic replacement. Health Check distinguishes missing, valid, invalid, unavailable and already-restored backups; invalid copies cannot authorize restore. Unrecognized component versions receive no writes.
5. Native Language Server, CLI and IDE eligibility/auth-gate mutations have been removed. The single remaining installer rule is narrowly scoped to a validated Hub binary/minimum version and does not claim model access.

## Gaps that remain explicit

- We do not verify Google's entitlement with the user's account or send a model prompt. Model availability remains `NOT_TESTED` until the user confirms a real response inside the official client.
- The direct probe does not prove which route the Antigravity process uses. Doctor now reads the current-user WinHTTP auto-detect/PAC snapshot and default WinHTTP proxy configuration, as well as WinINET, without changing settings or printing proxy endpoints. These values remain informational: VPN routing, per-process overrides and the effective route are not validated.
- Application version is recorded, but component-to-component release compatibility and official vendor signatures are not available for every discovered installation.
- The requested AvenCores repository was unavailable, and its features must not be inferred from a similarly named mirror.
- Deterministic tests cover independent address-family outcomes, injected TCP/TLS/HTTP failures, cancellation, stale log evidence, backup hash rejection, restore cancellation and target updates. They do not exercise real external Google access or require Google credentials.
- The PR CI validates the repository release workflow and test suite, but those passing gates do not prove every requested diagnostic matrix item. A loopback integration test now distinguishes a reachable HTTP CONNECT proxy from a failed Google API tunnel; actual proxy egress/Google response, the full component-version compatibility matrix, and post-restore whole-install integrity remain unverified. The tested Hub installer rejects a changed minimum-version validation signature.
- Current recovery tests prove exact backup hash rejection, successful restore round trips, cancellation before replacement, rejection when the vendor target changes, a real Windows sharing-lock failure at atomic replacement, and recovery after manifest commit. A separate child worker is forcibly terminated at four deterministic Apply/Restore checkpoints; tests verify the resulting target and backup hashes, retry behavior, OS lock release, and orphan temporary-file cleanup. These checkpoints do not simulate arbitrary instruction-level crashes or sudden power loss.

## Read-only observation of the local Windows installation (2026-12-15)

This is evidence about the one installation inspected on the development machine, not a compatibility claim for other releases:

- `Antigravity.exe`: ProductVersion `2.40.0.0`, FileVersion `2.40.0`, Authenticode `Valid`, signer `Google LLC`, SHA-256 `9E84B585134A02748A98DE45FC8218FB995ABC6BD15A48BB3ED667565D05306F`.
- `resources/bin/language_server.exe`: no ProductVersion/FileVersion metadata, signer metadata `Google LLC`, Authenticode `HashMismatch`, SHA-256 `5D41134146A37D01B7CEC6B35624CF39D9B34D6E1AC226CA226436CF48AC2C6F`.
- The current GX read-only schema analyzer classifies that Language Server as `LegacyModified` from the exact old `gxeligible` protobuf schema anchors. No file was modified during this inspection.
- The GX content-addressed backup manifest targets this exact path and component; its `PatchedHash` matches the current file and the saved original matches `OriginalHash`. The saved original's Authenticode status is `Valid` with signer `Google LLC`, but it has no ProductVersion/FileVersion metadata. No restore was performed.
- The newest available Antigravity log was stale relative to the classifier's 30-minute window (`NOT_TESTED_STALE_OR_MISSING`). It does not prove a current Google eligibility denial or the account-specific reason for an earlier `ineligible` result.

Conclusion: the inspected Language Server bytes no longer match their embedded Google signature and contain the prior eligibility-schema mutation. This proves local post-signing modification of that component, but not who made it, when it occurred, whether this was the only reason Antigravity returned `ineligible`, or whether the current account is eligible. An exact saved original currently verifies against its manifest and Google signature, so per-file restore is available; missing version metadata means its compatibility with the app's current release and whole-install integrity are not established. GX does not restore user files automatically.
