// TIA Portal V21 MCP server (stdio, JSON-RPC 2.0, newline-delimited) built on TIA Openness.
// Attaches to a running TIA Portal instance. Never downloads to a PLC and never saves unless asked.
// Build: see build.ps1 (uses the .NET Framework 4.8 csc that ships with Windows).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

static class Program
{
    internal const string ApiDir = @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";

    [STAThread]
    static int Main()
    {
        // Must be registered before any Siemens type is touched (they live in Server/Tia).
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        return Server.Run();
    }

    internal const string SimApiDir = @"C:\Program Files (x86)\Common Files\Siemens\PLCSIMADV\API\8.0";

    static Assembly Resolve(object sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name + ".dll";
        foreach (string dir in new[] { ApiDir, SimApiDir })
        {
            string file = Path.Combine(dir, name);
            if (File.Exists(file)) return Assembly.LoadFrom(file);
        }
        return null;
    }
}

class MethodNotFoundException : Exception { }

// Talks to SimHost.exe over a local named pipe; starts it (detached, hidden) when it is not running.
static class SimClient
{
    const string PipeName = "tia-mcp-simhost";
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

    static string Send(string op, Dictionary<string, object> args, int connectTimeoutMs)
    {
        using (var pipe = new System.IO.Pipes.NamedPipeClientStream(".", PipeName, System.IO.Pipes.PipeDirection.InOut))
        {
            pipe.Connect(connectTimeoutMs);
            var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
            var reader = new StreamReader(pipe, new UTF8Encoding(false));
            writer.WriteLine(Json.Serialize(new Dictionary<string, object> { { "op", op }, { "args", args ?? new Dictionary<string, object>() } }));
            var resp = Json.Deserialize<Dictionary<string, object>>(reader.ReadLine() ?? "{\"ok\":false,\"text\":\"No reply from SimHost\"}");
            string text = Convert.ToString(resp["text"]);
            if (!(resp["ok"] is bool) || !(bool)resp["ok"]) throw new Exception(text);
            return text;
        }
    }

    public static string Call(string op, Dictionary<string, object> args)
    {
        try { return Send(op, args, 500); }
        catch (TimeoutException) { }
        string exe = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "SimHost.exe");
        if (!File.Exists(exe)) throw new Exception("SimHost.exe not found next to TiaMcp.exe.");
        // UseShellExecute=true: no inherited handles, so SimHost never holds the MCP stdio pipes open.
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden });
        return Send(op, args, 20000);
    }

    public static string Shutdown()
    {
        try { return Send("shutdown", null, 500); }
        catch (TimeoutException) { return "SimHost is not running."; }
    }
}

static class Server
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 1000 };
    static StreamWriter Out;

    public static int Run()
    {
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        Out = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
        Out.AutoFlush = true;
        Log("TIA MCP server started.");

        string line;
        while ((line = stdin.ReadLine()) != null)
        {
            if (line.Trim().Length == 0) continue;
            Dictionary<string, object> msg;
            try { msg = Json.Deserialize<Dictionary<string, object>>(line); }
            catch (Exception e) { Log("Bad JSON: " + e.Message); continue; }

            object id;
            bool hasId = msg.TryGetValue("id", out id) && id != null;
            object m;
            string method = msg.TryGetValue("method", out m) ? m as string : null;
            if (method == null) continue; // a response from the client; nothing to do

            object p;
            var prms = (msg.TryGetValue("params", out p) ? p as Dictionary<string, object> : null) ?? new Dictionary<string, object>();

            try
            {
                object result = Handle(method, prms);
                if (hasId) Send(new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "result", result } });
            }
            catch (MethodNotFoundException) { if (hasId) SendError(id, -32601, "Method not found: " + method); }
            catch (Exception e) { if (hasId) SendError(id, -32603, Tools.Describe(e)); }
        }
        Tia.Detach();
        return 0;
    }

    static object Handle(string method, Dictionary<string, object> prms)
    {
        switch (method)
        {
            case "initialize":
                object pv;
                return new Dictionary<string, object>
                {
                    { "protocolVersion", prms.TryGetValue("protocolVersion", out pv) && pv is string ? pv : "2025-06-18" },
                    { "capabilities", new Dictionary<string, object> { { "tools", new Dictionary<string, object>() } } },
                    { "serverInfo", new Dictionary<string, object> { { "name", "tia-portal" }, { "version", "0.2.0" } } },
                    { "instructions", "Controls a running Siemens TIA Portal V21 through Openness. Start with tia_status. Changes are not saved until tia_save_project is called. The first attach shows an access dialog inside TIA Portal that the user must approve." }
                };
            case "ping":
                return new Dictionary<string, object>();
            case "tools/list":
                return new Dictionary<string, object> { { "tools", Tools.Definitions() } };
            case "tools/call":
                object n, a;
                string name = prms.TryGetValue("name", out n) ? n as string : null;
                var args = (prms.TryGetValue("arguments", out a) ? a as Dictionary<string, object> : null) ?? new Dictionary<string, object>();
                return Tools.Call(name, args);
        }
        if (method.StartsWith("notifications/")) return null;
        throw new MethodNotFoundException();
    }

    static void Send(object o) { Out.WriteLine(Json.Serialize(o)); }

    static void SendError(object id, int code, string message)
    {
        Send(new Dictionary<string, object>
        {
            { "jsonrpc", "2.0" }, { "id", id },
            { "error", new Dictionary<string, object> { { "code", code }, { "message", message } } }
        });
    }

    public static void Log(string s) { Console.Error.WriteLine("[tia-mcp] " + s); }
}

static class Tools
{
    static Dictionary<string, object> Prop(string type, string description)
    {
        return new Dictionary<string, object> { { "type", type }, { "description", description } };
    }

    static Dictionary<string, object> Def(string name, string description, Dictionary<string, object> props, params string[] required)
    {
        var schema = new Dictionary<string, object> { { "type", "object" }, { "properties", props ?? new Dictionary<string, object>() } };
        if (required.Length > 0) schema["required"] = required;
        return new Dictionary<string, object> { { "name", name }, { "description", description }, { "inputSchema", schema } };
    }

    const string PlcHelp = "PLC name (PLC software or device name). Optional when the project has exactly one PLC.";

    // Every tool that can change something gets a dry_run parameter.
    static List<object> WithDryRun(List<object> defs)
    {
        foreach (Dictionary<string, object> d in defs)
        {
            if (Audit.PureReadTools.Contains((string)d["name"])) continue;
            var props = (Dictionary<string, object>)((Dictionary<string, object>)d["inputSchema"])["properties"];
            props["dry_run"] = Prop("boolean", "true: check the target and show what would run, change nothing (logged in the audit log)");
        }
        return defs;
    }

    public static List<object> Definitions()
    {
        return WithDryRun(new List<object>
        {
            Def("tia_audit_log", "Show the audit log: every tool call that changed something (and every dry run), with time, arguments, project and result. Stored as audit\\audit-yyyy-MM.jsonl next to TiaMcp.exe.",
                new Dictionary<string, object>
                {
                    { "count", Prop("integer", "How many entries, newest last (default 30)") },
                    { "tool", Prop("string", "Only this tool") },
                    { "include_dry_runs", Prop("boolean", "Include dry runs (default true)") }
                }),
            Def("tia_status", "Show running TIA Portal processes, which one is attached, and the open project.", null),
            Def("tia_attach", "Attach to a specific running TIA Portal process (by PID from tia_status). Without process_id attaches to the first one.",
                new Dictionary<string, object> { { "process_id", Prop("integer", "TIA Portal process id") } }),
            Def("tia_open_project", "Open a TIA project file (.ap21) in the attached TIA Portal.",
                new Dictionary<string, object> { { "path", Prop("string", "Full path to the .ap21 file") } }, "path"),
            Def("tia_save_project", "Save the open project.", null),
            Def("tia_archive_project", "Back up the open project as a compressed .zap21 archive (last saved state). Default folder: 'Backups' next to the project folder, name with timestamp. The server also makes one automatic backup before the first change in each session.",
                new Dictionary<string, object>
                {
                    { "folder", Prop("string", "Target folder (optional)") },
                    { "name", Prop("string", "Archive file name (optional)") }
                }),
            Def("tia_retrieve_project", "Restore a .zap21 archive into an empty folder and open it. TIA must have no project open.",
                new Dictionary<string, object>
                {
                    { "archive", Prop("string", "Path to the .zap21 file") },
                    { "folder", Prop("string", "Empty target folder") }
                }, "archive", "folder"),
            Def("tia_save_project_as", "Save the open project into a new (empty or non-existing) folder; TIA continues on the new copy.",
                new Dictionary<string, object> { { "folder", Prop("string", "Target project folder, e.g. D:\\TIA Projects\\AI TEST") } }, "folder"),
            Def("tia_project_tree", "List devices, PLCs, program blocks (with groups), PLC data types and tag tables of the open project.", null),
            Def("tia_add_device", "Add a device (e.g. a CPU) to the project. Type identifier format: 'OrderNumber:6ES7 511-1AL03-0AB0/V4.0'.",
                new Dictionary<string, object>
                {
                    { "type_identifier", Prop("string", "Hardware type identifier, e.g. 'OrderNumber:6ES7 511-1AL03-0AB0/V4.0' or 'OrderNumber:6ES7 214-1AG40-0XB0/V4.6'") },
                    { "name", Prop("string", "Device item / PLC name, e.g. PLC_1") },
                    { "device_name", Prop("string", "Device (station) name. Defaults to name.") }
                }, "type_identifier", "name"),
            Def("tia_import_scl", "Create or overwrite blocks/UDTs from SCL source text (FUNCTION_BLOCK, FUNCTION, DATA_BLOCK, ORGANIZATION_BLOCK, TYPE ... ) by adding an external source and generating blocks from it.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "source_name", Prop("string", "External source name, e.g. Motor.scl (.scl added if no extension; use .db for DB-only, .udt for types)") },
                    { "scl", Prop("string", "Full SCL source text") },
                    { "group", Prop("string", "Optional block group path for newly created blocks, e.g. 'Motors' or 'Line1/Conveyors' (created if missing)") }
                }, "source_name", "scl"),
            Def("tia_create_block_group", "Create a program block group (folder), nested paths allowed, e.g. 'Line1/Conveyors'.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "path", Prop("string", "Group path separated by /") }
                }, "path"),
            Def("tia_move_block", "Move a block into a block group (created if missing). Empty group moves it to the root folder. Works via XML export/delete/import and restores the block if import fails.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "block", Prop("string", "Block name") },
                    { "group", Prop("string", "Target group path, '' for root") }
                }, "block", "group"),
            Def("tia_delete", "DESTRUCTIVE: delete a block, block_group (with all its blocks), tag, tag_table, device, or module (device + slot). Confirm with the user before calling. Nothing is saved automatically, so closing the project without saving undoes it.",
                new Dictionary<string, object>
                {
                    { "kind", Prop("string", "block | block_group | tag | tag_table | device | module") },
                    { "name", Prop("string", "Name of the object (for module: the device name; for block_group: the group path)") },
                    { "plc", Prop("string", PlcHelp) },
                    { "table", Prop("string", "Tag table, to narrow kind=tag") },
                    { "slot", Prop("integer", "Slot number, for kind=module") }
                }, "kind", "name"),
            Def("tia_rename", "Rename a block, block_group, tag, tag_table or device.",
                new Dictionary<string, object>
                {
                    { "kind", Prop("string", "block | block_group | tag | tag_table | device") },
                    { "name", Prop("string", "Current name (group path for block_group)") },
                    { "new_name", Prop("string", "New name") },
                    { "plc", Prop("string", PlcHelp) },
                    { "table", Prop("string", "Tag table, to narrow kind=tag") }
                }, "kind", "name", "new_name"),
            Def("tia_catalog_search", "Search the TIA hardware catalog by article number or text (e.g. '6ES7 521', 'DI 16x24VDC', 'ET 200SP'). Returns article number, version and the type identifier to use with tia_add_device / tia_plug_module.",
                new Dictionary<string, object>
                {
                    { "filter", Prop("string", "Search text") },
                    { "max", Prop("integer", "Max results, default 40") }
                }, "filter"),
            Def("tia_list_hardware", "List the hardware of a device (or all devices): racks, slots, modules, type identifiers, I/O addresses, Ethernet nodes (IP/mask/subnet), PROFINET IO systems.",
                new Dictionary<string, object> { { "device", Prop("string", "Device name (optional)") } }),
            Def("tia_plug_module", "Plug a module (DI/DQ/AI/AQ/CP/...) into a rack slot of a device. Find the type identifier with tia_catalog_search; a plain article number is also accepted.",
                new Dictionary<string, object>
                {
                    { "device", Prop("string", "Device name, e.g. PLC_1") },
                    { "type_identifier", Prop("string", "e.g. 'OrderNumber:6ES7 521-1BL00-0AB0/V2.2' or just '6ES7 521-1BL00-0AB0'") },
                    { "slot", Prop("integer", "Rack slot number (S7-1500: CPU is slot 1, modules from 2)") },
                    { "name", Prop("string", "Module name (optional)") }
                }, "device", "type_identifier", "slot"),
            Def("tia_set_network", "Set the IP address / subnet mask of a device's Ethernet (PROFINET) interface and optionally connect it to a subnet (created if missing).",
                new Dictionary<string, object>
                {
                    { "device", Prop("string", "Device name") },
                    { "ip", Prop("string", "IP address, e.g. 192.168.0.1") },
                    { "subnet_mask", Prop("string", "e.g. 255.255.255.0") },
                    { "subnet", Prop("string", "Subnet name to connect to, e.g. PN/IE_1") },
                    { "interface", Prop("string", "Interface name when the device has several (e.g. 'PROFINET interface_2')") }
                }, "device"),
            Def("tia_connect_io_device", "Assign a PROFINET IO device (e.g. an ET 200SP or a drive) to a PLC's PROFINET IO system, creating the subnet and IO system if needed.",
                new Dictionary<string, object>
                {
                    { "io_device", Prop("string", "IO device name") },
                    { "controller", Prop("string", "Controller (PLC) device name") },
                    { "subnet", Prop("string", "Subnet name if one must be created, default PN/IE_1") }
                }, "io_device", "controller"),
            Def("tia_project_attribute", "Read or set a project attribute (e.g. the 'support simulation during block compilation' setting PLCSIM needs). No name: list attributes (optionally filtered). Name only: read. Name + value: set.",
                new Dictionary<string, object>
                {
                    { "filter", Prop("string", "Substring filter when listing, e.g. Simulation") },
                    { "name", Prop("string", "Attribute name") },
                    { "value", Prop("string", "New value") }
                }),
            Def("tia_cpu_attribute","Read or set a CPU (device item) attribute. No name: list all attributes with values and enum options. Name only: read it. Name + value: set it (enums by name). Security-related attributes weaken protection when lowered: confirm with the user first.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "name", Prop("string", "Attribute name, e.g. PlcAccessControlConfiguration") },
                    { "value", Prop("string", "New value") }
                }),
            Def("tia_plc_security", "Read or change a PLC's protection settings. action get (default) lists confidential-configuration-data protection, access level and access control. unprotect_config_data removes 'Protect confidential PLC configuration data'; unprotect_download_data disables the additional protection of downloadable configuration data; set_access_level sets the access level. Changes need confirm=true: ask the user first, test / PLCSIM projects only. Access control itself is set with tia_cpu_attribute PlcAccessControlConfiguration.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "action", Prop("string", "get | unprotect_config_data | unprotect_download_data | set_access_level") },
                    { "level", Prop("string", "For set_access_level, e.g. FullAccess") },
                    { "confirm", Prop("boolean", "Must be true for any change, after the user agreed") }
                }),
            Def("tia_network", "Read or edit single networks of a LAD/FBD block (via SIMATIC SD; the other networks are kept). action list (default): networks with number, language, title. read: one network (index) or all, as SD text with plain titles. replace: network index gets text. insert: text goes after network index (0 = first). delete: removes network index. text = SD network body (RUNG ... END_RUNG lines, see tia_sd for the syntax) or a full '{ S7_Language := \"LAD\"; S7_NetworkTitle := \"..\" } NETWORK ... END_NETWORK'. A body-only replace keeps the old title and language. Compile afterwards.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "block", Prop("string", "Block name") },
                    { "action", Prop("string", "list (default) | read | replace | insert | delete") },
                    { "index", Prop("integer", "Network number (1-based); for insert, the network to insert after (0 = at the start)") },
                    { "text", Prop("string", "SD text of the network for replace / insert") },
                    { "title", Prop("string", "Network title (sets or replaces it)") },
                    { "language", Prop("string", "Network language, e.g. LAD or FBD (default: as the network replaced / its neighbour)") }
                }, "block"),
            Def("tia_change_cpu_type","Change a PLC's CPU article number or firmware version (device replacement), e.g. 'OrderNumber:6ES7 511-1AL03-0AB0/V3.0'. Note: firmware V3.1+ requires a password for confidential PLC configuration data and trusted (TLS) communication; lower firmware removes those protections, so confirm with the user and only do it for test/simulation projects.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "type_identifier", Prop("string", "New type identifier (from tia_catalog_search)") }
                }, "type_identifier"),
            Def("tia_download_to_plcsim","Download a PLC (hardware + software) to a PLCSIM Advanced instance through the PLCSIM virtual Ethernet adapter. Refuses any non-PLCSIM target. The PLCSIM instance must be powered on with the same IP as the PLC in the project, and the PC's 'Siemens PLCSIM Virtual Ethernet Adapter' must have an IP in that subnet.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "pc_interface", Prop("string", "PG/PC interface, default 'Siemens PLCSIM Virtual Ethernet Adapter'") },
                    { "hardware", Prop("boolean", "Download hardware configuration, default true") },
                    { "software", Prop("boolean", "Download software, default true") }
                }),
            Def("hmi_tree", "List HMIs (Unified and Comfort/Advanced) with their PLC connections, screens, screen items and HMI tags.",
                new Dictionary<string, object> { { "hmi", Prop("string", "HMI device name (optional)") } }),
            Def("hmi_connect_plc", "Create an integrated HMI connection between an HMI (Unified or Comfort) and a PLC on the same subnet. Needed before binding HMI tags to PLC tags.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "plc", Prop("string", PlcHelp) }
                }),
            Def("hmi_add_tag", "Create/update an HMI tag. With plc_tag it is bound to a PLC tag through the integrated connection (symbolic, works with optimized DBs, e.g. 'Motor1_Run' or 'DB_Motor1.Run'); without plc_tag it is an internal tag (give data_type). Works for Unified and Comfort. Comfort: bound by absolute address resolved from the PLC tag tables (I/Q/M tags; optimized DB members not possible), or pass an address like '%M10.0' with data_type.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "name", Prop("string", "HMI tag name") },
                    { "plc_tag", Prop("string", "PLC tag or DB member, e.g. Start_PB or DB_Motor1.Run") },
                    { "connection", Prop("string", "Connection name (default: the only one)") },
                    { "table", Prop("string", "HMI tag table (optional)") },
                    { "data_type", Prop("string", "For internal tags, e.g. Bool, Int, Real") }
                }, "name"),
            Def("hmi_create_screen", "WinCC Unified: create a screen (or update size/color of an existing one).",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "name", Prop("string", "Screen name") },
                    { "width", Prop("integer", "Width in px (default: panel size)") },
                    { "height", Prop("integer", "Height in px") },
                    { "back_color", Prop("string", "#RRGGBB") },
                    { "start_screen", Prop("boolean", "Make it the runtime start screen (the first screen becomes start screen automatically)") }
                }, "name"),
            Def("hmi_add_item", "WinCC Unified: add an object to a screen. Types: button, iofield, text, circle, rectangle, ellipse, line, bar, gauge, slider, toggle, clock, alarm_control, trend_control, symbolic_iofield, textbox, graphic (or any Hmi* class name). Options: tag binds ProcessValue (iofield/bar/gauge/slider); color_tag + on_color/off_color makes a Bool-driven lamp (BackColor); press_tag makes a momentary push button (true while pressed); toggle_tag toggles a Bool on release; goto_screen changes screen; on_click_script is raw JavaScript for the release event; properties sets any other property (e.g. {\"BackColor\":\"#2060C0\",\"OutputFormat\":\"{F2}\"}).",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "screen", Prop("string", "Screen name") },
                    { "type", Prop("string", "Object type") },
                    { "name", Prop("string", "Object name, unique on the screen") },
                    { "left", Prop("integer", "X in px") },
                    { "top", Prop("integer", "Y in px") },
                    { "width", Prop("integer", "Width in px (default 120)") },
                    { "height", Prop("integer", "Height in px (default 40)") },
                    { "text", Prop("string", "Caption text (button/text)") },
                    { "tag", Prop("string", "HMI tag for the process value") },
                    { "color_tag", Prop("string", "Bool HMI tag that switches BackColor") },
                    { "on_color", Prop("string", "Color when 1, default #00C000") },
                    { "off_color", Prop("string", "Color when 0, default #808080") },
                    { "press_tag", Prop("string", "Button: HMI tag set true while pressed") },
                    { "toggle_tag", Prop("string", "Button: HMI tag toggled on release") },
                    { "goto_screen", Prop("string", "Button: screen to open on release") },
                    { "on_click_script", Prop("string", "Button: JavaScript for the release event") },
                    { "min", Prop("number", "Bar/gauge/slider: scale minimum") },
                    { "max", Prop("number", "Bar/gauge/slider: scale maximum") },
                    { "visible_tag", Prop("string", "Bool HMI tag: item visible while 1 ('!Tag' = visible while 0)") },
                    { "enable_tag", Prop("string", "Bool HMI tag: item operable while 1 ('!Tag' = while 0)") },
                    { "trend_tags", Prop("string", "trend_control: comma-separated HMI tags, one trend each, e.g. 'Speed,Level'") },
                    { "properties", new Dictionary<string, object> { { "type", "object" }, { "description", "Extra properties by name; dotted paths reach sub-parts, e.g. {\"Font.Size\":20,\"StraightScale.EndValue\":1500}" } } }
                }, "screen", "type", "name", "left", "top"),
            Def("hmi_set_properties", "WinCC Unified: change properties of an existing screen item (dotted paths allowed, e.g. 'Font.Size', 'BackColor', 'Left'), and/or its scale range with min/max.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "screen", Prop("string", "Screen name") },
                    { "item", Prop("string", "Item name") },
                    { "min", Prop("number", "Scale minimum") },
                    { "max", Prop("number", "Scale maximum") },
                    { "properties", new Dictionary<string, object> { { "type", "object" }, { "description", "Properties to set" } } },
                    { "scripts", new Dictionary<string, object> { { "type", "object" }, { "description", "Script dynamizations by property: JavaScript returning the value, re-run when the tags it reads change, e.g. {\"Left\":\"return 28 + Tags('Pos').Read() * 7.2;\"} makes an item move with a tag. Replaces an existing dynamization on that property." } } }
                }, "screen", "item"),
            Def("hmi_delete", "WinCC Unified: delete a screen, a screen item ('Screen/Item') or an HMI tag. Confirm with the user first.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "kind", Prop("string", "screen | item | tag") },
                    { "name", Prop("string", "Name (item: 'Screen/Item')") }
                }, "kind", "name"),
            Def("hmi_compile", "Compile an HMI (Unified or Comfort) and return errors/warnings.",
                new Dictionary<string, object> { { "hmi", Prop("string", "HMI device name (optional if only one)") } }),
            Def("hmi_comfort_import_screen", "Comfort/Advanced: import a screen from SimaticML XML (Hmi.Screen.Screen). Use hmi_comfort_export_screen on an existing screen to get the format.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "xml", Prop("string", "SimaticML document") }
                }, "xml"),
            Def("hmi_comfort_export_screen", "Comfort/Advanced: export a screen as SimaticML XML.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "screen", Prop("string", "Screen name") }
                }, "screen"),
            Def("hmi_add_alarm", "WinCC Unified: create/update an alarm. discrete: raised when bit 'bit' of 'tag' is 1. analog: raised when tag <condition> value. Show them with an alarm_control item.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "kind", Prop("string", "discrete (default) | analog") },
                    { "name", Prop("string", "Alarm name") },
                    { "tag", Prop("string", "HMI tag that triggers it") },
                    { "bit", Prop("integer", "discrete: bit number in the tag (default 0, Bool tags: 0)") },
                    { "condition", Prop("string", "analog: > >= < <= == <>") },
                    { "value", Prop("number", "analog: limit value") },
                    { "text", Prop("string", "Alarm text shown in runtime") },
                    { "alarm_class", Prop("string", "Alarm class (default 'Alarm'; e.g. 'Warning')") }
                }, "name", "tag"),
            Def("hmi_comfort_make_template", "Comfort: save a panel (whose runtime start screen is set) as a clean template in the tool's Templates library, so new panels get a ready start screen (Openness can't set it). One-time per panel type.",
                new Dictionary<string, object>
                {
                    { "device", Prop("string", "Comfort device whose start screen is set, e.g. HMI_Comfort") },
                    { "start_screen", Prop("string", "Its start screen name (default Main)") },
                    { "template", Prop("string", "Template name (default Comfort_<order number>)") }
                }, "device"),
            Def("hmi_comfort_create", "Comfort: create a panel from a template (start screen preset), optionally set IP/subnet and connect to a PLC.",
                new Dictionary<string, object>
                {
                    { "name", Prop("string", "New device name") },
                    { "template", Prop("string", "Template name (optional when only one exists)") },
                    { "ip", Prop("string", "IP address, e.g. 192.168.10.32") },
                    { "subnet", Prop("string", "Subnet, e.g. PN/IE_1") },
                    { "plc", Prop("string", "PLC to connect (integrated connection)") }
                }, "name"),
            Def("hmi_comfort_import_textlist", "Comfort: import a text list from SimaticML XML (overwrites a list of the same name).",
                new Dictionary<string, object> { { "hmi", Prop("string", "HMI device name") }, { "xml", Prop("string", "SimaticML document") } }, "xml"),
            Def("hmi_comfort_export_textlist", "Comfort: export a text list as SimaticML XML (with defaults).",
                new Dictionary<string, object> { { "hmi", Prop("string", "HMI device name") }, { "name", Prop("string", "Text list name") } }, "name"),
            Def("hmi_download_info", "List the download modes / PG-PC interfaces / targets Openness offers for an HMI (read-only).",
                new Dictionary<string, object> { { "hmi", Prop("string", "HMI device name") } }),
            Def("hmi_download", "Download an HMI to a SIMULATED runtime only (refuses real panels). Use hmi_download_info to pick mode/pc_interface/target.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name") },
                    { "mode", Prop("string", "Mode name (default first)") },
                    { "pc_interface", Prop("string", "PG/PC interface (part of name)") },
                    { "target", Prop("string", "Target interface (part of name)") },
                    { "address", Prop("string", "Target address, e.g. 127.0.0.1") }
                }),
            Def("tia_go_online", "Go online in TIA with a PLC through the PLCSIM virtual adapter (PLCSIM only, never a real PLC).",
                new Dictionary<string, object> { { "plc", Prop("string", "PLC name (optional if only one)") } }),
            Def("tia_go_offline", "Go offline with a PLC in TIA.",
                new Dictionary<string, object> { { "plc", Prop("string", "PLC name (optional if only one)") } }),
            Def("tia_simulation_support", "Read or set the project option 'Support simulation during block compilation'.",
                new Dictionary<string, object> { { "enable", Prop("boolean", "true/false to set; omit to read") } }),
            Def("tia_start", "Start TIA Portal V21 (with its UI) if it is not running, wait until it is ready and attach; optionally open a project. Use after a TIA crash or on a fresh PC session.",
                new Dictionary<string, object>
                {
                    { "project", Prop("string", "Project file (.ap21) to open, optional") },
                    { "timeout_s", Prop("integer", "Max seconds to wait for TIA to start (default 300)") }
                }),
            Def("tia_close_project", "Close the open project. Saves first unless save=false (then unsaved changes are lost: confirm with the user).",
                new Dictionary<string, object> { { "save", Prop("boolean", "Save before closing (default true)") } }),
            Def("tia_create_project", "Create a new empty TIA project and open it (no other project may be open).",
                new Dictionary<string, object>
                {
                    { "folder", Prop("string", "Parent folder, e.g. D:\\TIA Projects") },
                    { "name", Prop("string", "Project name (a sub-folder with this name is created)") }
                }, "folder", "name"),
            Def("tia_build_lad", "Build (or replace) a LAD FB/FC from a JSON description and import it. Each network: {title, comment, logic, outputs}. " +
                "logic (omit = always true): {\"no\":op} | {\"nc\":op} | {\"and\":[..]} | {\"or\":[..]} | {\"not\":logic} | {\"p\":op, \"mem\":op} / {\"n\":op, \"mem\":op} (edge contacts, mem = Bool edge memory) | {\"cmp\":\">\"|\">=\"|\"<\"|\"<=\"|\"==\"|\"<>\", \"type\":\"Real\", \"in1\":op, \"in2\":op}. " +
                "outputs (all driven in parallel by the logic): {\"coil\":op} | {\"set\":op} | {\"reset\":op} | {\"sr\":op, \"reset_by\":op, \"q\":op?} | {\"rs\":op, \"set_by\":op, \"q\":op?} | " +
                "{\"timer\":\"TON|TOF|TP|TONR\", \"instance\":\"T1\", \"pt\":\"T#5S\", \"reset_by\":op? (TONR), \"q\":op?, \"et\":op?} | " +
                "{\"counter\":\"CTU|CTD|CTUD\", \"instance\":\"C1\", \"pv\":10, \"reset_by\":op?, \"load_by\":op?, \"down_by\":op (CTUD), \"q\":op?, \"qd\":op? (CTUD), \"cv\":op?, \"type\":\"Int\"} | " +
                "{\"edge\":\"R_TRIG|F_TRIG\", \"instance\":\"RT1\", \"clk\":op, \"q\":op} | {\"call\":\"FB_x|FC_x\", \"instance\":\"#Multi\"|\"DB_x\" (FB; global DB created if missing), \"params\":{\"In\":op, \"Out\":op, \"Ret_Val\":op}} | " +
                "{\"math\":\"Add|Sub|Mul|Div\", \"type\":\"Real\", \"in1\":op, \"in2\":op, \"out\":op} | {\"move\":op, \"out\":op}. " +
                "Operands: PLC tag or DB member ('Start_PB', 'DB_Motor1.Run'), '#local' for the block interface, constants (TRUE, 10, 1.5, T#5S). Timer/counter instances are declared automatically as multi-instances (FB only).",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", "PLC name (optional if only one)") },
                    { "name", Prop("string", "Block name") },
                    { "type", Prop("string", "FB (default) or FC") },
                    { "number", Prop("integer", "Block number (default: automatic)") },
                    { "group", Prop("string", "Block group path (created if missing)") },
                    { "comment", Prop("string", "Block comment") },
                    { "interface", new Dictionary<string, object> { { "type", "object" }, { "description", "Extra interface members by section: {\"Input\":[{\"name\":\"Start\",\"type\":\"Bool\"}], \"Static\":[...], \"Output\":[...], \"InOut\":[...], \"Temp\":[...]}" } } },
                    { "networks", new Dictionary<string, object> { { "type", "array" }, { "items", new Dictionary<string, object> { { "type", "object" } } }, { "description", "Networks, e.g. [{\"title\":\"Motor\",\"logic\":{\"and\":[{\"or\":[{\"no\":\"Start_PB\"},{\"no\":\"Motor1_Run\"}]},{\"nc\":\"HMI_Stop\"}]},\"outputs\":[{\"coil\":\"Motor1_Run\"}]}]" } } }
                }, "name", "networks"),
            Def("lib_list", "List a library: master copies and types (with versions). No argument = project library + the list of global libraries (system and user) that can be opened.",
                new Dictionary<string, object> { { "library", Prop("string", "'project' (default), a global library name (e.g. 'Long Functions') or a path to an .al21 file") } }),
            Def("lib_add_master_copy", "Create a master copy in a library from a PLC object.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", "PLC name (optional if only one)") },
                    { "kind", Prop("string", "block (default) | tag_table | plc_type | block_group") },
                    { "name", Prop("string", "Object name (block group: path like Line1/Motors)") },
                    { "library", Prop("string", "'project' (default) or the name of an open user global library") },
                    { "folder", Prop("string", "Master copy folder path inside the library (created if missing)") }
                }, "name"),
            Def("lib_use", "Bring a library item into the PLC: a master copy (block, block group, tag table, PLC data type) or the latest released version of a block / UDT type.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", "PLC name (optional if only one)") },
                    { "item", Prop("string", "Master copy or type name (see lib_list)") },
                    { "library", Prop("string", "'project' (default) or a global library name/path") },
                    { "group", Prop("string", "Target block group for blocks (created if missing)") },
                    { "version", Prop("string", "Type version, e.g. 1.0.0 (default: latest released)") }
                }, "item"),
            Def("lib_copy_to_project", "Copy a master copy from a global library into the project library.",
                new Dictionary<string, object>
                {
                    { "library", Prop("string", "Global library name or path") },
                    { "item", Prop("string", "Master copy name") },
                    { "folder", Prop("string", "Target folder in the project library (optional)") }
                }, "library", "item"),
            Def("lib_create_global", "Create a new user global library (.al21) and keep it open read/write.",
                new Dictionary<string, object>
                {
                    { "folder", Prop("string", "Parent folder, e.g. D:\\TIA Projects\\Libraries") },
                    { "name", Prop("string", "Library name") }
                }, "folder", "name"),
            Def("hmi_comfort_build_screen", "Comfort/Advanced: build (or replace) a whole screen from a list of items. Item keys: type (button|text|iofield|circle|bar|rectangle|line), name, left, top, width, height, text, font_size, back_color (#RRGGBB); any item: visible_tag (+visible_when, default 1), enable_tag (+enabled_when); line: width or height (vertical=true), thickness; button: press_tag (SetBit on Press, ResetBit on Release), goto_screen (ActivateScreen on click); iofield/bar: tag (process value); iofield: mode (Output|Input|InOutput), format (e.g. 9999.9); bar: min, max; circle: radius, color_tag (Bool) + on_color/off_color. HMI tags must exist (hmi_add_tag). The Comfort start screen can't be set via Openness: the user sets it once in Runtime settings.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "name", Prop("string", "Screen name") },
                    { "items", new Dictionary<string, object> { { "type", "array" }, { "items", new Dictionary<string, object> { { "type", "object" } } }, { "description", "Screen items, e.g. [{\"type\":\"button\",\"name\":\"Btn_Start\",\"left\":40,\"top\":100,\"text\":\"START\",\"press_tag\":\"Start\"}]" } } }
                }, "name", "items"),
            Def("hmi_comfort_export_tags", "Comfort/Advanced: export an HMI tag table as SimaticML XML.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "table", Prop("string", "Tag table name (default: Default tag table)") }
                }),
            Def("hmi_comfort_import_tags", "Comfort/Advanced: import an HMI tag table from SimaticML XML (Hmi.Tag.TagTable). Overwrites the whole table: export first and edit.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "xml", Prop("string", "SimaticML document") }
                }, "xml"),
            Def("sim_status", "PLCSIM Advanced: runtime version, network mode and all virtual PLC instances with state and IP. Instances live in a background SimHost process, so they keep running after this session ends.", null),
            Def("sim_shutdown", "Power off all PLCSIM Advanced instances and stop the background SimHost process.", null),
            Def("sim_set_network_mode", "PLCSIM Advanced global network mode: TCPIPSingleAdapter (needed for HMI/TIA over the virtual adapter), TCPIPMultipleAdapter or Softbus. Instances should be powered off first.",
                new Dictionary<string, object> { { "mode", Prop("string", "TCPIPSingleAdapter | TCPIPMultipleAdapter | Softbus") } }, "mode"),
            Def("sim_create", "Create and power on a PLCSIM Advanced virtual PLC.",
                new Dictionary<string, object>
                {
                    { "name", Prop("string", "Instance name, e.g. PLC_1_SIM") },
                    { "cpu_type", Prop("string", "e.g. CPU1511, CPU1516F, CPU1500_Unspecified (default: unspecified, set by the download)") },
                    { "ip", Prop("string", "IP of interface X1, should match the PLC IP in the project") },
                    { "subnet_mask", Prop("string", "default 255.255.255.0") }
                }, "name"),
            Def("sim_control", "Control a PLCSIM Advanced instance: power_on, power_off, run, stop, memory_reset, delete.",
                new Dictionary<string, object>
                {
                    { "instance", Prop("string", "Instance name (optional if only one)") },
                    { "action", Prop("string", "power_on | power_off | run | stop | memory_reset | delete") }
                }, "action"),
            Def("sim_set_ip", "Set the IP of a PLCSIM Advanced instance's X1 interface.",
                new Dictionary<string, object>
                {
                    { "instance", Prop("string", "Instance name (optional if only one)") },
                    { "ip", Prop("string", "IP address") },
                    { "subnet_mask", Prop("string", "default 255.255.255.0") }
                }, "ip"),
            Def("sim_list_tags", "List tags available in the running simulated PLC (inputs, outputs, memory, DBs).",
                new Dictionary<string, object>
                {
                    { "instance", Prop("string", "Instance name (optional if only one)") },
                    { "filter", Prop("string", "Substring filter on the tag name") },
                    { "max", Prop("integer", "Max results, default 200") }
                }),
            Def("sim_read", "Read live values from the simulated PLC. Tag names like Start_PB, \"DB_Motor1\".Run style is written DB_Motor1.Run.",
                new Dictionary<string, object>
                {
                    { "instance", Prop("string", "Instance name (optional if only one)") },
                    { "tags", Prop("string", "Comma-separated tag names, e.g. 'Start_PB, Motor1_Run, DB_Motor1.Run'") }
                }, "tags"),
            Def("sim_write", "Write values to tags of the simulated PLC (e.g. press a simulated push button by writing an input). One tag with tag+value, or several at once with values.",
                new Dictionary<string, object>
                {
                    { "instance", Prop("string", "Instance name (optional if only one)") },
                    { "tag", Prop("string", "Tag name") },
                    { "value", Prop("string", "Value: true/false/1/0 for Bool, numbers for Int/Real") },
                    { "values", Prop("string", "Several writes in order: 'Start_PB=1; Setpoint=750.5'") }
                }),
            Def("tia_xref", "Cross-references of a PLC block, tag or data type: where it is used and what it uses (network/line, read/write). " +
                "mode=unused lists every block/tag/type nothing references. Based on the last compile.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "kind", Prop("string", "block | tag | type (optional: searched in that order)") },
                    { "name", Prop("string", "Object name, e.g. FB_Motor or Start_PB") },
                    { "mode", Prop("string", "refs (default) | unused") },
                    { "max", Prop("integer", "Max output lines, default 300") }
                }),
            Def("tia_udt", "PLC data types (UDT): list, export as SCL source, import from SCL source (TYPE \"Name\" STRUCT ... END_STRUCT; END_TYPE), delete.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "action", Prop("string", "list (default) | export | import | delete") },
                    { "name", Prop("string", "Type name (export/delete), or source name for import") },
                    { "source", Prop("string", "import: SCL text with one or more TYPE ... END_TYPE definitions") },
                    { "group", Prop("string", "import: put new types in this PLC data types group, e.g. 'Line1'") }
                }),
            Def("tia_project_report", "Generate project documentation as markdown: hardware (modules, order numbers, firmware), network/IP table, I/O lists (inputs/outputs/markers with comments), " +
                "program blocks (type, number, language, group, title, used by), UDT sources, watch tables, unused objects, HMI overview. Good for project or thesis documentation.",
                new Dictionary<string, object>
                {
                    { "path", Prop("string", "Save the report to this .md file (otherwise it is returned)") },
                    { "xref", Prop("boolean", "Include 'used by' and unused-object analysis from cross-references (default true; compile first)") }
                }),
            Def("tia_watch_table", "PLC watch tables: list (with entries), export XML, create from an entry list, delete.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "action", Prop("string", "list (default) | export | create | delete") },
                    { "name", Prop("string", "Watch table name") },
                    { "entries", Prop("string", "create: entries separated by ';' -> Tag | Tag:Format | Tag=ModifyValue, e.g. 'Start_PB; Motor_Speed:Float; DB_Motor1.Run; %MW100:Hex; HMI_Start=TRUE'. Replaces an existing table of that name.") }
                }),
            Def("tia_sd", "SIMATIC SD text format (V21 documents: .s7dcl code + .s7res texts) for a block or PLC data type. " +
                "export returns readable text for LAD/FBD/SCL/DB; import creates/overwrites the block or type from that text. Not for GRAPH or blocks with STL networks. " +
                "Writing LAD/FBD by hand (verified V21): start with `{ S7_Optimized := \"TRUE\"; S7_PreferredLanguage := \"FBD\" }` then FUNCTION_BLOCK \"Name\" VAR ... END_VAR, " +
                "each network `{ S7_Language := \"FBD\" } NETWORK RUNG ... END_RUNG END_NETWORK`, END_FUNCTION_BLOCK. " +
                "FBD rung = first operand, then boxes chained left to right: `RUNG \"Start_PB\" A( in2 := NOT \"HMI_Stop\", in3 := #x ) O( in2 := \"HMI_Start\" ) Coil( #Run ) END_RUNG` " +
                "(A=AND, O=OR, NOT before an operand negates it, several Coil/S_Coil/R_Coil allowed). A box output can't be wired into another box's in2: use a temp bit. " +
                "Timers/counters: `{ S7_Templates := \"time_type := Time\" } #T1.TON( pt := T#5S, et => #Et )` (ET must be connected; CTU needs `{ S7_Templates := \"value_type := Int\" }` and cv =>). " +
                "Compare/move: `RUNG { S7_Templates := \"SrcType := Real\" } Gt( in1 := \"Speed\", in2 := 1000.0 ) Coil( #Hi ) END_RUNG`, `Move( in := x, out1 => #y )`. " +
                "LAD rung: `RUNG wire#powerrail Contact( \"A\" ) I_Contact( \"B\" ) Coil( #Q ) END_RUNG` (I_Contact = NC, S_Coil/R_Coil, GT_Contact; parallel branch = a second RUNG wire#powerrail ... END_RUNG wire#w1 and `wire#w1` placed where it joins). " +
                "Export an existing block first to see more syntax.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "action", Prop("string", "export (default) | import") },
                    { "name", Prop("string", "Block or type name (import: file stem used for the documents)") },
                    { "kind", Prop("string", "import: block (default) or type") },
                    { "dcl", Prop("string", "import: the .s7dcl text") },
                    { "res", Prop("string", "import: the .s7res text (optional)") }
                }, "name"),
            Def("tia_block_attribute", "Read all attributes of a PLC block (number, language, title, optimized access, ...), or set one with name + value.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "block", Prop("string", "Block name") },
                    { "name", Prop("string", "Attribute name; omit to list all") },
                    { "value", Prop("string", "New value (enum names like FBD, true/false, numbers); omit to read") }
                }, "block"),
            Def("hmi_logging", "WinCC Unified tag logging and tag settings: list, create_log (data log), log_tags (log tags into a data log), acquisition (set acquisition cycle), limits (min/max).",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "action", Prop("string", "list (default) | create_log | log_tags | acquisition | limits") },
                    { "log", Prop("string", "Data log name") },
                    { "tags", Prop("string", "Comma-separated HMI tag names (acquisition without tags = all PLC tags)") },
                    { "mode", Prop("string", "log_tags: Cyclic (default) | OnChange | OnDemand") },
                    { "cycle", Prop("string", "Logging or acquisition cycle, e.g. T100ms, T500ms, T1s (default T1s)") },
                    { "min", Prop("number", "limits: minimum") },
                    { "max", Prop("number", "limits: maximum") }
                }),
            Def("hmi_text_list", "WinCC Unified text lists (value -> text, e.g. for a symbolic I/O field): list (readable), export (raw YAML; system=true for TIA's system text lists), " +
                "import (raw YAML from export), create (from entries), delete. Openness has no direct create, so the tool writes the YAML and imports it.",
                new Dictionary<string, object>
                {
                    { "hmi", Prop("string", "HMI device name (optional if only one)") },
                    { "action", Prop("string", "list (default) | export | import | create | delete") },
                    { "name", Prop("string", "Text list name (list: only this one)") },
                    { "entries", Prop("string", "create: 'value=text' separated by ';', e.g. '0=Stopped; 1=Running; 2..9=Fault'. TIA V21 imports single values only, so a range " +
                        "'from..to' becomes one entry per value (max 1000); no default entry. Several languages: 'text_lang1|text_lang2' in the HMI's language order") },
                    { "replace", Prop("boolean", "create: overwrite a list with the same name (default false)") },
                    { "yml", Prop("string", "import: content of the .hmi.yml file") },
                    { "library_yml", Prop("string", "import: content of the .TextLibrary.hmi.yml file") },
                    { "system", Prop("boolean", "export: system text lists instead of the project's own") }
                }),
            Def("sim_scale_factor", "Read or set the simulation speed of a PLCSIM Advanced instance (1 = real time, 5 = timers run 5x faster, 0.5 = half speed).",
                new Dictionary<string, object>
                {
                    { "instance", Prop("string", "Instance name (optional if only one)") },
                    { "factor", Prop("number", "New scale factor; omit to just read it") }
                }),
            Def("sim_test", "Run an automated test sequence on the running simulated PLC and return a markdown PASS/FAIL report. " +
                "Each step writes inputs, waits, then polls expected values until they hold or the step times out.",
                new Dictionary<string, object>
                {
                    { "instance", Prop("string", "Instance name (optional if only one)") },
                    { "steps", new Dictionary<string, object> {
                        { "type", "array" },
                        { "description", "Steps: {\"name\":\"Start motor\", \"write\":{\"Start_PB\":true}, \"wait_ms\":200, \"expect\":{\"Motor1_Run\":true, \"Motor_Speed\":\">1000\"}, \"timeout_ms\":5000}. " +
                                         "expect values: TRUE/FALSE, a number, or an operator prefix > >= < <= != ==." },
                        { "items", new Dictionary<string, object> { { "type", "object" } } } } },
                    { "title", Prop("string", "Report title") },
                    { "report_path", Prop("string", "Also save the report to this .md file") },
                    { "scale_factor", Prop("number", "Run the test at this simulation speed, restored afterwards") }
                }, "steps"),
            Def("tia_export_block", "Export a block. format 'source' gives SCL/DB/STL text (only for SCL, STL and DB blocks), 'xml' gives SimaticML (works for LAD/FBD), 'auto' picks source when possible.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "block", Prop("string", "Block name, e.g. FB_Motor") },
                    { "format", Prop("string", "auto | source | xml (default auto)") }
                }, "block"),
            Def("tia_import_block_xml", "Import a block from SimaticML XML (overwrites a block with the same name). Use for LAD/FBD blocks.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "xml", Prop("string", "SimaticML XML document") }
                }, "xml"),
            Def("tia_compile", "Compile PLC software and return errors/warnings. Without plc compiles every PLC in the project.",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", "PLC name; omit to compile all PLCs") },
                    { "hardware", Prop("boolean", "Also compile the hardware configuration (needed before download), default false") }
                }),
            Def("tia_list_tags", "List PLC tag tables and their tags (name, data type, address).",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "table", Prop("string", "Only this tag table (optional)") }
                }),
            Def("tia_add_tag", "Add a PLC tag to a tag table (the table is created if missing).",
                new Dictionary<string, object>
                {
                    { "plc", Prop("string", PlcHelp) },
                    { "table", Prop("string", "Tag table name, default 'Default tag table'") },
                    { "name", Prop("string", "Tag name, e.g. Start_PB") },
                    { "data_type", Prop("string", "Data type, e.g. Bool, Int, Real") },
                    { "address", Prop("string", "Address, e.g. %I0.0, %Q0.0, %MW10") }
                }, "name", "data_type", "address"),
        });
    }

    // Tools that only read (or only touch PLCSIM) never trigger the automatic safety backup.
    static readonly HashSet<string> ReadOnlyTools = new HashSet<string>
    {
        "tia_status", "tia_attach", "tia_open_project", "tia_save_project", "tia_save_project_as", "tia_archive_project",
        "tia_retrieve_project", "tia_project_tree", "tia_catalog_search", "tia_list_hardware", "tia_export_block",
        "tia_list_tags", "tia_compile", "hmi_tree", "hmi_compile", "hmi_comfort_export_screen", "hmi_comfort_export_tags", "lib_list", "tia_start", "tia_create_project", "tia_project_attribute",
        "tia_cpu_attribute", "tia_download_to_plcsim"
    };

    public static Dictionary<string, object> Call(string name, Dictionary<string, object> a)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                string backupNote = null;
                bool readOnly = ReadOnlyTools.Contains(name) || name.StartsWith("sim_") ||
                                ((name == "tia_project_attribute" || name == "tia_cpu_attribute") && !a.ContainsKey("value")) ||
                                (name == "tia_plc_security" && (Str(a, "action") ?? "get") == "get") ||
                                Audit.IsReadCall(name, a);
                bool readCall = Audit.IsReadCall(name, a);
                if (!readCall && Bool(a, "dry_run", false))
                {
                    string preview = Audit.DryRun(name, a, !readOnly);
                    Audit.Write(name, a, true, true, preview, watch.ElapsedMilliseconds);
                    return Result(preview, false);
                }
                if (!readOnly) backupNote = Tia.AutoBackupOnce();
                string text = Dispatch(name, a);
                if (backupNote != null) text = backupNote + "\n" + text;
                if (!readCall) Audit.Write(name, a, false, true, text, watch.ElapsedMilliseconds);
                return Result(text, false);
            }
            catch (Exception e)
            {
                bool stale = e.GetType().Name.Contains("Disposed") || Describe(e).IndexOf("disposed", StringComparison.OrdinalIgnoreCase) >= 0;
                if (stale && attempt == 0) { Tia.Detach(); continue; } // TIA was restarted: re-attach once
                Server.Log(e.ToString());
                if (!Audit.IsReadCall(name, a)) Audit.Write(name, a, false, false, "ERROR: " + Describe(e), watch.ElapsedMilliseconds);
                return Result("ERROR: " + Describe(e), true);
            }
        }
    }

    static string Dispatch(string name, Dictionary<string, object> a)
    {
        switch (name)
        {
            case "tia_status": return Tia.Status();
            case "tia_audit_log": return Audit.Read(Int(a, "count") ?? 30, Str(a, "tool"), Bool(a, "include_dry_runs", true));
            case "tia_attach": return Tia.Attach(Int(a, "process_id"));
            case "tia_open_project": return Tia.OpenProject(Req(a, "path"));
            case "tia_save_project": return Tia.SaveProject();
            case "tia_archive_project": return Tia.ArchiveProject(Str(a, "folder"), Str(a, "name"));
            case "tia_retrieve_project": return Tia.RetrieveProject(Req(a, "archive"), Req(a, "folder"));
            case "tia_save_project_as": return Tia.SaveProjectAs(Req(a, "folder"));
            case "tia_project_tree": return Tia.ProjectTree();
            case "tia_add_device": return Tia.AddDevice(Req(a, "type_identifier"), Req(a, "name"), Str(a, "device_name"));
            case "tia_import_scl": return Tia.ImportScl(Str(a, "plc"), Req(a, "source_name"), Req(a, "scl"), Str(a, "group"));
            case "tia_create_block_group": return Tia.CreateBlockGroup(Str(a, "plc"), Req(a, "path"));
            case "tia_move_block": return Tia.MoveBlock(Str(a, "plc"), Req(a, "block"), Str(a, "group") ?? "");
            case "tia_delete": return Tia.Delete(Req(a, "kind"), Req(a, "name"), Str(a, "plc"), Str(a, "table"), Int(a, "slot"));
            case "tia_rename": return Tia.Rename(Req(a, "kind"), Req(a, "name"), Req(a, "new_name"), Str(a, "plc"), Str(a, "table"));
            case "tia_catalog_search": return Tia.CatalogSearch(Req(a, "filter"), Int(a, "max") ?? 40);
            case "tia_list_hardware": return Tia.ListHardware(Str(a, "device"));
            case "tia_plug_module": return Tia.PlugModule(Req(a, "device"), Req(a, "type_identifier"), Int(a, "slot").Value, Str(a, "name"));
            case "tia_set_network": return Tia.SetNetwork(Req(a, "device"), Str(a, "ip"), Str(a, "subnet_mask"), Str(a, "subnet"), Str(a, "interface"));
            case "tia_connect_io_device": return Tia.ConnectIoDevice(Req(a, "io_device"), Req(a, "controller"), Str(a, "subnet") ?? "PN/IE_1");
            case "tia_download_to_plcsim": return Tia.Download(Str(a, "plc"), Str(a, "pc_interface") ?? "Siemens PLCSIM Virtual Ethernet Adapter", Bool(a, "hardware", true), Bool(a, "software", true));
            case "hmi_tree": return Hmi.Tree(Str(a, "hmi"));
            case "hmi_connect_plc": return Hmi.ConnectPlc(Str(a, "hmi"), Str(a, "plc"));
            case "hmi_add_tag": return Hmi.AddTag(Str(a, "hmi"), Req(a, "name"), Str(a, "plc_tag"), Str(a, "connection"), Str(a, "table"), Str(a, "data_type"));
            case "hmi_create_screen": return Hmi.CreateScreen(Str(a, "hmi"), Req(a, "name"), Int(a, "width"), Int(a, "height"), Str(a, "back_color"), Bool(a, "start_screen", false));
            case "hmi_add_item":
                object props;
                a.TryGetValue("properties", out props);
                return Hmi.AddItem(Str(a, "hmi"), Req(a, "screen"), Req(a, "type"), Req(a, "name"),
                    Int(a, "left") ?? 0, Int(a, "top") ?? 0, Int(a, "width") ?? 120, Int(a, "height") ?? 40,
                    Str(a, "text"), Str(a, "tag"), Str(a, "color_tag"), Str(a, "on_color"), Str(a, "off_color"),
                    Str(a, "press_tag"), Str(a, "toggle_tag"), Str(a, "goto_screen"), Str(a, "on_click_script"),
                    props as Dictionary<string, object>, Num(a, "min"), Num(a, "max"),
                    Str(a, "visible_tag"), Str(a, "enable_tag"), Str(a, "trend_tags"));
            case "hmi_add_alarm":
                return Hmi.AddAlarm(Str(a, "hmi"), Str(a, "kind"), Req(a, "name"), Req(a, "tag"), Int(a, "bit"), Str(a, "text"),
                                    Str(a, "alarm_class"), Str(a, "condition"), Num(a, "value"));
            case "hmi_comfort_make_template": return Tia.ComfortMakeTemplate(Req(a, "device"), Str(a, "start_screen"), Str(a, "template"));
            case "hmi_comfort_create": return Tia.ComfortCreate(Req(a, "name"), Str(a, "template"), Str(a, "ip"), Str(a, "subnet"), Str(a, "plc"));
            case "hmi_comfort_import_textlist": return Hmi.ComfortImportTextList(Str(a, "hmi"), Req(a, "xml"));
            case "hmi_comfort_export_textlist": return Hmi.ComfortExportTextList(Str(a, "hmi"), Req(a, "name"));
            case "hmi_download_info": return Tia.HmiDownloadInfo(Str(a, "hmi"));
            case "hmi_download": return Tia.HmiDownload(Str(a, "hmi"), Str(a, "mode"), Str(a, "pc_interface"), Str(a, "target"), Str(a, "address"));
            case "tia_go_online": return Tia.GoOnline(Str(a, "plc"), true);
            case "tia_go_offline": return Tia.GoOnline(Str(a, "plc"), false);
            case "tia_simulation_support":
                return Tia.SimulationSupport(Str(a, "enable") == null ? (bool?)null : Str(a, "enable").ToLowerInvariant() == "true");
            case "hmi_set_properties":
                object sprops;
                a.TryGetValue("properties", out sprops);
                object sscripts;
                a.TryGetValue("scripts", out sscripts);
                return Hmi.SetProperties(Str(a, "hmi"), Req(a, "screen"), Req(a, "item"), sprops as Dictionary<string, object>, Num(a, "min"), Num(a, "max"), sscripts as Dictionary<string, object>);
            case "hmi_delete": return Hmi.Delete(Str(a, "hmi"), Req(a, "kind"), Req(a, "name"));
            case "hmi_compile": return Hmi.Compile(Str(a, "hmi"));
            case "hmi_comfort_import_screen": return Hmi.ComfortImportScreenXml(Str(a, "hmi"), Req(a, "xml"));
            case "hmi_comfort_export_screen": return Hmi.ComfortExportScreen(Str(a, "hmi"), Req(a, "screen"));
            case "tia_start": return Tia.StartPortal(Str(a, "project"), Int(a, "timeout_s"));
            case "tia_close_project": return Tia.CloseProject(Str(a, "save") == null || Str(a, "save").ToLowerInvariant() != "false");
            case "tia_create_project": return Tia.CreateProject(Req(a, "folder"), Req(a, "name"));
            case "tia_build_lad":
            {
                object nets, ifc;
                if (!a.TryGetValue("networks", out nets) || !(nets is System.Collections.IEnumerable) || nets is string)
                    throw new Exception("networks must be an array of objects.");
                a.TryGetValue("interface", out ifc);
                return Tia.BuildLad(Str(a, "plc"), Req(a, "name"), Str(a, "type"), Int(a, "number"), Str(a, "group"), Str(a, "comment"),
                                    (System.Collections.IEnumerable)nets, ifc as Dictionary<string, object>);
            }
            case "lib_list": return Tia.LibList(Str(a, "library"));
            case "lib_add_master_copy": return Tia.LibAddMasterCopy(Str(a, "plc"), Str(a, "kind"), Req(a, "name"), Str(a, "library"), Str(a, "folder"));
            case "lib_use": return Tia.LibUse(Str(a, "plc"), Req(a, "item"), Str(a, "library"), Str(a, "group"), Str(a, "version"));
            case "lib_copy_to_project": return Tia.LibCopyToProject(Req(a, "library"), Req(a, "item"), Str(a, "folder"));
            case "lib_create_global": return Tia.LibCreateGlobal(Req(a, "folder"), Req(a, "name"));
            case "hmi_comfort_build_screen":
                object citems;
                if (!a.TryGetValue("items", out citems) || !(citems is System.Collections.IEnumerable) || citems is string)
                    throw new Exception("items must be an array of objects.");
                return Hmi.ComfortBuildScreen(Str(a, "hmi"), Req(a, "name"), (System.Collections.IEnumerable)citems);
            case "hmi_comfort_export_tags": return Hmi.ComfortExportTags(Str(a, "hmi"), Str(a, "table"));
            case "hmi_comfort_import_tags": return Hmi.ComfortImportTagsXml(Str(a, "hmi"), Req(a, "xml"));
            // PLCSIM runs in SimHost.exe (separate process): instances die if Openness is loaded alongside them.
            case "sim_status": return SimClient.Call("status", a);
            case "sim_set_network_mode": return SimClient.Call("set_network_mode", a);
            case "sim_create": return SimClient.Call("create", a);
            case "sim_control": return SimClient.Call("control", a);
            case "sim_set_ip": return SimClient.Call("set_ip", a);
            case "sim_list_tags": return SimClient.Call("list_tags", a);
            case "sim_read": return SimClient.Call("read", a);
            case "sim_write": return SimClient.Call("write", a);
            case "tia_xref": return Tia.Xref(Str(a, "plc"), Str(a, "kind"), Str(a, "name"), Str(a, "mode"), Int(a, "max") ?? 300);
            case "tia_project_report": return Tia.ProjectReport(Str(a, "path"), Bool(a, "xref", true));
            case "tia_watch_table": return Tia.WatchTable(Str(a, "plc"), Str(a, "action"), Str(a, "name"), Str(a, "entries"));
            case "tia_block_attribute": return Tia.BlockAttribute(Str(a, "plc"), Req(a, "block"), Str(a, "name"), Str(a, "value"));
            case "tia_sd": return Tia.Sd(Str(a, "plc"), Str(a, "action"), Req(a, "name"), Str(a, "kind"), Str(a, "dcl"), Str(a, "res"));
            case "hmi_logging": return Hmi.Logging(Str(a, "hmi"), Str(a, "action"), Str(a, "log"), Str(a, "tags"), Str(a, "mode"), Str(a, "cycle"), Str(a, "min"), Str(a, "max"));
            case "hmi_text_list": return Hmi.TextList(Str(a, "hmi"), Str(a, "action"), Str(a, "name"), Str(a, "entries"),
                Str(a, "yml"), Str(a, "library_yml"), Bool(a, "system", false), Bool(a, "replace", false));
            case "tia_udt": return Tia.Udt(Str(a, "plc"), Str(a, "action"), Str(a, "name"), Str(a, "source"), Str(a, "group"));
            case "sim_scale_factor": return SimClient.Call("scale", a);
            case "sim_test": return SimClient.Call("test", a);
            case "sim_shutdown": return SimClient.Shutdown();
            case "tia_export_block": return Tia.ExportBlock(Str(a, "plc"), Req(a, "block"), Str(a, "format") ?? "auto");
            case "tia_import_block_xml": return Tia.ImportBlockXml(Str(a, "plc"), Req(a, "xml"));
            case "tia_project_attribute": return Tia.ProjectAttribute(Str(a, "filter"), Str(a, "name"), Str(a, "value"));
            case "tia_cpu_attribute":return Tia.CpuAttribute(Str(a, "plc"), Str(a, "name"), Str(a, "value"));
            case "tia_plc_security": return Tia.PlcSecurity(Str(a, "plc"), Str(a, "action"), Str(a, "level"), Bool(a, "confirm", false));
            case "tia_network": return Tia.Network(Str(a, "plc"), Req(a, "block"), Str(a, "action"), Int(a, "index"), Str(a, "text"), Str(a, "title"), Str(a, "language"));
            case "tia_change_cpu_type":return Tia.ChangeCpuType(Str(a, "plc"), Req(a, "type_identifier"));
            case "tia_compile":return Bool(a, "hardware", false) ? Tia.CompileHardware(Str(a, "plc")) : Tia.Compile(Str(a, "plc"));
            case "tia_list_tags": return Tia.ListTags(Str(a, "plc"), Str(a, "table"));
            case "tia_add_tag": return Tia.AddTag(Str(a, "plc"), Str(a, "table") ?? "Default tag table", Req(a, "name"), Req(a, "data_type"), Req(a, "address"));
        }
        throw new Exception("Unknown tool: " + name);
    }

    static Dictionary<string, object> Result(string text, bool isError)
    {
        return new Dictionary<string, object>
        {
            { "content", new object[] { new Dictionary<string, object> { { "type", "text" }, { "text", text } } } },
            { "isError", isError }
        };
    }

    public static string Describe(Exception e)
    {
        var sb = new StringBuilder();
        for (Exception x = e; x != null; x = x.InnerException)
        {
            if (sb.Length > 0) sb.Append(" -> ");
            sb.Append(x.Message.Trim());
        }
        return sb.ToString();
    }

    static string Str(Dictionary<string, object> a, string k)
    {
        object v;
        if (!a.TryGetValue(k, out v) || v == null) return null;
        string s = Convert.ToString(v);
        return s.Trim().Length == 0 ? null : s;
    }

    static string Req(Dictionary<string, object> a, string k)
    {
        string s = Str(a, k);
        if (s == null) throw new Exception("Missing required argument: " + k);
        return s;
    }

    static bool Bool(Dictionary<string, object> a, string k, bool def)
    {
        string s = Str(a, k);
        return s == null ? def : (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1");
    }

    static double? Num(Dictionary<string, object> a, string k)
    {
        string s = Str(a, k);
        return s == null ? (double?)null : double.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    }

    static int? Int(Dictionary<string, object> a, string k)
    {
        string s = Str(a, k);
        return s == null ? (int?)null : int.Parse(s);
    }
}
