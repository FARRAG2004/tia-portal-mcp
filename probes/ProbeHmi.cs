// Probe: inspects HMI software objects (Unified + Comfort) in the open project.
// Creates one test connection "Probe_Conn" on the Unified HMI and deletes it again.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.HmiConnections;

class Probe
{
    const string ApiDir = @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";

    static int Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, a) =>
        {
            string f = Path.Combine(ApiDir, new AssemblyName(a.Name).Name + ".dll");
            return File.Exists(f) ? Assembly.LoadFrom(f) : null;
        };
        try { Run(); return 0; } catch (Exception e) { Console.WriteLine("ERROR: " + e); return 1; }
    }

    static void Members(Type t, string filter)
    {
        Console.WriteLine("  -- " + t.FullName + " : " + (t.BaseType != null ? t.BaseType.Name : ""));
        foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.Instance).OrderBy(x => x.Name))
        {
            if (m.Name.StartsWith("get_") || m.Name.StartsWith("set_") || m.DeclaringType == typeof(object)) continue;
            if (filter != null && !System.Text.RegularExpressions.Regex.IsMatch(m.Name, filter)) continue;
            var p = m as PropertyInfo; var mi = m as MethodInfo;
            if (p != null) Console.WriteLine("     P " + p.Name + " : " + p.PropertyType.Name + (p.CanWrite ? " {set}" : ""));
            else if (mi != null) Console.WriteLine("     M " + mi.Name + "(" + string.Join(", ", mi.GetParameters().Select(x => x.ParameterType.Name + " " + x.Name)) + ") : " + mi.ReturnType.Name);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        using (TiaPortal tia = TiaPortal.GetProcesses()[0].Attach())
        {
            Project p = tia.Projects[0];
            foreach (Device d in p.Devices)
            foreach (DeviceItem di in d.DeviceItems)
            {
                SoftwareContainer sc = di.GetService<SoftwareContainer>();
                if (sc == null) continue;
                object sw = sc.Software;
                Console.WriteLine(d.Name + "/" + di.Name + " -> " + sw.GetType().FullName);
                if (sw is HmiSoftware)
                {
                    var hmi = (HmiSoftware)sw;
                    Console.WriteLine("  Unified screens: " + string.Join(", ", hmi.Screens.Select(s => s.Name)) + " | tag tables: " + string.Join(", ", hmi.TagTables.Select(t => t.Name)));
                    HmiConnection c = hmi.Connections.Find("Probe_Conn") ?? hmi.Connections.Create("Probe_Conn");
                    try { c.CommunicationDriver = "SIMATIC S7 1500"; Console.WriteLine("  driver set OK"); }
                    catch (Exception e) { Console.WriteLine("  driver set failed: " + e.Message); }
                    Console.WriteLine("  Partner=" + c.Partner + " Station=" + c.Station + " Node=" + c.Node + " InitialAddress=" + c.InitialAddress);
                    foreach (var dpObj in c.DriverProperties)
                    {
                        var t = dpObj.GetType();
                        Console.WriteLine("    driver prop: " + string.Join(" | ", t.GetProperties().Where(x => x.Name != "Parent").Select(x => { try { return x.Name + "=" + x.GetValue(dpObj, null); } catch { return x.Name + "=?"; } })));
                    }
                    foreach (var msg in c.Validate()) Console.WriteLine("    validate: " + msg);
                    c.Delete();
                    Members(typeof(HmiConnection).Assembly.GetType("Siemens.Engineering.HmiUnified.UI.Dynamization.Tag.TagDynamization") ?? typeof(object), null);
                }
                else
                {
                    Members(sw.GetType(), null);
                }
            }
            // Unified dynamization / event types
            Assembly ua = typeof(HmiSoftware).Assembly;
            Type[] types;
            try { types = ua.GetExportedTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(x => x != null).ToArray(); }
            Console.WriteLine("Dynamization types: " + string.Join(", ", types.Where(t => t.Namespace != null && t.Namespace.Contains("Dynamization") && !t.IsAbstract && t.IsClass && !t.Name.Contains("Composition")).Select(t => t.FullName)));
            foreach (string n in new[] { "Siemens.Engineering.HmiUnified.UI.Events.HmiButtonEventHandlerComposition", "Siemens.Engineering.HmiUnified.UI.Events.HmiButtonEventType", "Siemens.Engineering.HmiUnified.UI.Events.IEventHandler", "Siemens.Engineering.HmiUnified.UI.Dynamization.DynamizationBaseComposition", "Siemens.Engineering.HmiUnified.UI.Base.HmiContentPart", "Siemens.Engineering.HmiUnified.UI.Widgets.HmiIOField", "Siemens.Engineering.HmiUnified.UI.Shapes.HmiCircle", "Siemens.Engineering.HmiUnified.UI.Widgets.HmiBar" })
            {
                Type t = types.FirstOrDefault(x => x.FullName == n);
                if (t == null) { Console.WriteLine("  !! " + n); continue; }
                if (t.IsEnum) Console.WriteLine("  " + n + ": " + string.Join(",", Enum.GetNames(t)));
                else Members(t, n.EndsWith("HmiIOField") || n.EndsWith("HmiCircle") || n.EndsWith("HmiBar") ? "Value|Process|Format|Output|Mode|Back|Min|Max|Radius|Center|Dynamiz|Event" : null);
            }
            Console.WriteLine("Event types: " + string.Join(", ", types.Where(t => t.Namespace != null && t.Namespace.EndsWith("Events") && t.Name.Contains("Button")).Select(t => t.Name)));
            Type ev = types.FirstOrDefault(t => t.Name == "EventHandler" && t.Namespace != null && t.Namespace.Contains("HmiUnified"));
            if (ev != null) Members(ev, null);
            Type scr = types.FirstOrDefault(t => t.Name == "Script" && t.Namespace != null && t.Namespace.Contains("HmiUnified"));
            if (scr != null) Members(scr, null);
        }
    }
}
