// Read-only TIA Portal V21 Openness test: attaches to the running TIA,
// lists open projects, devices and PLC blocks. Changes nothing.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;

class Program
{
    const string ApiDir = @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";

    static int Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        try { return Run(); }
        catch (Exception e) { Console.WriteLine("ERROR: " + e); return 1; }
    }

    static Assembly Resolve(object sender, ResolveEventArgs args)
    {
        string file = Path.Combine(ApiDir, new AssemblyName(args.Name).Name + ".dll");
        return File.Exists(file) ? Assembly.LoadFrom(file) : null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Run()
    {
        var processes = TiaPortal.GetProcesses();
        Console.WriteLine("TIA processes found: " + processes.Count);
        if (processes.Count == 0) return 2;

        Console.WriteLine("Attaching... (approve the access dialog in TIA Portal)");
        using (TiaPortal tia = processes[0].Attach())
        {
            Console.WriteLine("Attached OK.");
            foreach (Project project in tia.Projects)
            {
                Console.WriteLine("Project: " + project.Name + "  |  " + project.Path);
                Console.WriteLine("Devices: " + project.Devices.Count);
                foreach (Device device in project.Devices)
                {
                    Console.WriteLine("  Device: " + device.Name + "  [" + device.TypeIdentifier + "]");
                    DumpItems(device.DeviceItems, "    ");
                }
            }
        }
        return 0;
    }

    static void DumpItems(DeviceItemComposition items, string indent)
    {
        foreach (DeviceItem item in items)
        {
            SoftwareContainer sc = item.GetService<SoftwareContainer>();
            PlcSoftware plc = sc != null ? sc.Software as PlcSoftware : null;
            if (plc != null)
            {
                Console.WriteLine(indent + "PLC software: " + plc.Name);
                DumpBlocks(plc.BlockGroup, indent + "  ");
            }
            DumpItems(item.DeviceItems, indent);
        }
    }

    static void DumpBlocks(PlcBlockGroup group, string indent)
    {
        foreach (PlcBlock block in group.Blocks)
            Console.WriteLine(indent + block.GetType().Name + " " + block.Name + " (#" + block.Number + ")");
        foreach (PlcBlockUserGroup sub in group.Groups)
        {
            Console.WriteLine(indent + "[" + sub.Name + "]");
            DumpBlocks(sub, indent + "  ");
        }
    }
}
