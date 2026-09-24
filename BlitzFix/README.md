# Bundled BlitzFix

This directory is the endpoint-capture backend for the parent `GXBRIEL_ZAPRET` project.

Use the parent launcher:

```text
..\GXBRIEL_ZAPRET.cmd
```

Menu action `5` captures live Riot/League/Blitz connections and then imports validated domains and public IPv4 addresses into the generated LoL lists.

Data flow:

```text
tools\blitzfix-trace.ps1
  -> output\apptrace-*-endpoints.json
  -> ..\tools\import-blitzfix.ps1
  -> ..\profiles\lists\list-lol.txt
  -> ..\profiles\lists\ipset-lol.txt
```

The capture is read-only with respect to processes, services, firewall, autostart, and the active bypass. External list synchronization is disabled by the parent pipeline.

`input` contains optional TCPView exports. `output` contains current normalized traces. `archive` is managed by the trace script when duplicate historical outputs are found.
