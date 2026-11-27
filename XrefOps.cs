// Cross-references and PLC data types (UDTs).
// Cross-reference API usage (CrossReferenceService / SourceObject / ReferenceObject / Location) follows
// Czarnak/tia-portal-mcp (MIT), see NOTICE.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

static partial class Tia
{
    // ---------- cross-references ----------

    static IEnumerable<PlcTag> AllTags(PlcTagTableGroup g)
    {
        foreach (PlcTagTable t in g.TagTables)
            foreach (PlcTag tag in t.Tags) yield return tag;
        foreach (PlcTagTableUserGroup c in g.Groups)
            foreach (PlcTag tag in AllTags(c)) yield return tag;
    }

    static IEnumerable<PlcType> AllTypes(PlcTypeGroup g)
    {
        foreach (PlcType t in g.Types) yield return t;
        foreach (PlcTypeUserGroup c in g.Groups)
            foreach (PlcType t in AllTypes(c)) yield return t;
    }

    static IEngineeringServiceProvider FindXrefOwner(PlcSoftware plc, string kind, string name)
    {
        kind = (kind ?? "").ToLowerInvariant();
        if (kind == "block" || kind == "")
        {
            PlcBlock b = FindBlock(plc.BlockGroup, name);
            if (b != null) return b;
            if (kind == "block") throw new Exception("Block '" + name + "' not found in " + plc.Name);
        }
        if (kind == "tag" || kind == "")
        {
            PlcTag t = AllTags(plc.TagTableGroup).FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (t != null) return t;
            if (kind == "tag") throw new Exception("Tag '" + name + "' not found in " + plc.Name);
        }
        if (kind == "type" || kind == "udt" || kind == "")
        {
            PlcType t = AllTypes(plc.TypeGroup).FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (t != null) return t;
        }
        throw new Exception("'" + name + "' not found as " + (kind == "" ? "block, tag or type" : kind) + " in " + plc.Name);
    }

    static string S(Func<object> f)
    {
        try { object o = f(); return o == null ? "" : o.ToString(); } catch { return ""; }
    }

    static void DumpSource(SourceObject src, string indent, StringBuilder sb, ref int lines, int max)
    {
        if (lines >= max) return;
        string addr = S(() => src.Address);
        sb.AppendLine(indent + S(() => src.Name) + " [" + S(() => src.TypeName) + "]" + (addr == "" ? "" : " " + addr));
        lines++;
        int hidden = 0;
        foreach (ReferenceObject r in src.References)
        {
            if (lines >= max) return;
            // TIA returns placeholder entries for objects it can't resolve (e.g. internal instance data).
            if (S(() => r.Name).StartsWith("[")) { hidden++; continue; }
            var locs = new List<string>();
            foreach (Location l in r.Locations)
            {
                string where = S(() => l.ReferenceLocation);
                locs.Add((where == "" ? "" : where + " ") + S(() => l.Access) + "/" + S(() => l.ReferenceType));
            }
            string raddr = S(() => r.Address);
            sb.AppendLine(indent + "  -> " + S(() => r.Name) + " [" + S(() => r.TypeName) + "]" + (raddr == "" ? "" : " " + raddr) +
                          (locs.Count == 0 ? "" : " @ " + string.Join("; ", locs.Distinct().Take(12)) + (locs.Count > 12 ? " ..." : "")));
            lines++;
        }
        if (hidden > 0) { sb.AppendLine(indent + "  (" + hidden + " entries TIA reports as 'object not available' skipped)"); lines++; }
        foreach (SourceObject c in src.Children) DumpSource(c, indent + "  ", sb, ref lines, max);
    }

    // kind: block | tag | type ; mode: refs (default, everything the object uses and is used by) | unused (list
    // every block/tag/type of the PLC that nothing references).
    public static string Xref(string plcName, string kind, string name, string mode, int max)
    {
        PlcSoftware plc = FindPlc(plcName);
        var sb = new StringBuilder();
        if ((mode ?? "").ToLowerInvariant() == "unused")
        {
            var owners = new List<KeyValuePair<string, IEngineeringServiceProvider>>();
            string k = (kind ?? "").ToLowerInvariant();
            if (k == "" || k == "block") foreach (PlcBlock b in AllBlocks(plc.BlockGroup)) owners.Add(new KeyValuePair<string, IEngineeringServiceProvider>("block " + b.Name, b));
            if (k == "" || k == "tag") foreach (PlcTag t in AllTags(plc.TagTableGroup)) owners.Add(new KeyValuePair<string, IEngineeringServiceProvider>("tag " + t.Name + " " + S(() => t.LogicalAddress), t));
            if (k == "" || k == "type" || k == "udt") foreach (PlcType t in AllTypes(plc.TypeGroup)) owners.Add(new KeyValuePair<string, IEngineeringServiceProvider>("type " + t.Name, t));
            var unused = new List<string>();
            int failed = 0;
            foreach (var o in owners)
            {
                try
                {
                    // TIA's UnusedObjects filter also flags instance DBs that are called (e.g. "DB"();),
                    // so count real UsedBy locations instead.
                    var svc = o.Value.GetService<CrossReferenceService>();
                    if (svc == null) { failed++; continue; }
                    bool used = false;
                    foreach (SourceObject s in svc.GetCrossReferences(CrossReferenceFilter.AllObjects).Sources)
                    {
                        foreach (ReferenceObject r in s.References)
                            foreach (Location l in r.Locations)
                                if (S(() => l.ReferenceType).StartsWith("UsedBy") || S(() => l.ReferenceType) == "TypeInstance") { used = true; break; }
                        if (used) break;
                    }
                    if (!used) unused.Add(o.Key);
                }
                catch { failed++; }
            }
            sb.AppendLine("Unused objects in " + plc.Name + ": " + unused.Count + " of " + owners.Count + " checked" + (failed > 0 ? " (" + failed + " could not be queried)" : ""));
            foreach (string u in unused.Take(max)) sb.AppendLine("  " + u);
            if (unused.Count > 0) sb.AppendLine("Note: OBs are called by the system, so an OB listed here is normal.");
            return sb.ToString();
        }
        if (string.IsNullOrEmpty(name)) throw new Exception("Pass name (block, tag or type), or mode = unused.");
        IEngineeringServiceProvider owner = FindXrefOwner(plc, kind, name);
        CrossReferenceService service = owner.GetService<CrossReferenceService>();
        if (service == null) throw new Exception("This object offers no cross-reference service.");
        CrossReferenceResult result = service.GetCrossReferences(CrossReferenceFilter.AllObjects);
        int lines = 0;
        foreach (SourceObject src in result.Sources) DumpSource(src, "", sb, ref lines, max);
        if (lines == 0) sb.AppendLine("No cross-references for " + name + ".");
        else if (lines >= max) sb.AppendLine("... (cut at " + max + " lines, pass max for more)");
        sb.AppendLine("Compile the PLC first if the program changed: cross-references come from the last compile.");
        return sb.ToString();
    }

    // ---------- PLC data types (UDT) ----------

    public static string Udt(string plcName, string action, string name, string source, string group)
    {
        PlcSoftware plc = FindPlc(plcName);
        switch ((action ?? "list").ToLowerInvariant())
        {
            case "list":
            {
                var sb = new StringBuilder();
                var types = AllTypes(plc.TypeGroup).ToList();
                sb.AppendLine(types.Count + " PLC data type(s) in " + plc.Name + ":");
                foreach (PlcType t in types) sb.AppendLine("  " + t.Name + (S(() => t.IsConsistent) == "False" ? " (inconsistent)" : ""));
                return sb.ToString();
            }
            case "export":
            {
                PlcType t = FindType(plc, name);
                string path = TempFile(t.Name + ".udt");
                plc.ExternalSourceGroup.GenerateSource(new IGenerateSource[] { t }, new FileInfo(path), GenerateOptions.None);
                string text = File.ReadAllText(path);
                try { Directory.Delete(Path.GetDirectoryName(path), true); } catch { }
                return text;
            }
            case "import":
            {
                if (string.IsNullOrEmpty(source)) throw new Exception("Pass source: SCL text with TYPE \"Name\" ... END_TYPE (one or more types).");
                string srcName = (name ?? "udt_import") + ".udt";
                string path = TempFile(srcName);
                File.WriteAllText(path, source, new UTF8Encoding(true));
                PlcExternalSourceComposition sources = plc.ExternalSourceGroup.ExternalSources;
                PlcExternalSource old = sources.Find(srcName);
                if (old != null) old.Delete();
                var before = new HashSet<string>(AllTypes(plc.TypeGroup).Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
                PlcExternalSource src = sources.CreateFromFile(srcName, path);
                try { src.GenerateBlocksFromSource(); }
                finally { try { src.Delete(); } catch { } try { Directory.Delete(Path.GetDirectoryName(path), true); } catch { } }
                var now = AllTypes(plc.TypeGroup).Select(x => x.Name).ToList();
                var created = now.Where(n => !before.Contains(n)).ToList();
                string msg = "Generated from source in " + plc.Name + ". New: " + (created.Count == 0 ? "(none, existing types updated)" : string.Join(", ", created));
                if (!string.IsNullOrEmpty(group))
                {
                    PlcTypeUserGroup g = EnsureTypeGroup(plc, group);
                    foreach (string n in created)
                    {
                        try
                        {
                            // No Move in Openness for types: export to XML and re-import into the group.
                            PlcType t = FindType(plc, n);
                            // A fresh type is inconsistent until compiled, and inconsistent types can't be exported.
                            var comp = t.GetService<Siemens.Engineering.Compiler.ICompilable>();
                            if (comp != null) comp.Compile();
                            string xml = TempFile(n + ".xml");
                            t.Export(new FileInfo(xml), ExportOptions.WithDefaults);
                            t.Delete();
                            g.Types.Import(new FileInfo(xml), ImportOptions.Override);
                        }
                        catch (Exception e) { msg += "\nWARNING: " + n + " not moved to group: " + e.Message; }
                    }
                }
                return msg + ". Not saved yet.";
            }
            case "delete":
            {
                PlcType t = FindType(plc, name);
                t.Delete();
                return "Deleted PLC data type " + name + ". Not saved yet.";
            }
        }
        throw new Exception("Unknown action. Use list, export, import or delete.");
    }

    static PlcType FindType(PlcSoftware plc, string name)
    {
        if (string.IsNullOrEmpty(name)) throw new Exception("Pass name.");
        PlcType t = AllTypes(plc.TypeGroup).FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (t == null) throw new Exception("PLC data type '" + name + "' not found in " + plc.Name);
        return t;
    }

    static PlcTypeUserGroup EnsureTypeGroup(PlcSoftware plc, string path)
    {
        PlcTypeUserGroupComposition groups = plc.TypeGroup.Groups;
        PlcTypeUserGroup g = null;
        foreach (string part in path.Split('/', '\\').Where(p => p.Length > 0))
        {
            g = groups.Find(part) ?? groups.Create(part);
            groups = g.Groups;
        }
        if (g == null) throw new Exception("Empty group path.");
        return g;
    }
}
