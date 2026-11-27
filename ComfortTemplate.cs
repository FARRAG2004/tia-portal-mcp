// Comfort panels with a ready start screen. Openness V21 cannot set the Comfort runtime start screen, but a
// device cloned from a master copy keeps its runtime settings. So: make a clean template once from a panel whose
// start screen was set by hand (hmi_comfort_make_template), then create panels from it (hmi_comfort_create).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Library;
using Siemens.Engineering.Library.MasterCopies;

static partial class Tia
{
    static string TemplateLibraryFolder
    {
        get { return Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "Templates"); }
    }
    const string TemplateLibraryName = "TiaMcpTemplates";

    static UserGlobalLibrary TemplateLibrary(bool create)
    {
        TiaPortal tia = Portal();
        foreach (GlobalLibrary g in tia.GlobalLibraries)
            if (g.Name == TemplateLibraryName && g is UserGlobalLibrary) return (UserGlobalLibrary)g;
        string file = Path.Combine(TemplateLibraryFolder, TemplateLibraryName, TemplateLibraryName + ".al21");
        if (File.Exists(file)) return (UserGlobalLibrary)tia.GlobalLibraries.Open(new FileInfo(file), OpenMode.ReadWrite);
        if (!create) throw new Exception("No template library yet (" + file + "). Run hmi_comfort_make_template once on a Comfort panel whose start screen is set.");
        Directory.CreateDirectory(TemplateLibraryFolder);
        return tia.GlobalLibraries.Create<UserGlobalLibrary>(new DirectoryInfo(TemplateLibraryFolder), TemplateLibraryName);
    }

    static HmiTarget ComfortTarget(Device d)
    {
        foreach (DeviceItem it in AllItems(d.DeviceItems))
        {
            var sc = it.GetService<SoftwareContainer>();
            if (sc != null && sc.Software is HmiTarget) return (HmiTarget)sc.Software;
        }
        return null;
    }

    static IEnumerable<DeviceItem> AllItems(DeviceItemComposition items)
    {
        foreach (DeviceItem it in items)
        {
            yield return it;
            foreach (DeviceItem c in AllItems(it.DeviceItems)) yield return c;
        }
    }

    static void TryDelete(object o, List<string> log, string what)
    {
        MethodInfo del = o.GetType().GetMethod("Delete", Type.EmptyTypes);
        if (del == null) { log.Add("cannot delete " + what); return; }
        try { del.Invoke(o, null); log.Add("removed " + what); }
        catch (Exception e) { log.Add("could not remove " + what + ": " + (e.InnerException ?? e).Message.Split('\n')[0]); }
    }

    public static string ComfortMakeTemplate(string sourceDevice, string startScreen, string templateName)
    {
        Project p = CurrentProject();
        startScreen = startScreen ?? "Main";
        Device src = p.Devices.FirstOrDefault(d => d.Name.Equals(sourceDevice, StringComparison.OrdinalIgnoreCase));
        if (src == null) throw new Exception("Device '" + sourceDevice + "' not found.");
        HmiTarget srcTarget = ComfortTarget(src);
        if (srcTarget == null) throw new Exception(sourceDevice + " is not a Comfort/Advanced panel.");
        if (srcTarget.ScreenFolder.Screens.Find(startScreen) == null)
            throw new Exception(sourceDevice + " has no screen '" + startScreen + "' (it must be its runtime start screen).");
        templateName = templateName ?? ("Comfort_" + src.DeviceItems.First().TypeIdentifier.Split(':').Last().Split('/')[0].Replace(" ", "_"));

        var log = new List<string>();
        var pmcs = p.ProjectLibrary.MasterCopyFolder.MasterCopies;
        MasterCopy tmp = pmcs.Create(src);
        Device clone = p.Devices.CreateFrom(tmp);
        try
        {
            clone.Name = "TiaMcpTplTmp";
            HmiTarget t = ComfortTarget(clone);
            // screens: keep only the start screen, emptied
            foreach (var s in t.ScreenFolder.Screens.ToList()) if (!s.Name.Equals(startScreen, StringComparison.OrdinalIgnoreCase)) TryDelete(s, log, "screen " + s.Name);
            string empty = "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V21\" /><Hmi.Screen.Screen ID=\"0\"><AttributeList><Name>" +
                           System.Security.SecurityElement.Escape(startScreen) + "</Name></AttributeList><ObjectList><Hmi.Screen.ScreenLayer ID=\"1\" CompositionName=\"Layers\"><AttributeList><Index>0</Index></AttributeList></Hmi.Screen.ScreenLayer></ObjectList></Hmi.Screen.Screen></Document>";
            string ep = TempFile("empty.xml"); File.WriteAllText(ep, empty, new UTF8Encoding(true));
            t.ScreenFolder.Screens.Import(new FileInfo(ep), ImportOptions.Override);
            log.Add("emptied screen " + startScreen);
            // tags: delete them (tables other than the default one are removed)
            foreach (var tt in t.TagFolder.TagTables.ToList())
            {
                foreach (var tag in tt.Tags.ToList()) TryDelete(tag, log, "tag " + tag.Name);
                if (!tt.Name.Equals("Default tag table", StringComparison.OrdinalIgnoreCase)) TryDelete(tt, log, "tag table " + tt.Name);
            }
            // PLC connections
            foreach (DeviceItem it in AllItems(clone.DeviceItems))
            {
                var cm = it.GetService<Siemens.Engineering.HW.Features.CommunicationManagement>();
                if (cm == null) continue;
                foreach (var c in cm.Connections.ToList()) TryDelete(c, log, "PLC connection");
            }
            foreach (var c in t.Connections.ToList()) TryDelete(c, log, "connection " + c.Name);

            UserGlobalLibrary lib = TemplateLibrary(true);
            MasterCopy old = lib.MasterCopyFolder.MasterCopies.Find(templateName);
            if (old != null) old.Delete();
            MasterCopy mc = lib.MasterCopyFolder.MasterCopies.Create(clone);
            mc.Name = templateName;
            lib.Save();
            return "Template '" + templateName + "' saved in " + Path.Combine(TemplateLibraryFolder, TemplateLibraryName) + " (start screen '" + startScreen + "'). " +
                   string.Join("; ", log) + ". Create panels with hmi_comfort_create template='" + templateName + "'.";
        }
        finally
        {
            try { clone.Delete(); } catch { }
            try { tmp.Delete(); } catch { }
        }
    }

    public static string ComfortCreate(string name, string templateName, string ip, string subnet, string plc)
    {
        Project p = CurrentProject();
        if (p.Devices.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new Exception("Device '" + name + "' already exists.");
        UserGlobalLibrary lib = TemplateLibrary(false);
        var all = lib.MasterCopyFolder.MasterCopies.ToList();
        MasterCopy mc = templateName != null ? lib.MasterCopyFolder.MasterCopies.Find(templateName) : (all.Count == 1 ? all[0] : null);
        if (mc == null) throw new Exception("Template not found. Templates: " + string.Join(", ", all.Select(m => m.Name)));
        Device d = p.Devices.CreateFrom(mc);
        string oldName = d.Name;
        d.Name = name;
        foreach (DeviceItem it in AllItems(d.DeviceItems))
            if (it.Name == oldName) { try { it.Name = name; } catch { } }
        var sb = new StringBuilder("Created " + name + " from template " + mc.Name + " (runtime start screen preset). ");
        if (ip != null) sb.Append(SetNetwork(name, ip, "255.255.255.0", subnet, null) + " ");
        if (plc != null) sb.Append(Hmi.ConnectPlc(name, plc) + " ");
        HmiTarget t = ComfortTarget(d);
        if (t != null) sb.Append("Screens: " + string.Join(", ", t.ScreenFolder.Screens.Select(s => s.Name)) + ". Build the start screen with hmi_comfort_build_screen (same name).");
        return sb.ToString();
    }
}
