// Probe 2: Unified connection/driver + button event script; Comfort screen/tag XML export samples.
// Creates temporary objects (Probe_Conn, Probe screen) on HMI_Unified and deletes them again.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.HmiConnections;
using Siemens.Engineering.HmiUnified.UI.Screens;
using Siemens.Engineering.HmiUnified.UI.Widgets;

class Probe
{
    const string ApiDir = @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";
    static readonly string OutDir = Path.Combine(Path.GetTempPath(), "tia-probe");

    static int Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, a) =>
        {
            string f = Path.Combine(ApiDir, new AssemblyName(a.Name).Name + ".dll");
            return File.Exists(f) ? Assembly.LoadFrom(f) : null;
        };
        try { Run(); return 0; } catch (Exception e) { Console.WriteLine("ERROR: " + e); return 1; }
    }

    static void Dump(object o, string indent)
    {
        foreach (var p in o.GetType().GetProperties().Where(x => x.Name != "Parent" && x.GetIndexParameters().Length == 0))
        {
            object v; try { v = p.GetValue(o, null); } catch (Exception e) { v = "ERR " + e.Message.Split('\n')[0]; }
            Console.WriteLine(indent + p.Name + " : " + p.PropertyType.Name + (p.CanWrite ? " {set}" : "") + " = " + v);
        }
    }

    static void Try(string what, Action a)
    {
        try { a(); Console.WriteLine("  OK   " + what); }
        catch (Exception e) { Console.WriteLine("  FAIL " + what + ": " + string.Join(" ", e.Message.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        Directory.CreateDirectory(OutDir);
        using (TiaPortal tia = TiaPortal.GetProcesses()[0].Attach())
        {
            Project p = tia.Projects[0];
            HmiSoftware uni = null; HmiTarget comfort = null;
            foreach (Device d in p.Devices)
            foreach (DeviceItem di in d.DeviceItems)
            {
                SoftwareContainer sc = di.GetService<SoftwareContainer>();
                if (sc == null) continue;
                if (sc.Software is HmiSoftware) uni = (HmiSoftware)sc.Software;
                if (sc.Software is HmiTarget) comfort = (HmiTarget)sc.Software;
            }

            // Types in Base that look like integrated HMI connections
            Type[] baseTypes;
            try { baseTypes = typeof(Project).Assembly.GetExportedTypes(); } catch (ReflectionTypeLoadException e) { baseTypes = e.Types.Where(x => x != null).ToArray(); }
            Console.WriteLine("Base connection types: " + string.Join(", ", baseTypes.Where(t => t.Name.Contains("Connection") && !t.Namespace.Contains("Online") && !t.Namespace.Contains("Download") && !t.Namespace.EndsWith(".Connection")).Select(t => t.FullName)));

            Console.WriteLine("=== Unified connection");
            HmiConnection c = uni.Connections.Find("Probe_Conn") ?? uni.Connections.Create("Probe_Conn");
            Console.WriteLine("  default driver: '" + c.CommunicationDriver + "'");
            foreach (string drv in new[] { "SIMATIC S7 1200/1500", "SIMATIC S7 1500", "S7-1500", "SIMATIC S7 1200" })
                Try("driver = " + drv, () => c.CommunicationDriver = drv);
            Console.WriteLine("  driver now: '" + c.CommunicationDriver + "'");
            Try("InitialAddress", () => c.InitialAddress = "Version=16.0.0.0;CommunicationInterface=Industrial Ethernet;HostAccessPoint=S7ONLINE;HostAddress=192.168.10.30;PlcAddress=192.168.10.10;PlcExpansionSlot=1;PlcRack=0;PlcIsCyclicOperation=True;");
            Console.WriteLine("  InitialAddress now: " + c.InitialAddress);
            foreach (var m in c.Validate()) Console.WriteLine("  validate: " + m);
            c.Delete();

            Console.WriteLine("=== Unified screen + button event");
            HmiScreen s = uni.Screens.Find("Probe") ?? uni.Screens.Create("Probe");
            Console.WriteLine("  screen " + s.Width + "x" + s.Height);
            HmiButton b = s.ScreenItems.Create<HmiButton>("Btn_Probe");
            Type evType = b.EventHandlers.GetType().GetMethod("Create").GetParameters()[0].ParameterType;
            Console.WriteLine("  " + evType.FullName + ": " + string.Join(",", Enum.GetNames(evType)));
            object handler = b.EventHandlers.GetType().GetMethod("Create").Invoke(b.EventHandlers, new[] { Enum.Parse(evType, "Down") });
            Console.WriteLine("  handler type: " + handler.GetType().FullName);
            Dump(handler, "    ");
            object script = handler.GetType().GetProperty("Script").GetValue(handler, null);
            Console.WriteLine("  script type: " + script.GetType().FullName);
            Dump(script, "    ");
            Console.WriteLine("  text type: " + b.Text.GetType().FullName + " items: " + string.Join(",", b.Text.Items.Select(i => i.Language.Culture.Name)));
            HmiIOField io = s.ScreenItems.Create<HmiIOField>("IO_Probe");
            Try("io.ProcessValue dyn", () =>
            {
                var dyn = io.Dynamizations.Create<Siemens.Engineering.HmiUnified.UI.Dynamization.TagDynamization>("ProcessValue");
                Dump(dyn, "    ");
            });
            s.Delete();

            Console.WriteLine("=== Comfort");
            Console.WriteLine("  screens: " + string.Join(", ", comfort.ScreenFolder.Screens.Select(x => x.Name)));
            Console.WriteLine("  tag tables: " + string.Join(", ", comfort.TagFolder.TagTables.Select(x => x.Name)));
            Console.WriteLine("  connections: " + string.Join(", ", comfort.Connections.Select(x => x.Name)));
            Console.WriteLine("  ConnectionComposition methods: " + string.Join(", ", comfort.Connections.GetType().GetMethods().Select(m => m.Name).Distinct()));
            Console.WriteLine("  TagComposition methods: " + string.Join(", ", comfort.TagFolder.TagTables.First().Tags.GetType().GetMethods().Select(m => m.Name).Distinct()));
            Console.WriteLine("  ScreenComposition methods: " + string.Join(", ", comfort.ScreenFolder.Screens.GetType().GetMethods().Select(m => m.Name).Distinct()));
            var root = comfort.ScreenFolder.Screens.FirstOrDefault();
            if (root != null)
            {
                string f = Path.Combine(OutDir, "comfort_screen.xml");
                if (File.Exists(f)) File.Delete(f);
                Try("export screen", () => root.Export(new FileInfo(f), ExportOptions.WithDefaults));
                Console.WriteLine("  screen xml -> " + f);
            }
            var tt = comfort.TagFolder.TagTables.First();
            string tf = Path.Combine(OutDir, "comfort_tags.xml");
            if (File.Exists(tf)) File.Delete(tf);
            Try("export tag table", () => tt.Export(new FileInfo(tf), ExportOptions.WithDefaults));
        }
    }
}
