# TIA Portal MCP Server

An [MCP](https://modelcontextprotocol.io) server that lets an AI assistant (Claude Code, Claude Desktop, or any MCP client)
drive **Siemens TIA Portal V21** through the Openness API, and **PLCSIM Advanced V8.0** for simulation:
create projects and hardware, write PLC programs in **SCL and LAD**, build **WinCC Unified and Comfort** screens,
download to a virtual PLC and test the result, all from a chat.

> سيرفر MCP بيخلّي الذكاء الاصطناعي يتحكم في TIA Portal V21 و PLCSIM Advanced: يعمل المشروع، الـ Hardware، برامج SCL و LAD،
> شاشات WinCC Unified و Comfort، ويجرب كل ده على PLC افتراضي.

## What it can do (81 tools)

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
| WinCC Unified | screens, ~20 item types, tag binding, colour / visibility / enable dynamics, buttons, navigation, **alarms**, **trends**, **data logs** + logged tags, acquisition cycles, tag limits (`hmi_logging`) |
| WinCC Comfort | tags, whole-screen generator (button, text, I/O field, circle, bar, rectangle, line, navigation, visibility, enable), **panels with a preset start screen** (template) |
| Libraries | list, master copies, use library items in the PLC, global libraries |

Everything here was tested on a real TIA V21 installation; see [TIA_NOTES.md](TIA_NOTES.md) for the details,
the verified SimaticML formats and the many pitfalls ("gotchas") found along the way.

`tia_plc_security` reads a PLC's protection settings and, on explicit confirmation, removes confidential-data protection or sets the access level (test / PLCSIM projects only).

Every tool that changes something accepts `dry_run=true` (check and preview, change nothing), and every change is written to an audit log (`audit\audit-yyyy-MM.jsonl`), readable with `tia_audit_log`.

`tia_network` lists, reads, replaces, inserts or deletes a single network of a LAD/FBD block (SIMATIC SD text) and keeps the rest of the block as it is.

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

## Files

| File | Purpose |
|---|---|
| `TiaMcp.cs` | MCP server (stdio JSON-RPC), tool definitions and dispatch |
| `TiaOps.cs`, `ProjectOps.cs` | Project, blocks, tags, hardware, network, download, online |
| `LadOps.cs` | LAD generator |
| `HmiOps.cs`, `ComfortTemplate.cs` | WinCC Unified and Comfort |
| `LibOps.cs` | Libraries |
| `SimOps.cs`, `SimHost.cs` | PLCSIM Advanced host |
| `mcp-call.ps1` | Call one tool from PowerShell without an MCP client |
| `probes/` | Experiments and verified SimaticML samples |

## Known limits (Openness V21)

- Starting an HMI simulation can't be automated (no API); start it from TIA (right-click the HMI > Start simulation).
- WinCC Comfort alarms are not available in Openness.
- WinCC Unified can't be compiled through Openness (TIA compiles it when the simulation starts).

## License

MIT, see [LICENSE](LICENSE). Not affiliated with Siemens. TIA Portal, SIMATIC, WinCC and PLCSIM are trademarks of Siemens AG.
