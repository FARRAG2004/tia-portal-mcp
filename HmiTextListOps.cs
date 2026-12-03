// WinCC Unified text lists. Openness V21 has no Create for them: only Export / Import of YAML files
// (<stem>.hmi.yml = the lists, <stem>.TextLibrary.hmi.yml = the texts per language) and Delete.
// The YAML layout follows dodup/TIA-MCP-Server (MIT, see NOTICE) and was checked against TIA's own export.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.TextGraphicList;

static partial class Hmi
{
    // action: list | export | import | create | delete
    public static string TextList(string hmiName, string action, string name, string entries,
                                  string yml, string libraryYml, bool system, bool replace)
    {
        HmiSoftware hmi = RequireUnified(Find(hmiName));
        switch ((action ?? "list").ToLowerInvariant())
        {
            case "list": return ListTextLists(hmi, name);
            case "export": return ExportTextListsRaw(hmi, system);
            case "import":
            {
                if (string.IsNullOrEmpty(yml)) throw new Exception("Pass yml (the .hmi.yml text) and library_yml (the .TextLibrary.hmi.yml text).");
                return ImportTextLists(hmi, yml, libraryYml);
            }
            case "create":
            {
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(entries)) throw new Exception("Pass name and entries, e.g. entries='0=Stopped; 1=Running; 2..9=Fault'.");
                var parsed = ParseEntries(entries);   // before deleting anything
                HmiTextList old = hmi.HmiTextLists.Find(name);
                if (old != null && !replace) throw new Exception("Text list " + name + " already exists. Pass replace=true to overwrite it.");
                List<string> langs = TextLanguages(hmi);
                string y, lib;
                BuildTextListYaml(name, parsed, langs, out y, out lib);
                if (old != null) old.Delete();
                string res = ImportTextLists(hmi, y, lib);
                return res + "\n" + ListTextLists(hmi, name);
            }
            case "delete":
            {
                if (string.IsNullOrEmpty(name)) throw new Exception("Pass name.");
                HmiTextList tl = hmi.HmiTextLists.Find(name);
                if (tl == null) throw new Exception("Text list " + name + " not found. Lists: " + string.Join(", ", hmi.HmiTextLists.Select(x => x.Name)));
                tl.Delete();
                return "Deleted text list " + name + " from " + hmi.Name + ". Not saved yet.";
            }
        }
        throw new Exception("Unknown action. Use list, export, import, create or delete.");
    }

    class TlEntry { public long From, To; public string[] Texts; }

    // "0=Stopped; 1=Running; 2..9=Fault" ; several languages: "1=Running|Läuft" in the order of the HMI languages.
    static List<TlEntry> ParseEntries(string s)
    {
        var list = new List<TlEntry>();
        foreach (string part in s.Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string p = part.Trim();
            if (p.Length == 0) continue;
            int eq = p.IndexOf('=');
            if (eq <= 0) throw new Exception("Entry '" + p + "' needs value=text.");
            string v = p.Substring(0, eq).Trim(), text = p.Substring(eq + 1).Trim();
            var e = new TlEntry { Texts = text.Split('|').Select(x => x.Trim()).ToArray() };
            int dots = v.IndexOf("..", StringComparison.Ordinal);
            if (dots > 0)
            {
                e.From = long.Parse(v.Substring(0, dots).Trim(), CultureInfo.InvariantCulture);
                e.To = long.Parse(v.Substring(dots + 2).Trim(), CultureInfo.InvariantCulture);
                if (e.To < e.From) throw new Exception("Range '" + v + "': the upper value is below the lower one.");
            }
            else e.From = e.To = long.Parse(v, CultureInfo.InvariantCulture);
            // TIA V21 drops every entry with FromValue != ToValue on import (tested), so a range becomes one entry per value.
            if (e.To - e.From > 1000) throw new Exception("Range '" + v + "' is too large: TIA V21 imports only single values, so a range is expanded into one entry per value (max 1000).");
            for (long x = e.From; x <= e.To; x++) list.Add(new TlEntry { From = x, To = x, Texts = e.Texts });
        }
        if (list.Count == 0) throw new Exception("No entries.");
        var dup = list.GroupBy(x => x.From).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) throw new Exception("Value " + dup.Key + " appears more than once.");
        return list;
    }

    static string Q(string s) { return "'" + (s ?? "").Replace("'", "''") + "'"; }

    static void BuildTextListYaml(string name, List<TlEntry> entries, List<string> langs, out string y, out string lib)
    {
        string libName = "TL_" + name;
        var sb = new StringBuilder();
        sb.AppendLine("#Version: 2.0");
        sb.AppendLine();
        sb.AppendLine("TextListContainers:");
        sb.AppendLine("  DeviceTextList:");
        sb.AppendLine("    ResourceListType: TextList");
        sb.AppendLine("    ResourceLists:");
        sb.AppendLine("      " + name + ":");
        sb.AppendLine("        Entries:");
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            sb.AppendLine("          Text_list_entry_" + i + ":");
            // TIA's own export writes all three; with Value alone the value is lost (tested).
            sb.AppendLine("            Value: " + e.From.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("            FromValue: " + e.From.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("            ToValue: " + e.To.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("            Text: " + libName + ".Text_" + i);
        }
        y = sb.ToString();

        var lb = new StringBuilder();
        lb.AppendLine("#Version: 2.0");
        lb.AppendLine();
        lb.AppendLine("TextLibraries:");
        lb.AppendLine("  " + libName + ":");
        lb.AppendLine("    Type: Text");
        lb.AppendLine("    Languages:");
        foreach (string l in langs) lb.AppendLine("    - " + l);
        lb.AppendLine("    DefaultLanguage: " + langs[0]);
        lb.AppendLine("    Entries:");
        Action<string, string[]> text = (id, t) =>
        {
            lb.AppendLine("      " + id + ":");
            lb.AppendLine("        Text:");
            for (int k = 0; k < langs.Count; k++) lb.AppendLine("        - " + Q(k < t.Length ? t[k] : t[0]));
        };
        for (int i = 0; i < entries.Count; i++) text("Text_" + i, entries[i].Texts);
        lib = lb.ToString();
    }

    static string TlTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tia-mcp", "tl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string ImportTextLists(HmiSoftware hmi, string yml, string libraryYml)
    {
        string dir = TlTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "Import.hmi.yml"), yml, new UTF8Encoding(false));
            if (!string.IsNullOrEmpty(libraryYml)) File.WriteAllText(Path.Combine(dir, "Import.TextLibrary.hmi.yml"), libraryYml, new UTF8Encoding(false));
            bool ok = hmi.HmiTextLists.Import(new DirectoryInfo(dir), "Import");
            if (!ok) throw new Exception("TIA refused the text list import (Import returned false). Check the YAML against action=export.");
            return "Imported text lists into " + hmi.Name + ". Not saved yet.";
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    static Dictionary<string, string> ExportFiles(HmiSoftware hmi, bool system)
    {
        var r = new Dictionary<string, string>();
        string dir = TlTempDir();
        try
        {
            IEnumerable<FileInfo> files;
            if (system) { if (hmi.HmiSystemTextLists.Count == 0) return r; files = hmi.HmiSystemTextLists.Export(new DirectoryInfo(dir), "Export"); }
            else { if (hmi.HmiTextLists.Count == 0) return r; files = hmi.HmiTextLists.Export(new DirectoryInfo(dir), "Export"); }
            foreach (FileInfo f in files) r[f.Name] = File.ReadAllText(f.FullName, Encoding.UTF8);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
        return r;
    }

    static string ExportTextListsRaw(HmiSoftware hmi, bool system)
    {
        var files = ExportFiles(hmi, system);
        if (files.Count == 0) return "No " + (system ? "system " : "") + "text lists on " + hmi.Name + ".";
        var sb = new StringBuilder();
        foreach (var kv in files)
        {
            string t = kv.Value;
            if (system && t.Length > 12000) t = t.Substring(0, 12000) + "\n... (" + kv.Value.Length + " chars, cut)";
            sb.AppendLine("===== " + kv.Key + " =====").AppendLine(t);
        }
        return sb.ToString();
    }

    // Languages of the HMI, read from a text library export (own lists first, else system lists).
    static List<string> TextLanguages(HmiSoftware hmi)
    {
        foreach (bool sys in new[] { false, true })
        {
            foreach (var kv in ExportFiles(hmi, sys))
            {
                if (!kv.Key.EndsWith(".TextLibrary.hmi.yml", StringComparison.OrdinalIgnoreCase)) continue;
                var langs = new List<string>();
                bool inLangs = false;
                foreach (string raw in kv.Value.Split('\n'))
                {
                    string t = raw.Trim();
                    if (t.StartsWith("Languages:")) { inLangs = true; continue; }
                    if (!inLangs) continue;
                    if (t.StartsWith("- ")) langs.Add(t.Substring(2).Trim());
                    else if (t.Length > 0) break;
                }
                if (langs.Count > 0) return langs;
            }
        }
        return new List<string> { "en-US" };
    }

    // Readable summary: list -> value -> text (first language), parsed from TIA's own export.
    static string ListTextLists(HmiSoftware hmi, string only)
    {
        var files = ExportFiles(hmi, false);
        string y = files.Where(k => !k.Key.EndsWith(".TextLibrary.hmi.yml", StringComparison.OrdinalIgnoreCase)).Select(k => k.Value).FirstOrDefault();
        string lib = files.Where(k => k.Key.EndsWith(".TextLibrary.hmi.yml", StringComparison.OrdinalIgnoreCase)).Select(k => k.Value).FirstOrDefault();
        if (y == null) return "No text lists on " + hmi.Name + ".";

        // text library: "Lib.Id" -> texts
        var texts = new Dictionary<string, List<string>>();
        if (lib != null)
        {
            string libName = null, id = null;
            foreach (string raw in lib.Replace("\r", "").Split('\n'))
            {
                int ind = raw.Length - raw.TrimStart().Length;
                string t = raw.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                if (ind == 2 && t.EndsWith(":")) { libName = t.TrimEnd(':'); id = null; continue; }
                if (ind == 6 && t.EndsWith(":")) { id = libName + "." + t.TrimEnd(':'); texts[id] = new List<string>(); continue; }
                if (id != null && ind >= 8 && t.StartsWith("- "))
                {
                    string v = t.Substring(2).Trim();
                    if (v.Length >= 2 && v.StartsWith("'") && v.EndsWith("'")) v = v.Substring(1, v.Length - 2).Replace("''", "'");
                    else if (v.Length >= 2 && v.StartsWith("\"") && v.EndsWith("\"")) v = v.Substring(1, v.Length - 2);
                    texts[id].Add(v);
                }
            }
        }
        Func<string, string> txt = r => { List<string> l; return texts.TryGetValue(r, out l) ? string.Join(" | ", l) : r; };

        var sb = new StringBuilder();
        string list = null, val = null;
        var rows = new List<KeyValuePair<long, string>>();   // value -> text of the current list
        Action flush = () =>
        {
            // consecutive values with the same text are shown as one range again
            rows.Sort((p, q2) => p.Key.CompareTo(q2.Key));
            for (int i = 0; i < rows.Count; )
            {
                int j = i;
                while (j + 1 < rows.Count && rows[j + 1].Key == rows[j].Key + 1 && rows[j + 1].Value == rows[i].Value) j++;
                sb.AppendLine("  " + (j == i ? rows[i].Key.ToString(CultureInfo.InvariantCulture) : rows[i].Key + ".." + rows[j].Key) + " = " + rows[i].Value);
                i = j + 1;
            }
            rows.Clear();
        };
        foreach (string raw in y.Replace("\r", "").Split('\n'))
        {
            int ind = raw.Length - raw.TrimStart().Length;
            string t = raw.Trim();
            if (t.Length == 0 || t.StartsWith("#")) continue;
            if (ind == 6 && t.EndsWith(":"))
            {
                flush();
                list = t.TrimEnd(':');
                if (only == null || string.Equals(list, only, StringComparison.OrdinalIgnoreCase)) sb.AppendLine(list + ":");
                continue;
            }
            if (list == null || (only != null && !string.Equals(list, only, StringComparison.OrdinalIgnoreCase))) continue;
            int c = t.IndexOf(':');
            if (c < 0) continue;
            string k = t.Substring(0, c).Trim(), v = t.Substring(c + 1).Trim();
            if (ind == 8 && v.Length > 0) sb.AppendLine("  (" + k + ": " + v + ")");
            else if (ind == 10) val = null;
            else if (k == "Value") val = v;   // TIA omits Value/FromValue/ToValue for 0
            else if (k == "Text") rows.Add(new KeyValuePair<long, string>(val == null ? 0 : long.Parse(val, CultureInfo.InvariantCulture), txt(v)));
            else if (ind >= 12 && k != "FromValue" && k != "ToValue") sb.AppendLine("    (" + k + ": " + v + ")");
        }
        flush();
        if (sb.Length == 0) return "Text list " + only + " not found. Lists: " + string.Join(", ", hmi.HmiTextLists.Select(x => x.Name));
        return sb.ToString();
    }
}
