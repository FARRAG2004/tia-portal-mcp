// PLC watch tables: list / export / create (from a simple entry list) / delete.
// Openness has no setters on watch entries, so tables are created by importing SimaticML
// (Document > SW.WatchAndForceTables.PlcWatchTable > ObjectList > PlcWatchTableEntry).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.WatchAndForceTables;

static partial class Tia
{
    static IEnumerable<PlcWatchTable> AllWatchTables(PlcWatchAndForceTableGroup g)
    {
        foreach (PlcWatchTable t in g.WatchTables) yield return t;
        foreach (PlcWatchAndForceTableUserGroup c in g.Groups)
            foreach (PlcWatchTable t in AllWatchTablesUser(c)) yield return t;
    }

    static IEnumerable<PlcWatchTable> AllWatchTablesUser(PlcWatchAndForceTableUserGroup g)
    {
        foreach (PlcWatchTable t in g.WatchTables) yield return t;
        foreach (PlcWatchAndForceTableUserGroup c in g.Groups)
            foreach (PlcWatchTable t in AllWatchTablesUser(c)) yield return t;
    }

    static PlcWatchTable FindWatchTable(PlcSoftware plc, string name)
    {
        if (string.IsNullOrEmpty(name)) throw new Exception("Pass name.");
        return AllWatchTables(plc.WatchAndForceTableGroup).FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    static readonly string[] WatchFormats = Enum.GetNames(typeof(PlcWatchAndForceTableDisplayFormat));

    // entries: separated by ';' or new lines. Each: Tag  |  Tag:Format  |  Tag=ModifyValue  |  Tag:Format=ModifyValue
    // Tag is a symbol (Start_PB, "DB_Motor1".Run, DB_Motor1.Run) or an absolute address (%MW100).
    public static string WatchTable(string plcName, string action, string name, string entries)
    {
        PlcSoftware plc = FindPlc(plcName);
        switch ((action ?? "list").ToLowerInvariant())
        {
            case "list":
            {
                var sb = new StringBuilder();
                var tables = AllWatchTables(plc.WatchAndForceTableGroup).ToList();
                sb.AppendLine(tables.Count + " watch table(s) in " + plc.Name + ":");
                foreach (PlcWatchTable t in tables)
                {
                    sb.AppendLine("  " + t.Name);
                    foreach (PlcTableCommentEntry e in t.Entries)
                    {
                        var w = e as PlcWatchTableEntry;
                        if (w == null) { sb.AppendLine("    // (comment)"); continue; }
                        sb.AppendLine("    " + (string.IsNullOrEmpty(w.Name) ? w.Address : w.Name) +
                                      (string.IsNullOrEmpty(w.Address) || string.IsNullOrEmpty(w.Name) ? "" : " " + w.Address) +
                                      " : " + w.DisplayFormat + (string.IsNullOrEmpty(w.ModifyValue) ? "" : " modify=" + w.ModifyValue));
                    }
                }
                return sb.ToString();
            }
            case "export":
            {
                PlcWatchTable t = FindWatchTable(plc, name);
                if (t == null) throw new Exception("Watch table '" + name + "' not found.");
                string path = TempFile(t.Name + ".xml");
                t.Export(new FileInfo(path), ExportOptions.WithDefaults);
                string xml = File.ReadAllText(path);
                try { Directory.Delete(Path.GetDirectoryName(path), true); } catch { }
                return xml;
            }
            case "delete":
            {
                PlcWatchTable t = FindWatchTable(plc, name);
                if (t == null) throw new Exception("Watch table '" + name + "' not found.");
                t.Delete();
                return "Deleted watch table " + name + ". Not saved yet.";
            }
            case "create":
            {
                if (string.IsNullOrEmpty(entries)) throw new Exception("Pass entries, e.g. 'Start_PB; Motor1_Run; Motor_Speed:Float; HMI_Start=TRUE'.");
                int id = 0;
                Func<string> next = () => (id++).ToString("X", CultureInfo.InvariantCulture);
                var table = new XElement("SW.WatchAndForceTables.PlcWatchTable", new XAttribute("ID", next()),
                    new XElement("AttributeList", new XElement("Name", name)));
                var list = new XElement("ObjectList");
                int n = 0;
                foreach (string raw in entries.Split(';', '\n'))
                {
                    string e = raw.Trim();
                    if (e.Length == 0) continue;
                    string value = null, format = null;
                    int eq = e.IndexOf('=');
                    if (eq > 0) { value = e.Substring(eq + 1).Trim(); e = e.Substring(0, eq).Trim(); }
                    int colon = e.LastIndexOf(':');
                    if (colon > 0 && !e.Substring(colon + 1).Contains("\""))
                    {
                        string f = e.Substring(colon + 1).Trim();
                        format = WatchFormats.FirstOrDefault(x => x.Equals(f, StringComparison.OrdinalIgnoreCase));
                        if (format == null) throw new Exception("Unknown display format '" + f + "'. Use one of: " + string.Join(", ", WatchFormats.Where(x => x != "Undef")));
                        e = e.Substring(0, colon).Trim();
                    }
                    bool isAddress = e.StartsWith("%");
                    var attrs = new XElement("AttributeList");
                    if (isAddress) attrs.Add(new XElement("Address", e));
                    if (format != null) attrs.Add(new XElement("DisplayFormat", format));
                    attrs.Add(new XElement("ModifyTrigger", "Permanent"), new XElement("ModifyValue", value ?? ""), new XElement("MonitorTrigger", "Permanent"));
                    if (!isAddress) attrs.Add(new XElement("Name", QuoteSymbol(e)));
                    list.Add(new XElement("SW.WatchAndForceTables.PlcWatchTableEntry", new XAttribute("ID", next()), new XAttribute("CompositionName", "Entries"), attrs));
                    n++;
                }
                table.Add(list);
                var doc = new XElement("Document", new XElement("Engineering", new XAttribute("version", "V21")), table);
                string path = TempFile(name + ".xml");
                File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" + doc.ToString(), new UTF8Encoding(true));
                try { plc.WatchAndForceTableGroup.WatchTables.Import(new FileInfo(path), ImportOptions.Override); }
                finally { try { Directory.Delete(Path.GetDirectoryName(path), true); } catch { } }
                return "Watch table " + name + " created with " + n + " entries in " + plc.Name + ". Not saved yet.\n" + WatchTable(plc.Name, "list", null, null);
            }
        }
        throw new Exception("Unknown action. Use list, export, create or delete.");
    }

    // Start_PB -> "Start_PB" ; DB_Motor1.Run -> "DB_Motor1".Run ; already quoted text is kept.
    static string QuoteSymbol(string s)
    {
        if (s.StartsWith("\"") || s.StartsWith("#")) return s;
        int dot = s.IndexOf('.');
        return dot < 0 ? "\"" + s + "\"" : "\"" + s.Substring(0, dot) + "\"" + s.Substring(dot);
    }
}
