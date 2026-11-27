// WinCC Unified tag logging (data logs + logging tags), acquisition cycles and tag limits.
// API usage (DataLogs.Create, HmiTag.LoggingTags, LoggingMode/Cycle) follows dodup/TIA-MCP-Server (MIT), see NOTICE.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.HmiLogging;
using Siemens.Engineering.HmiUnified.HmiTags;
using Siemens.Engineering.HmiUnified.LoggingTags;

static partial class Hmi
{
    // action: list | create_log | log_tags | acquisition | limits
    public static string Logging(string hmiName, string action, string log, string tags, string mode, string cycle, string min, string max)
    {
        HmiSoftware hmi = RequireUnified(Find(hmiName));
        var sb = new StringBuilder();
        switch ((action ?? "list").ToLowerInvariant())
        {
            case "list":
            {
                sb.AppendLine("Data logs: " + (hmi.DataLogs.Count == 0 ? "(none)" : string.Join(", ", hmi.DataLogs.Select(d => d.Name))));
                foreach (HmiTag t in hmi.Tags)
                {
                    var lts = t.LoggingTags.ToList();
                    sb.AppendLine("  " + t.Name + " | cycle " + t.AcquisitionCycle +
                                  (lts.Count == 0 ? "" : " | logged: " + string.Join(", ", lts.Select(l => l.DataLog + " " + l.LoggingMode + (l.LoggingMode == HmiLoggingMode.Cyclic ? " " + l.Cycle : "")))));
                }
                return sb.ToString();
            }
            case "create_log":
            {
                if (string.IsNullOrEmpty(log)) throw new Exception("Pass log (data log name).");
                if (hmi.DataLogs.Find(log) != null) return "Data log " + log + " already exists.";
                hmi.DataLogs.Create(log);
                return "Created data log " + log + " in " + hmi.Name + ". Not saved yet.";
            }
            case "log_tags":
            {
                if (string.IsNullOrEmpty(log) || string.IsNullOrEmpty(tags)) throw new Exception("Pass log and tags.");
                HmiDataLog dl = hmi.DataLogs.Find(log) ?? hmi.DataLogs.Create(log);
                HmiLoggingMode lm = HmiLoggingMode.Cyclic;
                if (!string.IsNullOrEmpty(mode)) lm = (HmiLoggingMode)Enum.Parse(typeof(HmiLoggingMode), mode, true);
                foreach (string n in Split(tags))
                {
                    HmiTag t = hmi.Tags.Find(n);
                    if (t == null) { sb.AppendLine(n + ": HMI tag not found"); continue; }
                    HmiLoggingTag lt = t.LoggingTags.Find(t.Name) ?? t.LoggingTags.Create(t.Name);
                    lt.DataLog = dl.Name;
                    lt.LoggingMode = lm;
                    if (lm == HmiLoggingMode.Cyclic) lt.Cycle = cycle ?? "T1s";
                    sb.AppendLine(n + " -> " + dl.Name + " (" + lm + (lm == HmiLoggingMode.Cyclic ? " " + lt.Cycle : "") + ")");
                }
                return sb + "Not saved yet.";
            }
            case "acquisition":
            {
                if (string.IsNullOrEmpty(cycle)) throw new Exception("Pass cycle, e.g. T100ms, T500ms, T1s.");
                IEnumerable<string> names = string.IsNullOrEmpty(tags) ? hmi.Tags.Select(t => t.Name).ToList() : Split(tags);
                foreach (string n in names)
                {
                    HmiTag t = hmi.Tags.Find(n);
                    if (t == null) { sb.AppendLine(n + ": not found"); continue; }
                    if (string.IsNullOrEmpty(tags) && string.IsNullOrEmpty(t.Connection)) continue; // all: only PLC tags
                    t.AcquisitionCycle = cycle;
                    sb.AppendLine(n + " cycle " + t.AcquisitionCycle);
                }
                return sb + "Not saved yet.";
            }
            case "limits":
            {
                if (string.IsNullOrEmpty(tags)) throw new Exception("Pass tags.");
                var ci = CultureInfo.InvariantCulture;
                foreach (string n in Split(tags))
                {
                    HmiTag t = hmi.Tags.Find(n);
                    if (t == null) { sb.AppendLine(n + ": not found"); continue; }
                    if (min != null) { t.InitialMinValue.ValueType = HmiLimitValueType.Constant; t.InitialMinValue.Value = double.Parse(min, ci); }
                    if (max != null) { t.InitialMaxValue.ValueType = HmiLimitValueType.Constant; t.InitialMaxValue.Value = double.Parse(max, ci); }
                    sb.AppendLine(n + " limits " + (min ?? "-") + " .. " + (max ?? "-"));
                }
                return sb + "Not saved yet.";
            }
        }
        throw new Exception("Unknown action. Use list, create_log, log_tags, acquisition or limits.");
    }

    static List<string> Split(string s)
    {
        return s.Split(',', ';').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
    }
}
