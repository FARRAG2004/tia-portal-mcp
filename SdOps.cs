// SIMATIC SD (V21 "document" text format: .s7dcl code + .s7res texts) for blocks and PLC data types.
// Readable text for LAD/FBD/SCL/DB, an alternative to SimaticML XML. GRAPH and blocks with STL
// networks are not supported by TIA in this format.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;

static partial class Tia
{
    // Read all attributes of a block (value null) or set one (enum names, bool, numbers and strings are converted).
    public static string BlockAttribute(string plcName, string blockName, string name, string value)
    {
        PlcSoftware plc = FindPlc(plcName);
        PlcBlock b = FindBlock(plc.BlockGroup, blockName);
        if (b == null) throw new Exception("Block '" + blockName + "' not found in " + plc.Name);
        if (string.IsNullOrEmpty(name) || value == null)
        {
            var sb = new StringBuilder();
            foreach (EngineeringAttributeInfo info in b.GetAttributeInfos())
            {
                if (!string.IsNullOrEmpty(name) && !info.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                object v;
                try { v = b.GetAttribute(info.Name); } catch (Exception e) { v = "(" + e.Message.Split('\n')[0] + ")"; }
                sb.AppendLine(info.Name + " = " + v + (info.AccessMode.ToString().Contains("Write") ? "  [writable]" : ""));
            }
            return sb.ToString();
        }
        object current = b.GetAttribute(name);
        object typed = value;
        Type t = current == null ? typeof(string) : current.GetType();
        if (t.IsEnum) typed = Enum.Parse(t, value, true);
        else if (t == typeof(bool)) typed = bool.Parse(value);
        else if (t == typeof(int)) typed = int.Parse(value);
        else if (t == typeof(double)) typed = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        b.SetAttribute(name, typed);
        return blockName + "." + name + " = " + b.GetAttribute(name) + ". Not saved yet.";
    }

    public static string Sd(string plcName, string action, string name, string kind, string dcl, string res)
    {
        PlcSoftware plc = FindPlc(plcName);
        if (string.IsNullOrEmpty(name)) throw new Exception("Pass name (block or PLC data type).");
        string dir = Path.GetDirectoryName(TempFile("x"));
        try
        {
            if ((action ?? "export").ToLowerInvariant() == "export")
            {
                DocumentExportResult r;
                PlcBlock b = FindBlock(plc.BlockGroup, name);
                if (b != null) r = b.ExportAsDocuments(new DirectoryInfo(dir), b.Name);
                else r = FindType(plc, name).ExportAsDocuments(new DirectoryInfo(dir), name);
                if (r.State == DocumentResultState.Failure)
                    throw new Exception("Export failed: " + string.Join("; ", r.Messages.Select(m => m.Message)) +
                                        " (GRAPH blocks and blocks with STL networks can't be exported this way: use tia_export_block format xml)");
                // Format: "===== <file> =====" sections, nothing else, so the whole text can be passed back to import.
                var sb = new StringBuilder();
                foreach (FileInfo f in r.ExportedDocuments)
                {
                    sb.AppendLine("===== " + f.Name + " =====");
                    sb.AppendLine(File.ReadAllText(f.FullName).TrimEnd());
                }
                return sb.ToString();
            }
            if ((action ?? "").ToLowerInvariant() != "import") throw new Exception("action must be export or import.");
            if (string.IsNullOrEmpty(dcl)) throw new Exception("Pass dcl (the .s7dcl text, or the whole export output with its ===== sections). res (.s7res) is optional.");
            // The whole export output (with "===== x.s7dcl =====" / "===== x.s7res =====" sections) is accepted too.
            if (dcl.Contains("===== "))
            {
                var parts = System.Text.RegularExpressions.Regex.Split(dcl, @"^===== (.+?) =====\r?$", System.Text.RegularExpressions.RegexOptions.Multiline);
                string d = null, rs = null;
                for (int i = 1; i + 1 < parts.Length; i += 2)
                {
                    string ext = Path.GetExtension(parts[i].Trim()).ToLowerInvariant();
                    if (ext == ".s7dcl") d = parts[i + 1].Trim('\r', '\n');
                    else if (ext == ".s7res") rs = parts[i + 1].Trim('\r', '\n');
                }
                if (d == null) throw new Exception("No .s7dcl section found in dcl.");
                dcl = d;
                if (string.IsNullOrEmpty(res)) res = rs;
            }
            // Hand-written text may give titles/comments as plain strings; SD wants resource ids (MLC_x) plus an
            // .s7res file. Convert them and build the .s7res when none was passed.
            if (string.IsNullOrEmpty(res))
            {
                var texts = new List<KeyValuePair<string, string>>();
                dcl = System.Text.RegularExpressions.Regex.Replace(dcl,
                    "(S7_NetworkTitle|S7_NetworkComment|S7_BlockTitle|S7_BlockComment)(\\s*:=\\s*)\"([^\"]*)\"",
                    m =>
                    {
                        if (m.Groups[3].Value.StartsWith("MLC_")) return m.Value;
                        string id = "MLC_t" + texts.Count;
                        texts.Add(new KeyValuePair<string, string>(id, m.Groups[3].Value));
                        return m.Groups[1].Value + m.Groups[2].Value + "\"" + id + "\"";
                    });
                if (texts.Count > 0)
                {
                    var rb = new StringBuilder("MultiLingualTexts:\n");
                    foreach (var t in texts)
                        // YAML: quote the text (titles often contain ':' which breaks a plain scalar).
                        rb.Append("  - id: " + t.Key + "\n    en-US: \"" + t.Value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ") + "\"\n");
                    res = rb.ToString();
                }
            }
            File.WriteAllText(Path.Combine(dir, name + ".s7dcl"), dcl, new UTF8Encoding(false));
            if (!string.IsNullOrEmpty(res)) File.WriteAllText(Path.Combine(dir, name + ".s7res"), res, new UTF8Encoding(false));
            bool isType = (kind ?? "").ToLowerInvariant() == "type" || (kind ?? "").ToLowerInvariant() == "udt" ||
                          (kind == null && dcl.TrimStart().StartsWith("TYPE", StringComparison.OrdinalIgnoreCase));
            var msgs = new List<string>();
            string state;
            if (isType)
            {
                DocumentImportResultForTypes r = plc.TypeGroup.Types.ImportFromDocuments(new DirectoryInfo(dir), name, ImportDocumentOptions.Override);
                state = r.State.ToString();
                msgs.AddRange(r.Messages.Select(m => m.Message));
            }
            else
            {
                DocumentImportResultForBlocks r = plc.BlockGroup.Blocks.ImportFromDocuments(new DirectoryInfo(dir), name, ImportDocumentOptions.Override);
                state = r.State.ToString();
                msgs.AddRange(r.Messages.Select(m => m.Message));
            }
            return "Import " + name + ": " + state + ". Not saved yet." + (msgs.Count == 0 ? "" : "\n" + string.Join("\n", msgs));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
