# TIA Portal MCP Server

An [MCP](https://modelcontextprotocol.io) server that lets an AI assistant (Claude Code, Claude Desktop, or any MCP client)
drive **Siemens TIA Portal V21** through the Openness API, and **PLCSIM Advanced V8.0** for simulation:
create projects and hardware, write PLC programs in **SCL and LAD**, build **WinCC Unified and Comfort** screens,
download to a virtual PLC and test the result, all from a chat.

> سيرفر MCP بيخلّي الذكاء الاصطناعي يتحكم في TIA Portal V21 و PLCSIM Advanced: يعمل المشروع، الـ Hardware، برامج SCL و LAD،
> شاشات WinCC Unified و Comfort، ويجرب كل ده على PLC افتراضي.

## What it can do (82 tools)

| Area | Tools |
|---|---|
| Project | start TIA, open / create / close / save / save as, archive & retrieve, project tree, attributes |
| Hardware | catalog search, add devices, plug modules, IP / subnets, PROFINET IO, CPU attributes |
| PLC software | SCL import (FB/FC/OB/DB/UDT), **LAD generator** (`tia_build_lad`), XML import/export, compile, groups, tags |
| LAD generator | NO/NC contacts, AND/OR branches, NOT, P/N edges, coils, set/reset, SR/RS, TON/TOF/TP/TONR, CTU/CTD/CTUD, R_TRIG/F_TRIG, compare, math, move, **FB/FC calls** |
| Text formats | **SIMATIC SD** (`tia_sd`): blocks and UDTs as readable V21 text (LAD rungs, **FBD**, SCL, DB) for export and import, so LAD/FBD blocks can be written as plain text (syntax guide in the tool description); block attributes (`tia_block_attribute`) |
| Documentation | `tia_project_report`: one markdown file with hardware + order numbers, IP table, I/O lists, block list with "used by", UDT sources, watch tables, unused objects, HMI overview ([example](examples/project-report-AI-TEST.md)); `sim_test` reports ([example](examples/test-report-motor1.md)) |
| Commissioning | watch tables (`tia_watch_table`: create from a tag list, list, export, delete) |
| Analysis | **cross-references** (`tia_xref`: where a block / tag / UDT is used, per network, read/write; unused objects), PLC data types (`tia_udt`: list / export / import / delete) |
| PLCSIM Advanced | create / run / stop virtual PLCs, read & write tags (bulk), simulation speed (`sim_scale_factor`), download (PLCSIM only), go online / offline |
| Automated testing | `sim_test`: scripted steps (write inputs, wait, expect values with `>`/`<`/`==`...) on the running PLCSIM, markdown **PASS/FAIL report** saved to a file |
| WinCC Unified | screens, ~20 item types, tag binding, colour / visibility / enable dynamics, buttons, navigation, **alarms**, **trends**, **data logs** + logged tags, acquisition cycles, tag limits (`hmi_logging`), **text lists** (`hmi_text_list`) for symbolic I/O fields |
| WinCC Comfort | tags, whole-screen generator (button, text, I/O field, circle, bar, rectangle, line, navigation, visibility, enable), **panels with a preset start screen** (template) |
| Libraries | list, master copies, use library items in the PLC, global libraries |

Everything here was tested on a real TIA V21 installation; see [TIA_NOTES.md](TIA_NOTES.md) for the details,
the verified SimaticML formats and the many pitfalls ("gotchas") found along the way.

`tia_plc_security` reads a PLC's protection settings and, on explicit confirmation, removes confidential-data protection or sets the access level (test / PLCSIM projects only).

Every tool that changes something accepts `dry_run=true` (check and preview, change nothing), and every change is written to an audit log (`audit\audit-yyyy-MM.jsonl`), readable with `tia_audit_log`.

`tia_network` lists, reads, replaces, inserts or deletes a single network of a LAD/FBD block (SIMATIC SD text) and keeps the rest of the block as it is.

`hmi_text_list` creates, lists, exports, imports and deletes WinCC Unified text lists (`0=Stopped; 1=Running; 2..9=Fault`); bind one to a symbolic I/O field with `hmi_add_item type=symbolic_iofield` and the property `ResourceList`.

## Safety

- Downloads go **only to PLCSIM** (simulated) targets. The download and online tools refuse any real PLC or panel.
- The server makes an automatic project backup (`.zap21`) before the first change of each session.
- Nothing is saved until `tia_save_project` is called.

## Requirements

- Windows, **TIA Portal V21** with Openness, and your user in the Windows group **Siemens TIA Openness**
- **PLCSIM Advanced V8.0** (optional, for simulation)
- .NET Framework 4.8 (ships with Windows; the build uses its `csc.exe`, no SDK needed)

## Build

```powershell
.\build.ps1
```

It builds `TiaMcp.exe` (the MCP server) and `SimHost.exe` (the PLCSIM host, a separate process because PLCSIM instances
die when Openness is loaded in the same process). At the end it runs `allow-openness.ps1`, which adds the new exe to
TIA's Openness allow list (one UAC prompt) so TIA doesn't ask "allow access?" on every start.

## Register with your MCP client

Claude Code (`.mcp.json` in your project folder):

```json
{
  "mcpServers": {
    "tia-portal": {
      "command": "C:\\path\\to\\TiaOpennessTest\\TiaMcp.exe"
    }
  }
}
```

Then open TIA Portal (or let the assistant call `tia_start`) and start with `tia_status`.

## Setting up on a new PC

> بالعربي باختصار: لازم TIA Portal V21 بالظبط، وتكون عضو في جروب Siemens TIA Openness، وPLCSIM Advanced V8.0 لو هتعمل سيميوليشن.
> اعمل build بـ `build.ps1` (هتظهر نافذة UAC مرة واحدة)، وسجّل `TiaMcp.exe` في برنامج الـ MCP، وابدأ بـ `tia_status`.

1. **Check the versions.** The server is built against **TIA Portal V21** Openness and **PLCSIM Advanced V8.0** and
   looks for them in their default folders:
   - `C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48`
   - `C:\Program Files (x86)\Common Files\Siemens\PLCSIMADV\API\8.0`

   Other TIA versions (V19, V20) need the paths in `build.ps1`, `TiaMcp.cs`, `ProjectOps.cs` and `SimHost.cs` changed
   and a rebuild, and the SIMATIC SD tools (`tia_sd`, `tia_network`) need V21. If those folders are elsewhere on your PC,
   change the same paths.
2. **Openness access.** Add your Windows user to the group **Siemens TIA Openness** (Computer Management > Local Users
   and Groups > Groups), then sign out and in again.
3. **Get and build.** Clone the repository (the `.exe` files are not in it) and run `.\build.ps1` in PowerShell. It
   compiles both exes and asks once for administrator rights (UAC) to put `TiaMcp.exe` on TIA's Openness allow list.
   Without PLCSIM Advanced, the `SimHost.exe` step fails; the TIA tools still work and only the `sim_` tools are
   unavailable. After every rebuild the allow list must be updated again (`build.ps1` does it; otherwise answer
   "Yes to all" when TIA asks).
4. **Register** `TiaMcp.exe` with your MCP client (see above) using its full path on your PC, and restart the client.
5. **Try it.** Open TIA Portal and ask for `tia_status`. Without an MCP client you can call a tool from PowerShell:
   `.\mcp-call.ps1 -Tool tia_status`.
6. **For PLCSIM downloads:** give the PC's *Siemens PLCSIM Virtual Ethernet Adapter* a static IP in the same subnet as
   your PLC (Windows network settings, administrator). In a new project the assistant can prepare the PLC for PLCSIM
   itself (`tia_plc_security`, `tia_cpu_attribute PlcAccessControlConfiguration`, `tia_simulation_support`), and the
   PLCSIM certificate is trusted automatically on download.
7. **For HMI simulation with PLCSIM** (optional): in *Set PG/PC Interface* (`C:\Windows\SysWOW64\s7epatdx.cpl`) point
   the access point **S7ONLINE** to *Siemens PLCSIM Virtual Ethernet Adapter.TCPIP.1*. Set it back before you work
   with a real PLC.
8. **Comfort panels** (optional): the start-screen template behind `hmi_comfort_create` is stored in a library on each
   PC, so run `hmi_comfort_make_template` once on the new PC.

Downloads to real PLCs and panels are refused on purpose; this server only downloads to PLCSIM.

## Files

| File | Purpose |
|---|---|
| `TiaMcp.cs` | MCP server (stdio JSON-RPC), tool definitions and dispatch |
| `TiaOps.cs`, `ProjectOps.cs` | Project, blocks, tags, hardware, network, download, online |
| `LadOps.cs` | LAD generator |
| `HmiOps.cs`, `ComfortTemplate.cs` | WinCC Unified and Comfort |
| `LibOps.cs` | Libraries |
| `SimOps.cs`, `SimHost.cs` | PLCSIM Advanced host |
| `XrefOps.cs`, `WatchOps.cs`, `SdOps.cs`, `NetworkOps.cs`, `ReportOps.cs` | Cross-references, watch tables, SIMATIC SD, single networks, project report |
| `HmiLogOps.cs`, `HmiTextListOps.cs` | WinCC Unified data logs, text lists |
| `SecurityOps.cs` | PLC protection settings |
| `AuditOps.cs` | Audit log and dry run |
| `build.ps1`, `allow-openness.ps1` | Build, and TIA's Openness allow list |
| `mcp-call.ps1` | Call one tool from PowerShell without an MCP client |
| `probes/` | Experiments and verified SimaticML samples |

## Known limits (Openness V21)

- Starting an HMI simulation can't be automated (no API); start it from TIA (right-click the HMI > Start simulation).
- WinCC Comfort alarms are not available in Openness.
- WinCC Unified can't be compiled through Openness (TIA compiles it when the simulation starts).

## License

MIT, see [LICENSE](LICENSE). Not affiliated with Siemens. TIA Portal, SIMATIC, WinCC and PLCSIM are trademarks of Siemens AG.
