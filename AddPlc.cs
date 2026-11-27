// TIA Portal V21 Openness: adds an S7-1500 CPU 1511-1 PN named PLC_1 to the open project,
// generates FB_Motor + DB_Motor1 from an SCL source, and compiles the PLC software.
// Does NOT save the project — save it yourself in TIA if you want to keep the changes.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.ExternalSources;

class Program
{
    const string ApiDir = @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";
    const string DeviceName = "PLC_1";

    static readonly string[] CpuCandidates =
    {
        "OrderNumber:6ES7 511-1AL03-0AB0",
        "OrderNumber:6ES7 511-1AL03-0AB0/V4.0",
        "OrderNumber:6ES7 511-1AL03-0AB0/V3.1",
        "OrderNumber:6ES7 511-1AL03-0AB0/V3.0",
        "OrderNumber:6ES7 511-1AK02-0AB0/V2.9",
    };

    const string SclSource =
@"FUNCTION_BLOCK ""FB_Motor""
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
   VAR_INPUT
      Start : Bool;
      Stop : Bool;
   END_VAR
   VAR_OUTPUT
      Run : Bool;
   END_VAR
BEGIN
	// Start/stop latch with stop priority
	#Run := (#Start OR #Run) AND NOT #Stop;
END_FUNCTION_BLOCK

DATA_BLOCK ""DB_Motor1""
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
""FB_Motor""
BEGIN
END_DATA_BLOCK
";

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
        if (processes.Count == 0) { Console.WriteLine("TIA Portal is not running."); return 2; }

        using (TiaPortal tia = processes[0].Attach())
        {
            Project project = tia.Projects[0];
            Console.WriteLine("Project: " + project.Name);

            Device device = project.Devices.Find(DeviceName);
            if (device != null)
            {
                Console.WriteLine(DeviceName + " already exists, reusing it.");
            }
            else
            {
                foreach (string typeId in CpuCandidates)
                {
                    try
                    {
                        device = project.Devices.CreateWithItem(typeId, DeviceName, DeviceName);
                        Console.WriteLine("Created " + DeviceName + " with " + typeId);
                        break;
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine("  " + typeId + " failed: " + e.Message);
                    }
                }
                if (device == null) { Console.WriteLine("Could not create the CPU."); return 3; }
            }

            PlcSoftware plc = FindPlc(device.DeviceItems);
            if (plc == null) { Console.WriteLine("No PLC software found on the device."); return 4; }
            Console.WriteLine("PLC software: " + plc.Name);

            if (plc.BlockGroup.Blocks.Find("FB_Motor") == null)
            {
                string sclPath = Path.Combine(Path.GetTempPath(), "Motor_Demo.scl");
                File.WriteAllText(sclPath, SclSource);
                PlcExternalSourceComposition sources = plc.ExternalSourceGroup.ExternalSources;
                PlcExternalSource existing = sources.Find("Motor_Demo.scl");
                if (existing != null) existing.Delete();
                PlcExternalSource src = sources.CreateFromFile("Motor_Demo.scl", sclPath);
                src.GenerateBlocksFromSource();
                Console.WriteLine("Generated FB_Motor and DB_Motor1 from SCL source.");
            }
            else
            {
                Console.WriteLine("FB_Motor already exists, skipping block generation.");
            }

            Console.WriteLine("Compiling...");
            CompilerResult result = plc.GetService<ICompilable>().Compile();
            Console.WriteLine("Compile: " + result.State + "  errors=" + result.ErrorCount + "  warnings=" + result.WarningCount);
            PrintMessages(result.Messages, "  ");
        }
        return 0;
    }

    static PlcSoftware FindPlc(DeviceItemComposition items)
    {
        foreach (DeviceItem item in items)
        {
            SoftwareContainer sc = item.GetService<SoftwareContainer>();
            if (sc != null && sc.Software is PlcSoftware) return (PlcSoftware)sc.Software;
            PlcSoftware nested = FindPlc(item.DeviceItems);
            if (nested != null) return nested;
        }
        return null;
    }

    static void PrintMessages(CompilerResultMessageComposition messages, string indent)
    {
        foreach (CompilerResultMessage m in messages)
        {
            if (m.State != CompilerResultState.Success || !string.IsNullOrEmpty(m.Description))
                Console.WriteLine(indent + "[" + m.State + "] " + m.Path + " " + m.Description);
            PrintMessages(m.Messages, indent + "  ");
        }
    }
}
