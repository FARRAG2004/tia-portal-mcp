// Read and edit single networks of a LAD/FBD block through SIMATIC SD: export the block as documents,
// change one NETWORK ... END_NETWORK section in the .s7dcl text, import the block back (Override).
// The other networks go through export/import unchanged.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;

static partial class Tia
{
    class SdNetwork { public int Start, NetLine, End; }   // line indexes: pragma start, NETWORK line, END_NETWORK line

    static List<SdNetwork> ParseNetworks(List<string> lines)
    {
        var nets = new List<SdNetwork>();
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Trim() != "NETWORK") continue;
            int start = i;
            // The pragma before NETWORK ({ S7_Language := ...; S7_NetworkTitle := ... }), possibly over several lines.
            if (i > 0 && lines[i - 1].Trim().EndsWith("}"))
            {
                int j = i - 1;
                while (j > 0 && !lines[j].Trim().StartsWith("{")) j--;
                if (lines[j].Trim().StartsWith("{")) start = j;
            }
            int end = i + 1;
            while (end < lines.Count && lines[end].Trim() != "END_NETWORK") end++;
            if (end >= lines.Count) throw new Exception("NETWORK at line " + (i + 1) + " has no END_NETWORK.");
            nets.Add(new SdNetwork { Start = start, NetLine = i, End = end });
            i = end;
        }
        return nets;
    }

    // .s7res: "MultiLingualTexts:" then "  - id: MLC_x" with one "    <culture>: text" line per language.
    static Dictionary<string, string> ParseRes(string res)
    {
        var map = new Dictionary<string, string>();
        if (string.IsNullOrEmpty(res)) return map;
        string id = null;
        foreach (string raw in res.Replace("\r", "").Split('\n'))
        {
            var mId = Regex.Match(raw, @"^\s*-\s*id:\s*(\S+)\s*$");
            if (mId.Success) { id = mId.Groups[1].Value.Trim('"', '\''); continue; }
            var mText = Regex.Match(raw, @"^\s+([A-Za-z]{2}-[A-Za-z]{2}):\s?(.*)$");
            if (mText.Success && id != null && !map.ContainsKey(id)) map[id] = Unyaml(mText.Groups[2].Value);
        }
        return map;
    }

    static string Unyaml(string v)
    {
        v = v.Trim();
        if (v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"') return v.Substring(1, v.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
        if (v.Length >= 2 && v[0] == '\'' && v[v.Length - 1] == '\'') return v.Substring(1, v.Length - 2).Replace("''", "'");
        return v;
    }

    const string TextPragmas = "(S7_NetworkTitle|S7_NetworkComment)(\\s*:=\\s*)\"([^\"]*)\"";

    // MLC ids -> plain text (double quotes inside become single quotes), so the network can be edited and sent back.
    static string ResolveTexts(string text, Dictionary<string, string> res)
    {
        return Regex.Replace(text, TextPragmas, m =>
        {
            string t;
            return res.TryGetValue(m.Groups[3].Value, out t) ? m.Groups[1].Value + m.Groups[2].Value + "\"" + t.Replace("\"", "'").Replace("\n", " ") + "\"" : m.Value;
        });
    }

    // Plain titles/comments in new text -> new MLC ids added to the .s7res.
    static string StoreTexts(string text, ref string res)
    {
        var added = new StringBuilder();
        var known = ParseRes(res);
        int n = 0;
        string result = Regex.Replace(text, TextPragmas, m =>
        {
            if (m.Groups[3].Value.StartsWith("MLC_") && known.ContainsKey(m.Groups[3].Value)) return m.Value;
            string id;
            do { id = "MLC_net" + (n++); } while (known.ContainsKey(id));
            added.Append("  - id: " + id + "\n    en-US: \"" + m.Groups[3].Value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"\n");
            return m.Groups[1].Value + m.Groups[2].Value + "\"" + id + "\"";
        });
        if (added.Length > 0)
        {
            if (string.IsNullOrEmpty(res)) res = "MultiLingualTexts:\n" + added;
            else
            {
                int at = res.IndexOf("MultiLingualTexts:", StringComparison.Ordinal);
                if (at < 0) res = res.TrimEnd() + "\nMultiLingualTexts:\n" + added;
                else
                {
                    int eol = res.IndexOf('\n', at);
                    res = eol < 0 ? res + "\n" + added : res.Substring(0, eol + 1) + added + res.Substring(eol + 1);
                }
            }
        }
        return result;
    }

    // Drops "- id: X" entries (with their text lines) whose id the .s7dcl does not reference any more.
    static string KeepUsedTexts(string res, string dcl)
    {
        if (string.IsNullOrEmpty(res)) return res;
        var sb = new StringBuilder();
        bool keep = true;
        int kept = 0;
        foreach (string line in res.Split('\n'))
        {
            var m = Regex.Match(line, @"^\s*-\s*id:\s*(\S+)\s*$");
            if (m.Success)
            {
                string id = m.Groups[1].Value.Trim('"', '\'');
                keep = dcl.Contains("\"" + id + "\"");
                if (keep) kept++;
            }
            else if (line.Length > 0 && !char.IsWhiteSpace(line[0])) keep = true;   // next top-level key
            if (keep) sb.Append(line).Append('\n');
        }
        return kept == 0 && !Regex.IsMatch(dcl, "\"MLC_") ? null : sb.ToString().TrimEnd('\n') + "\n";
    }

    // Accepts a full network (pragma + NETWORK ... END_NETWORK) or only its body (RUNG ... END_RUNG lines).
    static string NormalizeNetwork(string text, string title, string language, string indent)
    {
        var lines = text.Replace("\r", "").Trim('\n').Split('\n').ToList();
        string pragma = null;
        List<string> body;
        int netIdx = lines.FindIndex(l => l.Trim() == "NETWORK");
        if (netIdx < 0) body = lines;
        else
        {
            int endIdx = lines.FindLastIndex(l => l.Trim() == "END_NETWORK");
            if (endIdx < netIdx) throw new Exception("text has NETWORK but no END_NETWORK.");
            if (netIdx > 0) pragma = string.Join(" ", lines.Take(netIdx).Select(l => l.Trim())).Trim();
            body = lines.Skip(netIdx + 1).Take(endIdx - netIdx - 1).ToList();
        }
        if (string.IsNullOrEmpty(pragma)) pragma = "{ S7_Language := \"" + (language ?? "LAD") + "\" }";
        if (!pragma.StartsWith("{") || !pragma.EndsWith("}")) throw new Exception("The lines before NETWORK must be one { ... } pragma.");
        if (language != null)
            pragma = Regex.IsMatch(pragma, "S7_Language\\s*:=")
                ? Regex.Replace(pragma, "S7_Language\\s*:=\\s*\"[^\"]*\"", "S7_Language := \"" + language + "\"")
                : pragma.Substring(0, pragma.Length - 1).TrimEnd() + "; S7_Language := \"" + language + "\" }";
        if (title != null)
        {
            string t = title.Replace("\"", "'");
            pragma = Regex.IsMatch(pragma, "S7_NetworkTitle\\s*:=")
                ? Regex.Replace(pragma, "S7_NetworkTitle\\s*:=\\s*\"[^\"]*\"", "S7_NetworkTitle := \"" + t.Replace("$", "$$") + "\"")
                : pragma.Substring(0, pragma.Length - 1).TrimEnd() + "; S7_NetworkTitle := \"" + t + "\" }";
        }
        // Re-indent the body under NETWORK, keeping its relative indentation.
        int minIndent = body.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
        var sb = new StringBuilder();
        sb.Append(indent + pragma + "\n" + indent + "NETWORK\n");
        foreach (string l in body) sb.Append(l.Trim().Length == 0 ? "\n" : indent + "    " + l.Substring(minIndent).TrimEnd() + "\n");
        sb.Append(indent + "END_NETWORK");
        return sb.ToString();
    }

    static string NetLanguage(List<string> lines, SdNetwork n)
    {
        var m = Regex.Match(string.Join(" ", lines.Skip(n.Start).Take(n.NetLine - n.Start)), "S7_Language\\s*:=\\s*\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    public static string Network(string plcName, string blockName, string action, int? index, string text, string title, string language)
    {
        PlcSoftware plc = FindPlc(plcName);
        PlcBlock b = FindBlock(plc.BlockGroup, blockName);
        if (b == null) throw new Exception("Block '" + blockName + "' not found in " + plc.Name);
        action = (action ?? "list").ToLowerInvariant();
        string dir = Path.GetDirectoryName(TempFile("x"));
        try
        {
            DocumentExportResult r = b.ExportAsDocuments(new DirectoryInfo(dir), b.Name);
            if (r.State == DocumentResultState.Failure)
                throw new Exception("SD export failed: " + string.Join("; ", r.Messages.Select(m => m.Message)) + " (GRAPH and STL networks are not supported)");
            FileInfo dclFile = r.ExportedDocuments.FirstOrDefault(f => f.Extension.Equals(".s7dcl", StringComparison.OrdinalIgnoreCase));
            FileInfo resFile = r.ExportedDocuments.FirstOrDefault(f => f.Extension.Equals(".s7res", StringComparison.OrdinalIgnoreCase));
            if (dclFile == null) throw new Exception("SD export gave no .s7dcl file.");
            string dcl = File.ReadAllText(dclFile.FullName).Replace("\r", "");
            string res = resFile != null ? File.ReadAllText(resFile.FullName).Replace("\r", "") : null;
            var texts = ParseRes(res);
            var lines = dcl.Split('\n').ToList();
            var nets = ParseNetworks(lines);

            if (action == "list")
            {
                if (nets.Count == 0) return b.Name + " has no networks (an SCL/DB block is edited as a whole with tia_sd or tia_import_scl).";
                var sb = new StringBuilder(b.Name + ": " + nets.Count + " networks\n");
                for (int i = 0; i < nets.Count; i++)
                {
                    var n = nets[i];
                    string head = ResolveTexts(string.Join(" ", lines.Skip(n.Start).Take(n.NetLine - n.Start).Select(l => l.Trim())), texts);
                    var mt = Regex.Match(head, "S7_NetworkTitle\\s*:=\\s*\"([^\"]*)\"");
                    sb.AppendLine("  " + (i + 1) + ". [" + (NetLanguage(lines, n) ?? "?") + "] " + (mt.Success ? mt.Groups[1].Value : "(no title)") +
                                  "  (" + (n.End - n.NetLine - 1) + " lines)");
                }
                return sb.ToString();
            }

            if (action == "read")
            {
                var pick = new List<int>();
                if (index.HasValue) pick.Add(index.Value); else for (int i = 1; i <= nets.Count; i++) pick.Add(i);
                var sb = new StringBuilder();
                foreach (int i in pick)
                {
                    if (i < 1 || i > nets.Count) throw new Exception("index must be 1.." + nets.Count);
                    var n = nets[i - 1];
                    sb.AppendLine("// network " + i);
                    sb.AppendLine(ResolveTexts(string.Join("\n", lines.Skip(n.Start).Take(n.End - n.Start + 1)), texts));
                }
                return sb.ToString();
            }

            if (action != "replace" && action != "insert" && action != "delete")
                throw new Exception("action must be list, read, replace, insert or delete.");
            if (!index.HasValue) throw new Exception("index is required (" + (action == "insert" ? "insert after network n, 0 = first" : "1.." + nets.Count) + ").");
            int idx = index.Value;
            string indent = nets.Count > 0 ? lines[nets[0].NetLine].Substring(0, lines[nets[0].NetLine].Length - lines[nets[0].NetLine].TrimStart().Length) : "    ";
            string what;
            if (action == "delete")
            {
                if (idx < 1 || idx > nets.Count) throw new Exception("index must be 1.." + nets.Count);
                if (nets.Count == 1) throw new Exception("Can't delete the only network.");
                var n = nets[idx - 1];
                lines.RemoveRange(n.Start, n.End - n.Start + 1);
                what = "Deleted network " + idx;
            }
            else
            {
                if (string.IsNullOrEmpty(text)) throw new Exception("text is required: the network in SIMATIC SD (RUNG ... END_RUNG lines, or a full { pragma } NETWORK ... END_NETWORK).");
                string newText;
                if (action == "replace")
                {
                    if (idx < 1 || idx > nets.Count) throw new Exception("index must be 1.." + nets.Count);
                    var n = nets[idx - 1];
                    string oldHead = ResolveTexts(string.Join(" ", lines.Skip(n.Start).Take(n.NetLine - n.Start).Select(l => l.Trim())), texts);
                    var mt = Regex.Match(oldHead, "S7_NetworkTitle\\s*:=\\s*\"([^\"]*)\"");
                    bool fullNet = Regex.IsMatch(text, @"^\s*NETWORK\s*$", RegexOptions.Multiline);
                    // Body only: keep the old title and language unless new ones are given.
                    newText = NormalizeNetwork(text, title ?? (!fullNet && mt.Success ? mt.Groups[1].Value : null), language ?? NetLanguage(lines, n), indent);
                    newText = StoreTexts(newText, ref res);
                    lines.RemoveRange(n.Start, n.End - n.Start + 1);
                    lines.InsertRange(n.Start, newText.Split('\n'));
                    what = "Replaced network " + idx;
                }
                else
                {
                    if (idx < 0 || idx > nets.Count) throw new Exception("index must be 0.." + nets.Count + " (insert after that network).");
                    string lang = language ?? (nets.Count > 0 ? NetLanguage(lines, nets[Math.Max(0, idx - 1)]) : null);
                    newText = StoreTexts(NormalizeNetwork(text, title, lang, indent), ref res);
                    int at;
                    if (nets.Count == 0)
                    {
                        at = lines.FindLastIndex(l => Regex.IsMatch(l.Trim(), "^END_(FUNCTION_BLOCK|FUNCTION|ORGANIZATION_BLOCK)$"));
                        if (at < 0) throw new Exception("Block end not found in the SD text.");
                    }
                    else at = idx == 0 ? nets[0].Start : nets[idx - 1].End + 1;
                    lines.InsertRange(at, newText.Split('\n'));
                    what = "Inserted a network at position " + (idx + 1);
                }
            }

            // Import the edited block back (replaces it).
            string inDir = Path.Combine(dir, "in");
            Directory.CreateDirectory(inDir);
            string newDcl = string.Join("\n", lines);
            res = KeepUsedTexts(res, newDcl);   // TIA rejects a .s7res with ids the .s7dcl no longer uses
            File.WriteAllText(Path.Combine(inDir, b.Name + ".s7dcl"), newDcl, new UTF8Encoding(false));
            if (!string.IsNullOrEmpty(res)) File.WriteAllText(Path.Combine(inDir, b.Name + ".s7res"), res, new UTF8Encoding(false));
            string bname = b.Name;
            var group = b.Parent as PlcBlockGroup;
            DocumentImportResultForBlocks ir = (group ?? plc.BlockGroup).Blocks.ImportFromDocuments(new DirectoryInfo(inDir), bname, ImportDocumentOptions.Override);
            var msgs = ir.Messages.Select(m => m.Message).ToList();
            if (ir.State == DocumentResultState.Failure)
                throw new Exception("Import failed: " + string.Join("; ", msgs));
            int count = ParseNetworks(lines).Count;
            return what + " of " + bname + " (" + count + " networks now). Import: " + ir.State + ". Not saved yet; run tia_compile." +
                   (msgs.Count == 0 ? "" : "\n" + string.Join("\n", msgs));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
