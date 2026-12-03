// Audit log and dry run for the tools that change something.
// Every changing call (and every dry run) is appended as one JSON line to audit\audit-yyyy-MM.jsonl next to
// TiaMcp.exe. dry_run=true on a changing tool checks the target and shows what would run, without running it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using Siemens.Engineering;

static class Audit
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

    // Tools that never change the project, TIA or PLCSIM: no dry_run parameter, not logged.
    public static readonly HashSet<string> PureReadTools = new HashSet<string>
    {
        "tia_status", "tia_attach", "tia_project_tree", "tia_catalog_search", "tia_list_hardware", "tia_export_block",
        "tia_list_tags", "hmi_tree", "hmi_comfort_export_screen", "hmi_comfort_export_textlist", "hmi_comfort_export_tags",
        "hmi_download_info", "lib_list", "sim_status", "sim_list_tags", "sim_read", "tia_xref", "tia_project_report",
        "tia_audit_log"
    };

    public static string Folder
    {
        get { return Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "audit"); }
    }

    static string Arg(Dictionary<string, object> a, string k)
    {
        object v;
        if (!a.TryGetValue(k, out v) || v == null) return null;
        string s = Convert.ToString(v).Trim();
        return s.Length == 0 ? null : s.ToLowerInvariant();
    }

    // True when this particular call only reads (some tools read or write depending on their arguments).
    public static bool IsReadCall(string name, Dictionary<string, object> a)
    {
        if (PureReadTools.Contains(name)) return true;
        string action = Arg(a, "action");
        switch (name)
        {
            case "tia_project_attribute":
            case "tia_cpu_attribute":
            case "tia_block_attribute": return !a.ContainsKey("value");
            case "tia_simulation_support": return Arg(a, "enable") == null;
            case "tia_plc_security": return action == null || action == "get";
            case "tia_udt":
            case "tia_watch_table": return action == null || action == "list" || action == "export";
            case "hmi_logging": return action == null || action == "list";
            case "hmi_text_list": return action == null || action == "list" || action == "export";
            case "tia_sd": return action == null || action == "export";
            case "tia_network": return action == null || action == "list" || action == "read";
        }
        return false;
    }

    // Long values (SCL, XML, SD text) are stored as length + hash so the log stays small.
    static object Summarize(string key, object v)
    {
        if (key.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0) return "(hidden)";
        var s = v as string;
        if (s != null && s.Length > 300) return "(" + s.Length + " chars, sha256 " + Hash(s) + ") " + s.Substring(0, 120) + "...";
        if (v != null && !(v is string) && !v.GetType().IsPrimitive && !(v is decimal))
        {
            string j = Json.Serialize(v);
            if (j.Length > 300) return "(" + j.Length + " chars JSON, sha256 " + Hash(j) + ") " + j.Substring(0, 120) + "...";
        }
        return v;
    }

    static string Hash(string s)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").Substring(0, 16).ToLowerInvariant();
    }

    public static Dictionary<string, object> SummarizeArgs(Dictionary<string, object> a)
    {
        var r = new Dictionary<string, object>();
        foreach (var kv in a) if (kv.Key != "dry_run") r[kv.Key] = Summarize(kv.Key, kv.Value);
        return r;
    }

    public static void Write(string tool, Dictionary<string, object> a, bool dryRun, bool ok, string text, long ms)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var e = new Dictionary<string, object>
            {
                { "time", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") },
                { "tool", tool },
                { "dry_run", dryRun },
                { "ok", ok },
                { "ms", ms },
                { "project", Tia.OpenProjectPathOrNull() },
                { "args", SummarizeArgs(a) },
                { "result", text == null ? null : (text.Length > 600 ? text.Substring(0, 600) + "..." : text) }
            };
            File.AppendAllText(Path.Combine(Folder, "audit-" + DateTime.Now.ToString("yyyy-MM") + ".jsonl"), Json.Serialize(e) + "\n", new UTF8Encoding(false));
        }
        catch (Exception x) { Server.Log("Audit log write failed: " + x.Message); }
    }

    public static string DryRun(string tool, Dictionary<string, object> a, bool wouldBackup)
    {
        var sb = new StringBuilder();
        sb.AppendLine("DRY RUN: nothing was changed. " + tool + " would run with:");
        foreach (var kv in SummarizeArgs(a)) sb.AppendLine("  " + kv.Key + " = " + (kv.Value is string ? (string)kv.Value : Json.Serialize(kv.Value)));
        if (!tool.StartsWith("sim_") && tool != "tia_start" && tool != "tia_create_project")
        {
            sb.AppendLine("Checks:");
            sb.AppendLine("  " + Tia.DryRunChecks(a));
            if (wouldBackup && Tia.AutoBackupPending) sb.AppendLine("  The automatic safety backup (archive) would be made first.");
        }
        return sb.ToString();
    }

    // tia_audit_log: the last entries, newest last.
    public static string Read(int count, string tool, bool includeDryRuns)
    {
        if (!Directory.Exists(Folder)) return "No audit log yet (" + Folder + ").";
        var lines = new List<string>();
        foreach (string f in Directory.GetFiles(Folder, "audit-*.jsonl").OrderByDescending(x => x))
        {
            var fileLines = File.ReadAllLines(f, Encoding.UTF8);
            for (int i = fileLines.Length - 1; i >= 0 && lines.Count < count; i--)
            {
                Dictionary<string, object> e;
                try { e = Json.Deserialize<Dictionary<string, object>>(fileLines[i]); } catch { continue; }
                if (tool != null && !string.Equals(Convert.ToString(e["tool"]), tool, StringComparison.OrdinalIgnoreCase)) continue;
                if (!includeDryRuns && e.ContainsKey("dry_run") && e["dry_run"] is bool && (bool)e["dry_run"]) continue;
                string res = Convert.ToString(e["result"]).Replace("\r", " ").Replace("\n", " ");
                if (res.Length > 160) res = res.Substring(0, 160) + "...";
                lines.Add(e["time"] + " | " + e["tool"] + ((bool)e["dry_run"] ? " (dry run)" : "") + ((bool)e["ok"] ? "" : " FAILED") +
                          " | " + Json.Serialize(e["args"]) + " | " + res);
            }
            if (lines.Count >= count) break;
        }
        lines.Reverse();
        return lines.Count == 0 ? "No matching entries." : "Audit log (" + Folder + "):\n" + string.Join("\n", lines);
    }
}

static partial class Tia
{
    public static bool AutoBackupPending { get { return !_autoBackupDone; } }

    // Never attaches: only reports what the current attachment already has open.
    public static string OpenProjectPathOrNull()
    {
        try { return _portal != null && _portal.Projects.Count > 0 ? _portal.Projects[0].Path.FullName : null; }
        catch { return null; }
    }

    public static string DryRunChecks(Dictionary<string, object> a)
    {
        var sb = new StringBuilder();
        Project p;
        try { p = CurrentProject(); }
        catch (Exception e) { return "PROBLEM: " + e.Message; }
        sb.Append("Project " + p.Name + " is open (" + p.Path.FullName + ").");
        object plc;
        if (a.TryGetValue("plc", out plc) && plc != null && Convert.ToString(plc).Trim().Length > 0)
        {
            try { var pair = PlcPair(Convert.ToString(plc)); sb.Append(" PLC " + pair.Value.Name + " found (device " + pair.Key.Name + ")."); }
            catch (Exception e) { sb.Append(" PROBLEM: " + e.Message); }
        }
        return sb.ToString();
    }
}
