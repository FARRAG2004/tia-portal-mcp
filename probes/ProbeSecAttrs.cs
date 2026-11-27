// Read-only probe: lists every CPU attribute (name, access, current value) whose name hints at
// security / protection / certificates / secure communication. Changes nothing.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Siemens.Engineering;
using Siemens.Engineering.HW;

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

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        using (TiaPortal tia = TiaPortal.GetProcesses()[0].Attach())
        {
            Device d = tia.Projects[0].Devices.First(x => x.Name == "PLC_1");
            DeviceItem cpu = d.DeviceItems.First(x => x.Name == "PLC_1");
            foreach (var info in cpu.GetAttributeInfos())
            {
                if (!Regex.IsMatch(info.Name, "Secur|Protect|Confident|Certif|Password|Secret|Legacy|Tls|Access|Pg|Hmi|Plc", RegexOptions.IgnoreCase)) continue;
                object v;
                try { v = cpu.GetAttribute(info.Name); } catch (Exception e) { v = "ERR " + e.Message.Split('\n')[0]; }
                string values = "";
                if (v != null && v.GetType().IsEnum) values = "  {" + string.Join(",", Enum.GetNames(v.GetType())) + "}";
                Console.WriteLine(info.Name + " [" + info.AccessMode + "] = " + v + values);
            }
        }
    }
}
