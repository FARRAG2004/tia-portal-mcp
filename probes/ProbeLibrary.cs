// Probe: project library + global libraries (master copies, types, versions) and the methods available.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.Library;
using Siemens.Engineering.Library.MasterCopies;
using Siemens.Engineering.Library.Types;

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

    static void Methods(object o)
    {
        Console.WriteLine("    methods of " + o.GetType().Name + ": " + string.Join(", ", o.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.DeclaringType == o.GetType() && !m.IsSpecialName)
            .Select(m => m.Name + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + ")").Distinct()));
    }

    static void DumpMc(MasterCopySystemFolder f) { DumpMcF(f, "  "); }
    static void DumpMcF(MasterCopyFolder f, string ind)
    {
        foreach (MasterCopy m in f.MasterCopies) Console.WriteLine(ind + "MC " + m.Name);
        foreach (MasterCopyUserFolder s in f.Folders) { Console.WriteLine(ind + "[" + s.Name + "]"); DumpMcF(s, ind + "  "); }
    }
    static void DumpTypes(LibraryTypeFolder f, string ind)
    {
        foreach (LibraryType t in f.Types)
            Console.WriteLine(ind + "TYPE " + t.Name + " (" + t.GetType().Name + ") versions: " + string.Join(", ", t.Versions.Select(v => v.VersionNumber + "/" + v.State)));
        foreach (LibraryTypeUserFolder s in f.Folders) { Console.WriteLine(ind + "[" + s.Name + "]"); DumpTypes(s, ind + "  "); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        using (TiaPortal tia = TiaPortal.GetProcesses()[0].Attach())
        {
            Project p = tia.Projects[0];
            ProjectLibrary pl = p.ProjectLibrary;
            Console.WriteLine("PROJECT LIBRARY");
            DumpMc(pl.MasterCopyFolder);
            DumpTypes(pl.TypeFolder, "  ");
            Methods(pl.MasterCopyFolder.MasterCopies);
            Methods(pl.TypeFolder.Types);
            Console.WriteLine("OPEN GLOBAL LIBRARIES: " + tia.GlobalLibraries.Count);
            foreach (GlobalLibrary g in tia.GlobalLibraries) Console.WriteLine("  " + g.Name + " | " + g.GetType().Name);
            Methods(tia.GlobalLibraries);
            Console.WriteLine("AVAILABLE GLOBAL LIBRARY INFOS:");
            foreach (GlobalLibraryInfo gi in tia.GlobalLibraries.GetGlobalLibraryInfos())
                Console.WriteLine("  " + gi.Name + " | " + gi.LibraryType + " | " + gi.Path + " | open=" + gi.IsOpen);

            // How do library objects get into the PLC?
            foreach (Siemens.Engineering.HW.Device d in p.Devices)
            foreach (Siemens.Engineering.HW.DeviceItem di in d.DeviceItems)
            {
                var sc = di.GetService<Siemens.Engineering.HW.Features.SoftwareContainer>();
                var plc = sc == null ? null : sc.Software as Siemens.Engineering.SW.PlcSoftware;
                if (plc == null) continue;
                Methods(plc.BlockGroup.Blocks);
                Methods(plc.BlockGroup.Groups);
                Methods(plc.TagTableGroup.TagTables);
                Methods(plc.TypeGroup.Types);
            }

            var info = tia.GlobalLibraries.GetGlobalLibraryInfos().First(g => g.Name == "Long Functions");
            UserGlobalLibrary dummy = null; if (dummy != null) { }
            GlobalLibrary lib = tia.GlobalLibraries.Open(info);
            Console.WriteLine("OPENED " + lib.Name + " (" + lib.GetType().Name + ")");
            DumpMc(lib.MasterCopyFolder);
            DumpTypes(lib.TypeFolder, "  ");
            Methods(lib);
        }
    }
}
