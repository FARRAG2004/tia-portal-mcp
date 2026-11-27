// Probe: list the attributes of a Comfort HMI tag (to find the PLC-tag link name for SimaticML import).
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
            Project p = tia.Projects[0];
            HmiTarget comfort = null;
            foreach (Device d in p.Devices)
            foreach (DeviceItem di in d.DeviceItems)
            {
                SoftwareContainer sc = di.GetService<SoftwareContainer>();
                if (sc != null && sc.Software is HmiTarget) comfort = (HmiTarget)sc.Software;
            }
            var table = comfort.TagFolder.TagTables.Find("Default tag table");
            foreach (var tag in table.Tags)
            {
                Console.WriteLine("TAG " + tag.Name + " (" + tag.GetType().FullName + ")");
                foreach (var p2 in tag.GetType().GetProperties().Where(x => x.GetIndexParameters().Length == 0))
                {
                    object v; try { v = p2.GetValue(tag, null); } catch (Exception e) { v = "ERR " + e.Message.Split('\n')[0]; }
                    Console.WriteLine("  prop " + p2.Name + " : " + p2.PropertyType.Name + (p2.CanWrite ? " {set}" : "") + " = " + v);
                }
                foreach (EngineeringAttributeInfo ai in ((IEngineeringObject)tag).GetAttributeInfos())
                {
                    object v; try { v = ((IEngineeringObject)tag).GetAttribute(ai.Name); } catch (Exception e) { v = "ERR " + e.Message.Split('\n')[0]; }
                    Console.WriteLine("  attr " + ai.Name + " [" + ai.AccessMode + "] = " + v);
                }
            }
        }
    }
}
