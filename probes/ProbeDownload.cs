// Read-only probe: lists the download modes / PG-PC interfaces / target interfaces TIA offers for PLC_1.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.Connection;
using Siemens.Engineering.Download;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;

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
            foreach (Device d in p.Devices)
            foreach (DeviceItem di in d.DeviceItems)
            {
                DownloadProvider dp = di.GetService<DownloadProvider>();
                if (dp == null) continue;
                Console.WriteLine("DownloadProvider on " + d.Name + "/" + di.Name + "  configured=" + dp.Configuration.IsConfigured);
                foreach (ConfigurationMode m in dp.Configuration.Modes)
                {
                    Console.WriteLine("  Mode: " + m.Name);
                    foreach (ConfigurationPcInterface pc in m.PcInterfaces)
                    {
                        Console.WriteLine("    PC interface: " + pc.Name + " #" + pc.Number);
                        foreach (ConfigurationTargetInterface t in pc.TargetInterfaces)
                            Console.WriteLine("      Target: " + t.Name);
                        foreach (ConfigurationAddress ad in pc.Addresses)
                            Console.WriteLine("      Address: " + ad.Name);
                    }
                }
            }
        }
    }
}
