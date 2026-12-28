# TunnelTree

[English](README.md) · [Русский](README.ru.md) · [Download releases](https://github.com/grig27/TunnelTree/releases)

**Visual multi-tunnel network manager for Windows, powered by sing-box.**

TunnelTree lets you create a tree of VPN and proxy connections, choose independent or cascaded exits, and route traffic from different applications and destinations through different branches. Instead of manually assembling a large sing-box configuration, you can configure and monitor your network topology in a desktop interface.

Built with C#, .NET and Avalonia. Network protocols are provided by the official [sing-box](https://github.com/SagerNet/sing-box) engine; TunnelTree does not implement its own VPN protocols or drivers.

## Why TunnelTree?

A single VPN endpoint is not always enough. You may need to reach a private office network and a home network at the same time, send selected traffic through an internet exit, and connect to a second VPN through the first without redirecting everything else.

For example, one TUN profile could contain the following topology:

```text
Computer (one TUN session)
├── Home VPN (WireGuard)        → home network
├── Office VPN (WireGuard)      → office network
├── Amsterdam (WireGuard)      → selected applications and domains
│   └── Singapore (WireGuard)  → a different set of applications and domains
└── Direct                     → remaining traffic
```

The same Amsterdam node can be both an exit for application traffic and the transport for its Singapore child. Configure the routing rules to select either exit. Direct is a routing action, not an additional VPN node. This is an example of a configuration, not a supplied server or VPN service.

## Features

- **Visual topology editor:** independent roots, nested connections, move and delete branches, explicit connection paths, reusable connection catalog.
- **One TUN session, multiple exits:** connect several branches in a single sing-box process and route to any node, including an intermediate node.
- **Policy-based routing:** exact domains, domain suffixes, IP/CIDR ranges, process names and executable paths; prioritized groups and rules with a direct or VPN default exit; text-based lists.
- **DNS configuration:** detect the system DNS before TUN starts, set bootstrap and application DNS independently, use a selected WireGuard DNS server, or split DNS according to domain rules.
- **Connection editors:** dedicated WireGuard form with INI import/export, a universal JSON Schema-driven form and a JSON editor sharing the same draft.
- **Monitoring:** active connections, current upload/download rates, total traffic, visual links between nodes, per-profile totals and estimated per-node traffic.
- **Diagnostics:** sing-box and application logs, engine information, masked configuration previews, configuration checks and network diagnostics.
- **Edit while connected:** saved changes do not replace the running configuration until you reconnect; the UI indicates when a reconnect is needed.
- **Portable Windows x64 builds:** Native AOT application, optional bundled sing-box, verified engine download if missing, system tray and English/Russian UI.

## Download and run

Go to [Releases](https://github.com/grig27/TunnelTree/releases) and download one of the Windows x64 archives:

| File | Contents |
| --- | --- |
| `TunnelTree-win-x64.zip` | Native AOT application without the engine |
| `TunnelTree-win-x64-full.zip` | Application with the pinned, verified official sing-box engine |
| `SHA256SUMS.txt` | SHA-256 checksums for both archives |

Extract the **entire** archive to a separate directory and start `TunnelTree.App.exe`. No separate .NET runtime installation is needed for the Native AOT package. If sing-box is missing, the application offers to download its pinned version or lets you select your own executable. It never silently installs an unverified update.

Run as administrator to use Windows TUN mode. Proxy mode can be used without establishing a system TUN.

The current target is **Windows x64**, and releases are pre-release builds. Other operating systems have not been verified. See [Current limitations](#current-limitations) before using TunnelTree for sensitive network workloads.

## Quick start

1. Open **Edit → Settings → Engine** and check the location and version of sing-box. With no explicit path, the application looks for `engine/sing-box.exe` next to the executable and the pinned development engine in `artifacts/sing-box/`. The system PATH is not used.
2. Open **Connection catalog**, add your own VPN or proxy settings and create a profile. For WireGuard, you can paste or import an INI configuration.
3. Open **Configure profile**. Select a catalog entry and add an independent connection (root), or select an existing node as the transport and add a new exit through that node (child). The preview shows the resulting chain from the computer to the exit.
4. For multiple branches, open **Routing / priorities**, enable explicit routing, choose the default exit and assign rules to individual nodes or Direct.
5. Use **Generate config** to inspect the masked JSON and **Check config** to validate it with sing-box before connecting.
6. Select Proxy or TUN mode and connect. In TUN mode, stop other profiles first, run as administrator and confirm the system route changes. A local mixed proxy remains available.
7. Monitor the selected profile, topology, active connections and logs. A Running status only means the engine process is alive; it is not proof of working VPN connectivity.

### Proxy and TUN modes

- **Proxy:** separate profiles may run at the same time using their own loopback ports. TunnelTree does not automatically change the Windows system proxy.
- **TUN:** one active TUN profile may contain several independent roots and cascades in one sing-box process. Configure interface addresses, MTU and strict routing in **Settings → TUN**. DNS sources are configured separately in **Settings → DNS**. Use TUN for process-based routing.

### Routing rules and cascades

Create groups and rules in **Routing / priorities**. Lower priority numbers are checked first: groups, then rules within each group. Equal priorities preserve list order. Use the drag handles, arrows, numeric priorities or sorting button to rearrange them. Disable a rule or group without deleting VPN nodes.

Supported condition types are IP/CIDR, exact domain, domain suffix, process name and executable path. Multiple values in a rule are alternatives (OR). You can enter values separated by commas or newlines. Each rule selects any configured exit, including an intermediate node, or Direct. For other traffic, explicitly choose the default exit.

Example rules:

| Match | Exit |
| --- | --- |
| `192.168.10.0/24` | Home VPN |
| `192.168.20.0/24` | Office VPN |
| `editor.exe` | Amsterdam |
| `example.com` (domain suffix) | Singapore via Amsterdam |
| Everything else | Direct |

To reuse an existing WireGuard node as transport, select that node and add a child. Do not duplicate its WireGuard client identity unnecessarily: two instances using the same peer credentials may interfere with each other. TunnelTree warns before adding another instance of the same WireGuard catalog entry.

Moving an existing branch preserves node IDs and routing references. Deleting a branch referenced by rules or a default exit requires an explicit decision about affected references; the catalog entry itself is retained. Removing rules may cause traffic to match a later rule or the default exit.

Tree and DNS edits are saved immediately in the profile editor; closing that editor does not undo them. The routing rule editor uses a draft with Save/Cancel. Changes saved while connected are staged for a subsequent reconnect; the active branch set is not changed in place.

## DNS

Bootstrap DNS (for establishing VPN connections) and application DNS are independent.

- **System DNS:** captures a suitable DNS address from the active physical/network interface before TUN starts, excluding TunnelTree's own TUN. The first eligible address is used. If detection fails, an explicit error is shown; there is no silent fallback to a public resolver.
- **Manual DNS:** use a directly reachable resolver or route the application resolver through the default exit.
- **WireGuard DNS:** choose a specific WireGuard node for all application DNS queries.
- **Split DNS:** matching exact-domain and domain-suffix rules select the DNS of the corresponding WireGuard exit, using routing priorities. Other domains use the common DNS. IP and process rules do not select a DNS server.
- **DNS strategy:** select the preferred or exclusive address family independently of WireGuard interface addresses.

Existing manual DNS settings retain their previous meaning. Optional network monitoring detects changes to the underlying network and flags affected profiles for reconnecting; it does not rewrite a live configuration.

When using WireGuard, the `DNS = IP[, IP...]` line in an INI file is stored as catalog metadata (`_tt_wireguard_dns`) and restored on export. The first DNS address is used; automatic fallback and DNS search suffixes are not implemented. A WireGuard DNS server must be reachable through the selected peer's AllowedIPs.

The sing-box `domain_resolver` field identifies the resolver used to establish a connection, not the DNS server reachable inside that connection. A literal resolver IP is converted into a named UDP resolver using the underlying transport (direct for a root, its parent for a child). Do not point a connection's bootstrap resolver at a DNS server that only becomes available through that same connection. Instead, use a suitable bootstrap resolver and select the WireGuard node as the application DNS source.

TUN DNS settings do not intercept application DNS in Proxy mode. A configured dialer resolver is handled separately.

## Monitoring and diagnostics

The main **Profiles** view displays the selected profile and its topology. The connection catalog has a separate tab. Active connections, sing-box logs, application logs and JSON previews are available in the collapsible lower panel.

- A green link represents observed download traffic, a blue link upload traffic, and a gray link no observed traffic or no data. Arrows describe the configured connection path from the computer to an exit, not a measured physical packet route.
- Profile totals use sing-box counters, including closed connections. Rates are averaged over the actual polling interval (approximately one second).
- Node counters marked with `≈` are estimates based on samples of active connections and their routes/detours. Short-lived connections can be missed; physical interface traffic and encapsulation overhead are not measured. Do not add the values of nodes in the same chain to calculate total traffic.
- After disconnecting, the final snapshot is retained in memory. A new engine session starts new counters. Unavailable API data is marked stale.

**Tools → sing-box diagnostics** provides process status, PID, memory, CPU time, API data, logs, configuration check results, masked runtime JSON, and on-demand inspection of interfaces and routing tables. API availability alone does not establish tunnel connectivity.

The sing-box log supports follow/pause and copying the retained buffer. Logs are bounded to 1,000 lines and 100 KB per profile (up to 64 profiles), and the list refreshes at most twice a second. Diagnostics polls the API only for the selected tab; large responses have a limited preview and can be copied in full.

The separate application log records version/commit, executable and settings paths, engine location, selected routing/DNS exits, process status and errors. The file is in `data/logs/application-*.log`; background logging is bounded to two 1 MiB files per session and keeps up to ten recent logs at startup. Open logs belonging to other processes are not removed. Raw configuration, passwords, private keys and the engine's stdout/stderr are not intentionally written to the application log. Local paths and identifiers may still be sensitive: always review exported logs before sharing.

### Edit while running

Settings, the catalog, rules and topology can be edited while a profile is running. Saving changes does not stop the engine. If the effective configuration differs, the application marks the profile as needing a reconnect.

Saved and active configurations can be inspected separately as masked JSON; the main topology and counters belong to the running session. Reconnect validates the new JSON with sing-box before stopping the old process. A successful check does not guarantee that the new connection will start or work; automatic rollback is not implemented. Deleting an active profile and downloading/replacing the engine while processes are running remain prohibited.

### Connection settings

**Node settings** shows the JSON of the selected node, with secrets masked by default. Choose **Edit connection** to change its catalog entry. The WireGuard editor, universal schema form and JSON editor work on a shared draft. Invalid input prevents switching to another representation; Cancel leaves the catalog unchanged. Updating a shared catalog entry affects all nodes that reference it. The editing form can contain real private keys.

### System tray and languages

**Settings → General → System Tray** enables minimize/close to tray by default. Start minimized and Start with Windows are opt-in. Hiding the window does not stop the engine or statistics. A click on the tray icon restores the same window; if tray registration fails, the taskbar window remains available. The tray menu can open the window, connections, logs, diagnostics and settings, or start/stop profiles. Exit stops the application-owned engine processes. A second launch activates the existing instance. Windows autostart does not automatically connect VPN profiles.

The UI supports English, Russian and the system language selection. Switch via **Settings → General → Language** without restarting the VPN session. English is the fallback language; JSON, WireGuard INI and identifiers are culture-independent.

## Build from source

Pinned development versions: .NET SDK 10.0.405, Avalonia 12.2.2. Windows x64 is the primary target.

```powershell
dotnet restore
dotnet build
dotnet run --project src/TunnelTree.App
```

The working development branch is `develop`; `main` is the published stable branch. Consult [AGENTS.md](AGENTS.md), [TODO.md](TODO.md) and [RESEARCH.md](RESEARCH.md) (Russian) for development rules, roadmap, experiments and validation history.

Console and headless GUI tests:

```powershell
dotnet run --project tests/TunnelTree.Schema.Tests -c Release
dotnet run --project tests/TunnelTree.Gui.Tests -c Release
```

### Native AOT (Windows x64)

Install .NET SDK 10 and Visual Studio Build Tools with Desktop development with C++, MSVC x64 and the Windows SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Publish-NativeAot.ps1
```

The output is `artifacts/publish/native-aot/win-x64/TunnelTree.App.exe`. In VS Code, use Ctrl+Shift+B → TunnelTree: Publish Native AOT (Windows x64).

Copy the entire output directory, including native Avalonia dependencies and `ru/TunnelTree.App.resources.dll`. The native self-check verifies configuration serialization, build identity and embedded schema access with dynamic code generation unavailable; it does not test the GUI or real VPN connectivity.

For localization, the UI uses .resx/ResourceManager, with English resources in `src/TunnelTree.App/Resources/Strings.resx` and Russian in `Strings.ru.resx`. Schema field translations reside in `Localization/en-US.json` and `ru-RU.json`. To add a language, create a matching `Strings.<culture>.resx`, update `SatelliteResourceLanguages` and add a language option to `LocalizationService`. Follow the existing resource-key and placeholder conventions; localization tests check coverage. `InvariantGlobalization` remains disabled.

### Build portable release packages

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Build-Release.ps1 -Version 0.1.0-alpha.5
```

The packages and their checksums appear in `artifacts/release/dist/`. The script uses a clean temporary directory; use `-OutputDirectory` for a new destination if the default directory is not empty. It checks for the executable and language resources and excludes managed application EXE DLLs and user configurations. Keep a backup before migrating your own `data` folder.

The pinned engine version and source ZIP SHA-256 are in `scripts/engine-package.json`. The download is asynchronous and cancelable; the checksum, ZIP structure and `sing-box version` are checked before replacing only the engine directory. The old engine directory is kept as an `engine.backup-*` backup. Release availability checks are informational. The full archive includes the original engine files, its source-code reference and GPL text.

The GitHub Actions release workflow builds Release, runs console/headless GUI tests, performs Native AOT publication and self-check, packages both ZIP files and publishes checksums with the release. Push a new `v*` tag on a verified commit **without `[skip ci]`**. A suffix such as `-alpha.5` creates a pre-release. Do not create the release manually before this workflow publishes it. Manual workflow dispatch builds artifacts only; it does not publish a release.

For startup measurements, pass the published executable to `scripts/Measure-Startup.ps1 -Executable`. Compare startup time, memory and total publication size on the same machine and with the same methodology.

## Current limitations

- Windows x64 is the verified build target. Other operating systems and all network configurations have not been tested.
- One active TUN profile is supported; several branches can share it. Multiple independent simultaneous TUN profiles, merging separate saved profiles into a TUN session and live in-place topology updates are not implemented.
- Traffic per node is an estimate, not physical WireGuard interface accounting.
- System DNS detection uses the first suitable address; complete Windows multi-interface/NRPT behavior, resolver failover and DNS search suffixes are not implemented.
- No verified kill switch, comprehensive DNS-leak protection or automatic rollback after a failed reconnect is claimed. Validate your own tunnels and fallback routes before relying on them.
- [Windows CI for the application code in alpha.5](https://github.com/grig27/TunnelTree/actions/runs/52244517682) passed 510 console tests and 141 headless GUI tests in each build configuration, including a real local proxy-process test. Native AOT and portable archive generation also passed. This is not a comprehensive real-world TUN, Wi-Fi transition or leak test.

## Data and privacy

Default configuration and settings are stored in `data/configuration.json` and `data/settings.json` next to the application. Older installations may store preferences in a separate `settings.json`. Different publication directories do not automatically share profiles.

Configuration and temporary files may contain real secrets. Do not commit credentials, private keys, passwords, VPN configurations or unreviewed diagnostic logs. Masking known secrets in logs does not guarantee that all exported information is safe to share.

## Feedback

Have an unusual topology or a routing scenario that existing clients make difficult? Open an [issue](https://github.com/grig27/TunnelTree/issues) with a simplified example, reproduction steps and masked diagnostics.

TunnelTree started as a real-world experiment in learning modern .NET and building a more intuitive tool for complex network routing. See the [Russian documentation](README.ru.md) for additional background and detailed development notes.
