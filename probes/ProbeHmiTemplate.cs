// Probe: can a Comfort HMI device (with its start screen) be cloned through a master copy?
//   ProbeHmiTemplate test   -> master copy of HMI_Comfort into the project library, create HMI_TplTest from it, compile it
//   ProbeHmiTemplate clean  -> delete HMI_TplTest and the master copy
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Library.MasterCopies;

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
        try { Run(args[0]); return 0; }
        catch (Exception e) { for (Exception x = e; x != null; x = x.InnerException) Console.WriteLine("ERROR: " + x.Message.Replace("\n", " ")); return 1; }
    }

    static void Dump(CompilerResultMessage m, string ind)
    {
        Console.WriteLine(ind + "[" + m.State + "] " + m.Path + " " + m.Description);
        foreach (CompilerResultMessage c in m.Messages) Dump(c, ind + "  ");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run(string cmd)
    {
        using (TiaPortal tia = TiaPortal.GetProcesses()[0].Attach())
        {
            Project p = tia.Projects[0];
            var mcs = p.ProjectLibrary.MasterCopyFolder.MasterCopies;
            if (cmd == "test")
            {
                Device src = p.Devices.First(d => d.Name == "HMI_Comfort");
                MasterCopy mc = mcs.Find("HMI_Comfort") ?? mcs.Create(src);
                Console.WriteLine("master copy: " + mc.Name);
                Device copy = p.Devices.CreateFrom(mc);
                Console.WriteLine("created device: " + copy.Name);
                copy.Name = "HMI_TplTest";
                foreach (DeviceItem di in copy.DeviceItems)
                {
                    Console.WriteLine("  item " + di.Name);
                    var sc = di.GetService<SoftwareContainer>();
                    if (sc != null)
                    {
                        Console.WriteLine("  software " + sc.Software.Name + " (" + sc.Software.GetType().Name + ")");
                        var comp = di.GetService<ICompilable>();
                        if (comp != null) { var r = comp.Compile(); Console.WriteLine("  compile: " + r.State + " errors=" + r.ErrorCount); foreach (CompilerResultMessage m in r.Messages) Dump(m, "    "); }
                    }
                }
            }
            else if (cmd == "clean")
            {
                Device d = p.Devices.FirstOrDefault(x => x.Name == "HMI_TplTest");
                if (d != null) { d.Delete(); Console.WriteLine("deleted HMI_TplTest"); }
                MasterCopy mc = mcs.Find("HMI_Comfort");
                if (mc != null) { mc.Delete(); Console.WriteLine("deleted master copy"); }
            }
        }
    }
}
