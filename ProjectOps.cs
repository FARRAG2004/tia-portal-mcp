// Project lifecycle: start TIA Portal, create / close projects.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.SW;

static partial class Tia
{
    const string PortalExe = @"C:\Program Files\Siemens\Automation\Portal V21\Bin\Siemens.Automation.Portal.exe";

    // Starts TIA Portal (with its user interface) as an independent process if none is running, waits until
    // Openness can attach, and optionally opens a project. TIA is started with Process.Start (not
    // new TiaPortal(...)) so it keeps running when this server exits.
    public static string StartPortal(string projectPath, int? timeoutSeconds)
    {
        if (projectPath != null && !File.Exists(projectPath)) throw new Exception("Project file not found: " + projectPath);
        string log = "";
        if (TiaPortal.GetProcesses().Count == 0)
        {
            if (!File.Exists(PortalExe)) throw new Exception("TIA Portal V21 not found at " + PortalExe);
            Detach();   // any old attachment points at a dead process
            Process.Start(new ProcessStartInfo(PortalExe) { UseShellExecute = true });
            log += "Started TIA Portal. ";
            DateTime until = DateTime.Now.AddSeconds(timeoutSeconds ?? 300);
            Exception last = null;
            while (true)
            {
                if (DateTime.Now > until)
                    throw new Exception("TIA Portal did not become ready within " + (timeoutSeconds ?? 300) + " s" + (last != null ? " (last error: " + last.Message.Split('\n')[0] + ")" : "") +
                                        ". If TIA shows an Openness access dialog, approve it and call tia_start again.");
                Thread.Sleep(3000);
                if (TiaPortal.GetProcesses().Count == 0) continue;
                try { Detach(); Portal(); break; }
                catch (Exception e) { last = e; Detach(); }
            }
            log += "Attached (PID " + _pid + "). ";
        }
        else
        {
            Portal();
            log += "TIA Portal is already running (PID " + _pid + "), attached. ";
        }

        TiaPortal portal = Portal();
        if (projectPath != null)
        {
            string full = Path.GetFullPath(projectPath);
            if (portal.Projects.Count > 0)
            {
                Project open = portal.Projects[0];
                if (string.Equals(open.Path.FullName, full, StringComparison.OrdinalIgnoreCase)) return log + "Project " + open.Name + " is already open.";
                throw new Exception(log + "Another project is open (" + open.Path.FullName + "). Close it first with tia_close_project.");
            }
            Project p = portal.Projects.Open(new FileInfo(full));
            log += "Opened project " + p.Name + ".";
        }
        else log += portal.Projects.Count > 0 ? "Open project: " + portal.Projects[0].Name + "." : "No project open.";
        return log;
    }

    // Go online with a PLC in TIA through the PLCSIM virtual adapter only (never a real PLC).
    public static string GoOnline(string plcName, bool online)
    {
        var pair = PlcPair(plcName);
        Siemens.Engineering.HW.DeviceItem cpu = CpuItem(pair.Key);
        var op = cpu.GetService<Siemens.Engineering.Online.OnlineProvider>();
        if (op == null) throw new Exception(pair.Key.Name + " has no online provider.");
        if (!online)
        {
            op.GoOffline();
            return pair.Key.Name + " is offline (" + op.State + ").";
        }
        var mode = op.Configuration.Modes.FirstOrDefault(m => m.Name == "PN/IE");
        if (mode == null) throw new Exception("No PN/IE connection mode.");
        var pc = mode.PcInterfaces.FirstOrDefault(x => x.Name.IndexOf("PLCSIM", StringComparison.OrdinalIgnoreCase) >= 0);
        if (pc == null) throw new Exception("PLCSIM virtual adapter not found: going online is limited to PLCSIM.");
        var target = pc.TargetInterfaces.First();
        op.Configuration.ApplyConfiguration(target);
        _downloadLog = new System.Collections.Generic.List<string>();
        op.Configuration.OnlineLegitimation += TrustPlcsimCertificate;
        Siemens.Engineering.Online.OnlineState st;
        try { st = op.GoOnline(); }
        finally { op.Configuration.OnlineLegitimation -= TrustPlcsimCertificate; }
        string trusted = _downloadLog.Count > 0 ? " " + string.Join("; ", _downloadLog) + "." : "";
        return pair.Key.Name + " online via " + pc.Name + ": " + st + " (state " + op.State + ")." + trusted + " The online/offline comparison icons now show in TIA's project tree.";
    }

    // Project setting "Support simulation during block compilation" (needed for PLCSIM downloads of protected/know-how blocks).
    public static string SimulationSupport(bool? enable)
    {
        Project p = CurrentProject();
        var sp = p.GetService<PlcSimulationSettingsProvider>();
        if (sp == null) throw new Exception("PlcSimulationSettingsProvider not available on the project.");
        if (enable.HasValue) sp.IsSimulationDuringBlockCompilationEnabled = enable.Value;
        return "Support simulation during block compilation = " + sp.IsSimulationDuringBlockCompilationEnabled + (enable.HasValue ? " (set, not saved yet)." : ".");
    }

    public static string CloseProject(bool save)
    {
        Project p = CurrentProject();
        string name = p.Name;
        if (save) p.Save();
        p.Close();
        return "Closed project " + name + (save ? " (saved first)." : " WITHOUT saving: unsaved changes are discarded.");
    }

    public static string CreateProject(string folder, string name)
    {
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(name)) throw new Exception("folder and name are required.");
        TiaPortal portal = Portal();
        if (portal.Projects.Count > 0) throw new Exception("Project " + portal.Projects[0].Name + " is open. Close it first with tia_close_project (one project at a time).");
        string target = Path.Combine(folder, name);
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()) throw new Exception("Folder already exists and is not empty: " + target);
        Directory.CreateDirectory(folder);
        Project p = portal.Projects.Create(new DirectoryInfo(folder), name);
        return "Created and opened project " + p.Name + " at " + p.Path.FullName + ". Add devices with tia_add_device.";
    }
}
