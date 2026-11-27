// Libraries: project library + global libraries (master copies and types).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.Library;
using Siemens.Engineering.Library.MasterCopies;
using Siemens.Engineering.Library.Types;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

static partial class Tia
{
    // library: null/"" or "project" = project library; otherwise the name of an open or available global
    // library (system or user), or a path to a .al21/.as21 file (opened read-only if not open yet).
    static ILibrary GetLibrary(string library, bool writable)
    {
        if (string.IsNullOrEmpty(library) || library.Equals("project", StringComparison.OrdinalIgnoreCase))
            return CurrentProject().ProjectLibrary;
        TiaPortal tia = Portal();
        foreach (GlobalLibrary g in tia.GlobalLibraries)
            if (g.Name.Equals(library, StringComparison.OrdinalIgnoreCase) ||
                (File.Exists(library) && PathOf(g) != null && PathOf(g).Equals(Path.GetFullPath(library), StringComparison.OrdinalIgnoreCase)))
                return g;
        if (File.Exists(library))
            return tia.GlobalLibraries.Open(new FileInfo(library), writable ? OpenMode.ReadWrite : OpenMode.ReadOnly);
        foreach (GlobalLibraryInfo gi in tia.GlobalLibraries.GetGlobalLibraryInfos())
            if (gi.Name.Equals(library, StringComparison.OrdinalIgnoreCase))
                return tia.GlobalLibraries.Open(gi);
        throw new Exception("Library '" + library + "' not found. Use lib_list without arguments to see the available libraries, or pass a path to an .al21 file.");
    }

    static string PathOf(GlobalLibrary g)
    {
        try { var p = g.GetType().GetProperty("Path"); var v = p == null ? null : p.GetValue(g, null); return v == null ? null : ((FileInfo)v).FullName; }
        catch { return null; }
    }

    static string LibName(ILibrary lib)
    {
        var g = lib as GlobalLibrary;
        return g != null ? g.Name : "Project library";
    }

    static void ListMasterCopies(MasterCopyFolder f, string ind, StringBuilder sb)
    {
        if (f == null) return;
        foreach (MasterCopy m in f.MasterCopies) sb.AppendLine(ind + "MasterCopy: " + m.Name);
        foreach (MasterCopyUserFolder s in f.Folders) { sb.AppendLine(ind + "[" + s.Name + "]"); ListMasterCopies(s, ind + "  ", sb); }
    }

    static void ListTypes(LibraryTypeFolder f, string ind, StringBuilder sb)
    {
        if (f == null) return;
        foreach (LibraryType t in f.Types)
            sb.AppendLine(ind + "Type: " + t.Name + " (" + t.GetType().Name.Replace("LibraryType", "") + ") versions: " +
                          string.Join(", ", t.Versions.Select(v => v.VersionNumber + " " + v.State)));
        foreach (LibraryTypeUserFolder s in f.Folders) { sb.AppendLine(ind + "[" + s.Name + "]"); ListTypes(s, ind + "  ", sb); }
    }

    public static string LibList(string library)
    {
        var sb = new StringBuilder();
        ILibrary lib = GetLibrary(library, false);
        sb.AppendLine(LibName(lib) + ":");
        int len = sb.Length;
        ListMasterCopies(lib.MasterCopyFolder, "  ", sb);
        ListTypes(lib.TypeFolder, "  ", sb);
        if (sb.Length == len) sb.AppendLine("  (empty)");
        if (string.IsNullOrEmpty(library))
        {
            TiaPortal tia = Portal();
            sb.AppendLine("Global libraries (pass the name as library=...):");
            var open = new HashSet<string>(tia.GlobalLibraries.Select(g => g.Name), StringComparer.OrdinalIgnoreCase);
            foreach (GlobalLibrary g in tia.GlobalLibraries) sb.AppendLine("  " + g.Name + " | open" + (g is UserGlobalLibrary ? " | user" : " | system"));
            foreach (GlobalLibraryInfo gi in tia.GlobalLibraries.GetGlobalLibraryInfos())
                if (!open.Contains(gi.Name)) sb.AppendLine("  " + gi.Name + " | " + gi.LibraryType + " | " + gi.Path);
        }
        return sb.ToString();
    }

    static MasterCopy FindMasterCopy(MasterCopyFolder f, string name)
    {
        if (f == null) return null;
        MasterCopy m = f.MasterCopies.Find(name);
        if (m != null) return m;
        foreach (MasterCopyUserFolder s in f.Folders) { m = FindMasterCopy(s, name); if (m != null) return m; }
        return null;
    }

    static LibraryType FindType(LibraryTypeFolder f, string name)
    {
        if (f == null) return null;
        LibraryType t = f.Types.Find(name);
        if (t != null) return t;
        foreach (LibraryTypeUserFolder s in f.Folders) { t = FindType(s, name); if (t != null) return t; }
        return null;
    }

    static MasterCopyFolder MasterCopyTargetFolder(ILibrary lib, string folder)
    {
        MasterCopyFolder f = lib.MasterCopyFolder;
        if (string.IsNullOrEmpty(folder)) return f;
        foreach (string part in folder.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            MasterCopyUserFolder s = f.Folders.Find(part) ?? f.Folders.Create(part);
            f = s;
        }
        return f;
    }

    static void SaveIfUserLibrary(ILibrary lib)
    {
        var u = lib as UserGlobalLibrary;
        if (u != null) u.Save();
    }

    // kind: block | tag_table | plc_type | block_group
    public static string LibAddMasterCopy(string plcName, string kind, string name, string library, string folder)
    {
        PlcSoftware plc = FindPlc(plcName);
        IMasterCopySource src;
        switch ((kind ?? "block").ToLowerInvariant())
        {
            case "block":
                src = FindBlock(plc.BlockGroup, name) as IMasterCopySource;
                break;
            case "tag_table":
                src = FindTagTable(plc, name) as IMasterCopySource;
                break;
            case "plc_type":
                src = plc.TypeGroup.Types.Find(name) as IMasterCopySource;
                break;
            case "block_group":
                src = FindGroup(plc, name, false) as IMasterCopySource;
                break;
            default:
                throw new Exception("kind must be block, tag_table, plc_type or block_group.");
        }
        if (src == null) throw new Exception(kind + " '" + name + "' not found in " + plc.Name + ".");
        ILibrary lib = GetLibrary(library, true);
        if (lib is SystemGlobalLibrary) throw new Exception("System libraries are read-only. Use the project library or a user global library (lib_create_global).");
        MasterCopyFolder target = MasterCopyTargetFolder(lib, folder);
        MasterCopy mc = target.MasterCopies.Create(src);
        SaveIfUserLibrary(lib);
        return "Created master copy '" + mc.Name + "' in " + LibName(lib) + (string.IsNullOrEmpty(folder) ? "" : " / " + folder) + ". Not saved yet (project).";
    }

    // Brings a library item into the PLC: a master copy (block, block group, tag table or PLC type) or the latest
    // version of a block/UDT type. Optional block group for blocks.
    public static string LibUse(string plcName, string item, string library, string group, string version)
    {
        PlcSoftware plc = FindPlc(plcName);
        ILibrary lib = GetLibrary(library, false);

        LibraryType type = FindType(lib.TypeFolder, item);
        if (type != null)
        {
            LibraryTypeVersion v = version != null
                ? type.Versions.FirstOrDefault(x => x.VersionNumber.ToString() == version)
                : type.Versions.Where(x => x.State == LibraryTypeVersionState.Committed).OrderBy(x => x.VersionNumber).LastOrDefault();
            if (v == null) throw new Exception("Type '" + item + "' has no " + (version != null ? "version " + version : "released (committed) version") + ".");
            var cv = v as CodeBlockLibraryTypeVersion;
            if (cv != null)
            {
                PlcBlockGroup g = string.IsNullOrEmpty(group) ? (PlcBlockGroup)plc.BlockGroup : FindGroup(plc, group, true);
                PlcBlock b = g.Blocks.CreateFrom(cv);
                return "Created block " + b.Name + " from type " + item + " V" + v.VersionNumber + " (" + LibName(lib) + "). Not saved yet.";
            }
            var tv = v as PlcTypeLibraryTypeVersion;
            if (tv != null)
            {
                PlcType t = plc.TypeGroup.Types.CreateFrom(tv);
                return "Created PLC data type " + t.Name + " from type " + item + " V" + v.VersionNumber + " (" + LibName(lib) + "). Not saved yet.";
            }
            throw new Exception("Type '" + item + "' is a " + v.GetType().Name + "; only block and PLC data type types can be used here.");
        }

        MasterCopy mc = FindMasterCopy(lib.MasterCopyFolder, item);
        if (mc == null) throw new Exception("'" + item + "' is neither a type nor a master copy in " + LibName(lib) + ". Use lib_list.");
        PlcBlockGroup bg = string.IsNullOrEmpty(group) ? (PlcBlockGroup)plc.BlockGroup : FindGroup(plc, group, true);
        var errors = new List<string>();
        // A master copy only fits the composition matching its content; try them in turn.
        try { var b = bg.Blocks.CreateFrom(mc); return "Created block " + b.Name + " from master copy " + item + ". Not saved yet."; }
        catch (Exception e) { errors.Add("block: " + First(e)); }
        try { var t = plc.TagTableGroup.TagTables.CreateFrom(mc); return "Created tag table " + t.Name + " from master copy " + item + ". Not saved yet."; }
        catch (Exception e) { errors.Add("tag table: " + First(e)); }
        try { var t = plc.TypeGroup.Types.CreateFrom(mc); return "Created PLC data type " + t.Name + " from master copy " + item + ". Not saved yet."; }
        catch (Exception e) { errors.Add("plc type: " + First(e)); }
        try { var gg = bg.Groups.CreateFrom(mc); return "Created block group " + gg.Name + " from master copy " + item + ". Not saved yet."; }
        catch (Exception e) { errors.Add("block group: " + First(e)); }
        throw new Exception("Could not place master copy '" + item + "' into " + plc.Name + " (it may hold HMI or hardware objects): " + string.Join(" | ", errors));
    }

    static string First(Exception e)
    {
        while (e.InnerException != null) e = e.InnerException;
        return e.Message.Split('\n')[0].Trim();
    }

    // Copies a master copy from a global library into the project library.
    public static string LibCopyToProject(string library, string item, string folder)
    {
        ILibrary lib = GetLibrary(library, false);
        if (lib is ProjectLibrary) throw new Exception("Pass the global library to copy from.");
        MasterCopy mc = FindMasterCopy(lib.MasterCopyFolder, item);
        if (mc == null) throw new Exception("Master copy '" + item + "' not found in " + LibName(lib) + ".");
        ProjectLibrary pl = CurrentProject().ProjectLibrary;
        MasterCopy copy = MasterCopyTargetFolder(pl, folder).MasterCopies.CreateFrom(mc);
        return "Copied master copy " + copy.Name + " from " + LibName(lib) + " to the project library. Not saved yet.";
    }

    public static string LibCreateGlobal(string folder, string name)
    {
        if (string.IsNullOrEmpty(folder)) throw new Exception("folder is required, e.g. D:\\TIA Projects\\Libraries");
        Directory.CreateDirectory(folder);
        UserGlobalLibrary lib = Portal().GlobalLibraries.Create<UserGlobalLibrary>(new DirectoryInfo(folder), name);
        lib.Save();
        return "Created global library " + lib.Name + " in " + Path.Combine(folder, name) + " (open read/write). Add master copies with lib_add_master_copy library='" + lib.Name + "'.";
    }
}
