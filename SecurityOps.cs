using System;
using System.Text;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;

// PLC protection settings a new CPU needs changed before it can be downloaded to PLCSIM.
// Lowers protection only on explicit request (confirm=true); no passwords are handled here.
static partial class Tia
{
    public static string PlcSecurity(string plcName, string action, string level, bool confirm)
    {
        var pair = PlcPair(plcName);
        DeviceItem cpu = CpuItem(pair.Key);
        action = (action ?? "get").ToLowerInvariant();
        if (action == "get") return DescribeSecurity(pair.Key.Name, cpu);
        if (!confirm) throw new Exception("'" + action + "' lowers or changes PLC protection. Ask the user first, then pass confirm=true. Only for test / PLCSIM projects.");

        if (action == "unprotect_config_data" || action == "unprotect_download_data")
        {
            var secret = cpu.GetService<PlcMasterSecretConfigurator>();
            if (secret == null) throw new Exception("This CPU has no confidential-configuration-data protection service.");
            if (action == "unprotect_config_data") secret.Unprotect();
            else secret.UnprotectAllPlcConfiguration();
        }
        else if (action == "set_access_level")
        {
            var access = cpu.GetService<PlcAccessLevelProvider>();
            if (access == null) throw new Exception("This CPU has no access level service.");
            if (level == null) throw new Exception("level is required: " + string.Join(", ", Enum.GetNames(typeof(PlcProtectionAccessLevel))));
            access.PlcProtectionAccessLevel = (PlcProtectionAccessLevel)Enum.Parse(typeof(PlcProtectionAccessLevel), level, true);
        }
        else throw new Exception("Unknown action '" + action + "'. Use get, unprotect_config_data, unprotect_download_data, set_access_level.");

        return DescribeSecurity(pair.Key.Name, CpuItem(pair.Key)) + "Not saved yet. Compile with hardware=true before downloading.";
    }

    static string DescribeSecurity(string plc, DeviceItem cpu)
    {
        var sb = new StringBuilder();
        sb.AppendLine(plc + " protection (" + cpu.TypeIdentifier + "):");
        sb.AppendLine("  Confidential configuration data: " + Probe(delegate
        {
            var s = cpu.GetService<PlcMasterSecretConfigurator>();
            return s == null ? "not available" : Convert.ToString(s.MasterSecretConfiguration);
        }));
        sb.AppendLine("  Access level: " + Probe(delegate
        {
            var s = cpu.GetService<PlcAccessLevelProvider>();
            return s == null ? "not available" : Convert.ToString(s.PlcProtectionAccessLevel);
        }));
        sb.AppendLine("  Access control: " + Probe(delegate
        {
            var s = cpu.GetService<PlcAccessControlConfigurationProvider>();
            return s == null ? "not available" : Convert.ToString(s.PlcAccessControlConfiguration);
        }));
        return sb.ToString();
    }

    static string Probe(Func<string> read)
    {
        try { return read(); }
        catch (Exception e) { return "error: " + e.Message.Trim(); }
    }
}
