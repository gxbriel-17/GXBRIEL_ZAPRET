# GXBRIEL_ZAPRET — List Architecture Audit (Stage B)

## Scope

This audit covers `LST-01`, `LST-02`, and the non-live portion of `LST-03`.

Evidence sandbox:

- AppData: `C:\GX_STAGEB_BUILDAB2_APPDATA_20260924111356`
- ProgramData runtime: `C:\GX_STAGEB_BUILDAB2_PROGRAMDATA_20260924111356\runtime`
- Command preview: `C:\GX_STAGEB_BUILDAB2_APP_20260924111356\dumpB.txt`

## Source Of Truth

| File | Kind | Creator | Reader | Notes |
| --- | --- | --- | --- | --- |
| `list-discord.txt` | hostlist | `HostlistService.SeedDefaults`, list update pipeline, user edits | `EngineService` via `{HOSTLIST:discord}` / selected custom hostlist | Present in AppData and materialized to ProgramData runtime when used. |
| `list-youtube.txt` | hostlist | `HostlistService.SeedDefaults`, list update pipeline, user edits | `EngineService` via `{HOSTLIST:youtube}` | Present in AppData and materialized to ProgramData runtime when used. |
| `list-exclude.txt` | exclude hostlist | `HostlistService.SeedDefaults`, user/list update edits | `EngineService` via `{EXCLUDE:exclude}` for catch-all/bypass-all profiles | Present in AppData and runtime; not used by the sampled allow-list command. |
| `list-general.txt` | hostlist | `HostlistService.SeedDefaults`, discovery/update pipeline | strategies that explicitly reference `{HOSTLIST:general}` | Present in AppData; materialized only when a selected strategy references it. |
| `list-lol.txt` | hostlist | `HostlistService.SeedDefaults`, BlitzFix/list update pipeline | strategies that explicitly reference `{HOSTLIST:lol}` | Present in AppData; materialized only when a selected strategy references it. |
| `tgproxy-fronts.txt` | hostlist | `HostlistService.SeedDefaults` from `CfProxyBalancer` | Telegram coverage profiles when enabled | Created in AppData; command usage depends on Telegram coverage setting/strategy. |
| `ipset-discord.txt` | ipset | `IpsetService.BuildDiscordIpsetAsync` | `EngineService` `{IPSET}` / `{IPSET:discord}` | Created on demand; absent in the sampled runtime because IP set build was not run. |
| `ipset-lol.txt` / `ipset-all.txt` | ipset | `HostlistService.UpdateAndParseOnlineDatabasesAsync` | explicit `{IPSET:lol}` / `{IPSET:all}` strategies | Created by list update/discovery pipeline. |
| `target-*.txt` | hostlist | `TargetService` / Discovery export | allow-list target scoping in `EngineService.ScopeCatchAllToTargets` | User/discovered source-of-truth under AppData. |

## Reader / Writer Map

| Component | Responsibility |
| --- | --- |
| `HostlistService.GetLists/Read/Write/AddDomain` | UI-visible list CRUD under AppData source-of-truth. |
| `HostlistService.MaterializeRuntimeList` | Copies the selected source list into `%ProgramData%\GXBRIEL_ZAPRET\runtime\lists\` immediately before command construction. |
| `HostlistService.ResolveRuntimeListFilePath` | Resolves `{HOSTLIST:name}` to a ProgramData runtime file path. |
| `HostlistService.ResolveRuntimeExcludeFilePath` | Resolves `{EXCLUDE:name}` to a ProgramData runtime file path. |
| `HostlistService.ResolveRuntimeIpsetFilePath` | Resolves `{IPSET:name}` to a ProgramData runtime file path. |
| `EngineService.BuildArguments` | Expands `{HOSTLIST}`, `{HOSTLIST:name}`, `{EXCLUDE:name}`, `{IPSET}`, and `{IPSET:name}` into actual `winws2` args. |
| `PresetImporter` | Normalizes imported Flowseal/zapret-style `%LISTS%...` references into GX tokens. |
| `DiscoveryService.ExportSelectedCandidates` | Writes discovered hostlists/ipsets into AppData source-of-truth. |
| `IpsetService` | Resolves domains and writes aggregated `ipset-*.txt` source files. |

## Runtime Evidence

Runtime list files after Build B headless command construction:

| Runtime file | Bytes | In sampled `winws2` args |
| --- | ---: | --- |
| `list-discord.txt` | 457 | yes |
| `list-youtube.txt` | 405 | yes |
| `list-exclude.txt` | 3130 | no, not referenced by the sampled allow-list strategy |

Sampled `winws2` hostlist arguments from `dumpB.txt`:

```text
--hostlist=C:\GX_STAGEB_BUILDAB2_PROGRAMDATA_20260924111356\runtime\lists\list-discord.txt
--hostlist=C:\GX_STAGEB_BUILDAB2_PROGRAMDATA_20260924111356\runtime\lists\list-youtube.txt
```

Both referenced files existed in ProgramData runtime at verification time.

## Verdict

- `LST-01`: verified for current list catalog, creator/reader mapping, runtime materialization, and sampled command-line presence.
- `LST-02`: verified for runtime materialization. `StageBPersistenceAndRuntimeTests.HostlistRuntimeMaterialization_UsesProgramDataRuntimeLists_ForEngineArgs` covers user hostlists, discovered hostlists, and discovered ipsets being copied to ProgramData runtime and referenced through runtime paths in engine args.
- `LST-03`: partially verified by headless command preview. Live process WMI/PowerShell command-line inspection remains pending because a real elevated `winws2` process was not launched in this pass.
