// Project documentation report: one markdown file with hardware, network, I/O list, program structure,
// data types, watch tables, HMI and (optionally) cross-references. Meant for project / thesis documentation.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.SW.WatchAndForceTables;

static partial class Tia
{
    static string Attr(IEngineeringObject o, string name)
    {
        try { object v = o.GetAttribute(name); return v == null ? "" : v.ToString(); } catch { return ""; }
    }

    static string Md(string s) { return (s ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ").Trim(); }

    static string TextOf(MultilingualText t)
    {
        if (t == null) return "";
        try
        {
            foreach (MultilingualTextItem i in t.Items)
                if (!string.IsNullOrEmpty(i.Text)) return i.Text;
        }
        catch { }
        return "";
    }

    static string GroupPath(PlcBlock b)
    {
        var parts = new List<string>();
        IEngineeringObject p = b.Parent;
        while (p is PlcBlockUserGroup) { parts.Insert(0, ((PlcBlockUserGroup)p).Name); p = ((PlcBlockUserGroup)p).Parent; }
        return string.Join("/", parts);
    }

    static void HwRows(DeviceItemComposition items, string device, StringBuilder sb)
    {
        foreach (DeviceItem it in items)
        {
            string order = Attr(it, "OrderNumber");
            if (order != "")
                sb.AppendLine("| " + Md(device) + " | " + Md(it.Name) + " | " + Attr(it, "PositionNumber") + " | " + Md(order) + " | " + Md(Attr(it, "FirmwareVersion")) + " |");
            HwRows(it.DeviceItems, device, sb);
        }
    }

    static void NetRows(DeviceItemComposition items, string device, StringBuilder sb)
    {
        foreach (DeviceItem it in items)
        {
            NetworkInterface ni = null;
            try { ni = it.GetService<NetworkInterface>(); } catch { }
            if (ni != null)
                foreach (Node n in ni.Nodes)
                {
                    string subnet = "";
                    try { subnet = n.ConnectedSubnet == null ? "" : n.ConnectedSubnet.Name; } catch { }
                    sb.AppendLine("| " + Md(device) + " | " + Md(it.Name) + " | " + Md(Attr(n, "Address")) + " | " + Md(Attr(n, "SubnetMask")) + " | " + Md(subnet) + " |");
                }
            NetRows(it.DeviceItems, device, sb);
        }
    }

    public static string ProjectReport(string path, bool xref)
    {
        Project p = CurrentProject();
        var sb = new StringBuilder();
        sb.AppendLine("# Project documentation: " + p.Name);
        sb.AppendLine();
        sb.AppendLine("- File: `" + p.Path.FullName + "`");
        sb.AppendLine("- Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " (TIA Portal V21, tia-portal-mcp)");
        string author = Attr(p, "Author");
        if (author != "") sb.AppendLine("- Author: " + author);
        sb.AppendLine();

        // ---- hardware
        sb.AppendLine("## 1. Hardware configuration");
        sb.AppendLine();
        sb.AppendLine("| Device | Module | Slot | Order number | Firmware |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (Device d in AllDevices(p)) HwRows(d.DeviceItems, d.Name, sb);
        sb.AppendLine();
        sb.AppendLine("### Network (PROFINET / Industrial Ethernet)");
        sb.AppendLine();
        sb.AppendLine("| Device | Interface | IP address | Subnet mask | Subnet |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (Device d in AllDevices(p)) NetRows(d.DeviceItems, d.Name, sb);
        sb.AppendLine();

        foreach (var kv in AllPlcs(p))
        {
            PlcSoftware plc = kv.Value;
            sb.AppendLine("## 2. PLC " + plc.Name + " (" + kv.Key.Name + ")");
            sb.AppendLine();

            // ---- I/O list
            var tags = new List<KeyValuePair<string, PlcTag>>();
            foreach (PlcTagTable t in AllTagTables(plc))
                foreach (PlcTag tag in t.Tags) tags.Add(new KeyValuePair<string, PlcTag>(t.Name, tag));
            foreach (var area in new[] { new[] { "%I", "Inputs" }, new[] { "%Q", "Outputs" }, new[] { "%M", "Memory (markers)" } })
            {
                var rows = tags.Where(x => (x.Value.LogicalAddress ?? "").StartsWith(area[0])).ToList();
                if (rows.Count == 0) continue;
                sb.AppendLine("### I/O list: " + area[1] + " (" + rows.Count + ")");
                sb.AppendLine();
                sb.AppendLine("| Tag | Address | Data type | Table | Comment |");
                sb.AppendLine("|---|---|---|---|---|");
                foreach (var r in rows.OrderBy(x => x.Value.LogicalAddress))
                {
                    string comment = "";
                    try { comment = TextOf(r.Value.Comment); } catch { }
                    sb.AppendLine("| " + Md(r.Value.Name) + " | " + Md(r.Value.LogicalAddress) + " | " + Md(r.Value.DataTypeName) + " | " + Md(r.Key) + " | " + Md(comment) + " |");
                }
                sb.AppendLine();
            }

            // ---- blocks
            var blocks = AllBlocks(plc.BlockGroup);
            sb.AppendLine("### Program blocks (" + blocks.Count + ")");
            sb.AppendLine();
            sb.AppendLine("| Block | Type | Number | Language | Group | Title |" + (xref ? " Used by |" : ""));
            sb.AppendLine("|---|---|---|---|---|---|" + (xref ? "---|" : ""));
            foreach (PlcBlock b in blocks.OrderBy(x => x.GetType().Name).ThenBy(x => x.Number))
            {
                string title = "";
                try { title = TextOf(b.Title); } catch { }
                string kind = b.GetType().Name;
                if (kind == "InstanceDB") kind = "Instance DB";
                else if (kind == "GlobalDB") kind = "Global DB";
                string usedBy = "";
                if (xref)
                {
                    try
                    {
                        var svc = b.GetService<CrossReferenceService>();
                        var names = new HashSet<string>();
                        foreach (SourceObject s in svc.GetCrossReferences(CrossReferenceFilter.AllObjects).Sources)
                            foreach (ReferenceObject r in s.References)
                                foreach (Location l in r.Locations)
                                    if (l.ReferenceType.ToString() == "UsedBy" && !r.Name.StartsWith("[") && r.Name != b.Name) names.Add(r.Name);
                        usedBy = string.Join(", ", names.OrderBy(x => x));
                    }
                    catch { usedBy = "?"; }
                }
                sb.AppendLine("| " + Md(b.Name) + " | " + kind + " | " + b.Number + " | " + b.ProgrammingLanguage + " | " + Md(GroupPath(b)) + " | " + Md(title) + " |" + (xref ? " " + Md(usedBy) + " |" : ""));
            }
            sb.AppendLine();

            var types = AllTypes(plc.TypeGroup).ToList();
            if (types.Count > 0)
            {
                sb.AppendLine("### PLC data types (UDT)");
                sb.AppendLine();
                foreach (PlcType t in types)
                {
                    sb.AppendLine("**" + Md(t.Name) + "**");
                    sb.AppendLine();
                    try
                    {
                        sb.AppendLine("```");
                        sb.AppendLine(Udt(plc.Name, "export", t.Name, null, null).Trim());
                        sb.AppendLine("```");
                    }
                    catch { sb.AppendLine("(source not available: compile the PLC first)"); }
                    sb.AppendLine();
                }
            }

            var wts = AllWatchTables(plc.WatchAndForceTableGroup).ToList();
            if (wts.Count > 0)
            {
                sb.AppendLine("### Watch tables");
                sb.AppendLine();
                foreach (PlcWatchTable wt in wts)
                {
                    var entries = wt.Entries.OfType<PlcWatchTableEntry>().Select(e => string.IsNullOrEmpty(e.Name) ? e.Address : e.Name);
                    sb.AppendLine("- **" + Md(wt.Name) + "**: " + Md(string.Join(", ", entries)));
                }
                sb.AppendLine();
            }

            if (xref)
            {
                sb.AppendLine("### Unused objects");
                sb.AppendLine();
                sb.AppendLine("```");
                try { sb.AppendLine(Xref(plc.Name, null, null, "unused", 200).Trim()); } catch (Exception e) { sb.AppendLine(e.Message); }
                sb.AppendLine("```");
                sb.AppendLine();
            }
        }

        // ---- HMI
        sb.AppendLine("## 3. HMI");
        sb.AppendLine();
        try
        {
            sb.AppendLine("```");
            sb.AppendLine(Hmi.Tree(null).Trim());
            sb.AppendLine("```");
        }
        catch (Exception e) { sb.AppendLine(e.Message.StartsWith("Several HMIs") ? HmiTrees() : "(" + e.Message + ")"); }
        sb.AppendLine();

        string report = sb.ToString();
        if (string.IsNullOrEmpty(path)) return report;
        File.WriteAllText(path, report, new UTF8Encoding(false));
        return "Report saved to " + path + " (" + report.Length + " chars).\n\n" + report.Substring(0, Math.Min(1500, report.Length)) + (report.Length > 1500 ? "\n..." : "");
    }

    static string HmiTrees()
    {
        var sb = new StringBuilder();
        foreach (string name in Hmi.Names())
        {
            sb.AppendLine("### " + name);
            sb.AppendLine();
            sb.AppendLine("```");
            try { sb.AppendLine(Hmi.Tree(name).Trim()); } catch (Exception e) { sb.AppendLine(e.Message); }
            sb.AppendLine("```");
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
