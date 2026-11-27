// Probe: Comfort screen SimaticML trial loop.
//   ProbeComfortScreen export <screen> <out.xml>      (ExportOptions.WithDefaults)
//   ProbeComfortScreen import <in.xml>                (ImportOptions.Override)
//   ProbeComfortScreen delete <screen>
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;

class Probe
{
    const string ApiDir = @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";

    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, a) =>
        {
            string f = Path.Combine(ApiDir, new AssemblyName(a.Name).Name + ".dll");
            return File.Exists(f) ? Assembly.LoadFrom(f) : null;
        };
        try { Run(args); return 0; }
        catch (Exception e)
        {
            Exception x = e; string msg = "";
            while (x != null) { msg += x.Message + " | "; x = x.InnerException; }
            Console.WriteLine("ERROR: " + msg); return 1;
        }
    }

    static void DumpAttrs(IEngineeringObject o, string ind)
    {
        Console.WriteLine(ind + "# " + o.GetAttribute("Name"));
        foreach (EngineeringAttributeInfo ai in o.GetAttributeInfos())
            if (ai.Name.IndexOf("Screen", StringComparison.OrdinalIgnoreCase) >= 0 || ai.Name.IndexOf("Start", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                object v; try { v = o.GetAttribute(ai.Name); } catch (Exception e) { v = "ERR " + e.Message.Split('\n')[0]; }
                Console.WriteLine(ind + "  attr " + ai.Name + " [" + ai.AccessMode + "] = " + v);
            }
    }

    // Reflection walk: properties, compositions (IEnumerable) and their items, plus public methods of compositions.
    static void Walk(object o, string ind, int depth)
    {
        if (o == null || depth > 7) return;
        Console.WriteLine(ind + "# " + o.GetType().FullName);
        foreach (var p in o.GetType().GetProperties())
        {
            if (p.Name == "Parent" || p.GetIndexParameters().Length > 0) continue;
            object v; try { v = p.GetValue(o, null); } catch (Exception e) { v = "ERR " + e.Message.Split('\n')[0]; }
            if (v is System.Collections.IEnumerable && !(v is string))
            {
                var ms = v.GetType().GetMethods().Where(m => m.DeclaringType == v.GetType() && (m.Name == "Create" || m.Name == "Find"))
                    .Select(m => m.Name + "(" + string.Join(",", m.GetParameters().Select(x => x.ParameterType.Name + " " + x.Name)) + ")");
                Console.WriteLine(ind + "  [" + p.Name + "] " + v.GetType().Name + "  " + string.Join("; ", ms));
                foreach (object item in (System.Collections.IEnumerable)v) Walk(item, ind + "    ", depth + 1);
            }
            else if (v != null && v.GetType().Namespace != null && v.GetType().Namespace.StartsWith("Siemens.Engineering.Hmi") && !v.GetType().IsEnum)
            {
                Console.WriteLine(ind + "  " + p.Name + " ->");
                Walk(v, ind + "    ", depth + 1);
            }
            else Console.WriteLine(ind + "  " + p.Name + " = " + v);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run(string[] args)
    {
        using (TiaPortal tia = TiaPortal.GetProcesses()[0].Attach())
        {
            Project p = tia.Projects[0];
            HmiTarget comfort = null;
            foreach (Device d in p.Devices)
            foreach (DeviceItem di in d.DeviceItems)
            {
                SoftwareContainer sc = di.GetService<SoftwareContainer>();
                if (sc != null && sc.Software is HmiTarget) comfort = (HmiTarget)sc.Software;
            }
            var screens = comfort.ScreenFolder.Screens;
            if (args[0] == "export")
            {
                var s = screens.Find(args[1]);
                if (File.Exists(args[2])) File.Delete(args[2]);
                s.Export(new FileInfo(args[2]), ExportOptions.WithDefaults);
                Console.WriteLine("exported " + args[2]);
            }
            else if (args[0] == "import")
            {
                screens.Import(new FileInfo(Path.GetFullPath(args[1])), ImportOptions.Override);
                Console.WriteLine("imported");
            }
            else if (args[0] == "devattrs")
            {
                foreach (Device d in p.Devices)
                {
                    if (d.Name != "HMI_Comfort") continue;
                    DumpAttrs(d, "");
                    foreach (DeviceItem di in d.DeviceItems) { DumpAttrs(di, "  "); foreach (DeviceItem s in di.DeviceItems) DumpAttrs(s, "    "); }
                }
            }
            else if (args[0] == "target")
            {
                foreach (var pr in comfort.GetType().GetProperties())
                {
                    object v; try { v = pr.GetValue(comfort, null); } catch (Exception e) { v = "ERR " + e.Message.Split('\n')[0]; }
                    Console.WriteLine(pr.Name + " : " + pr.PropertyType.Name + (pr.CanWrite ? " {set}" : "") + " = " + v);
                }
                foreach (EngineeringAttributeInfo ai in ((IEngineeringObject)comfort).GetAttributeInfos())
                    Console.WriteLine("attr " + ai.Name + " [" + ai.AccessMode + "]");
            }
            else if (args[0] == "walk")
            {
                Walk(screens.Find(args[1]), "", 0);
            }
            else if (args[0] == "delete")
            {
                var s = screens.Find(args[1]);
                if (s != null) { s.Delete(); Console.WriteLine("deleted"); } else Console.WriteLine("not found");
            }
        }
    }
}
