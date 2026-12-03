// TIA Openness operations used by the MCP tools in TiaMcp.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.Connection;
using Siemens.Engineering.Download;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.HW.HardwareCatalog;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

static partial class Tia
{
    static TiaPortal _portal;
    static int _pid;

    // ---------- connection ----------

    static TiaPortal Portal()
    {
        var procs = TiaPortal.GetProcesses();
        if (_portal != null)
        {
            // After a TIA crash/restart the cached attachment points at a dead process: re-attach.
            if (procs.Any(p => p.Id == _pid)) return _portal;
            Detach();
        }
        if (procs.Count == 0) throw new Exception("TIA Portal is not running. Open TIA Portal V21 first.");
        _portal = procs[0].Attach();
        _pid = procs[0].Id;
        return _portal;
    }

    public static void Detach()
    {
        try { if (_portal != null) _portal.Dispose(); } catch { }
        _portal = null;
        _pid = 0;
    }

    static Project CurrentProject()
    {
        TiaPortal p = Portal();
        if (p.Projects.Count == 0) throw new Exception("No project is open in TIA Portal. Use tia_open_project or open one in TIA.");
        return p.Projects[0];
    }

    public static string Status()
    {
        var sb = new StringBuilder();
        var procs = TiaPortal.GetProcesses();
        sb.AppendLine("TIA Portal processes: " + procs.Count);
        foreach (TiaPortalProcess pr in procs)
        {
            string path = pr.ProjectPath != null ? pr.ProjectPath.FullName : "(no project)";
            sb.AppendLine("  PID " + pr.Id + " | " + pr.Mode + " | " + path + (pr.Id == _pid && _portal != null ? "  <- attached" : ""));
        }
        if (procs.Count == 0) return sb.ToString();

        TiaPortal portal = Portal();
        if (portal.Projects.Count == 0) { sb.AppendLine("Attached, but no project is open."); return sb.ToString(); }
        Project project = portal.Projects[0];
        sb.AppendLine("Project: " + project.Name + " | " + project.Path.FullName);
        var devices = AllDevices(project);
        sb.AppendLine("Devices: " + devices.Count);
        foreach (Device d in devices) sb.AppendLine("  " + d.Name + " [" + d.TypeIdentifier + "]");
        return sb.ToString();
    }

    public static string Attach(int? pid)
    {
        Detach();
        var procs = TiaPortal.GetProcesses();
        TiaPortalProcess target = pid.HasValue ? procs.FirstOrDefault(p => p.Id == pid.Value) : procs.FirstOrDefault();
        if (target == null) throw new Exception(pid.HasValue ? "No TIA Portal process with PID " + pid : "TIA Portal is not running.");
        _portal = target.Attach();
        _pid = target.Id;
        return "Attached to TIA Portal PID " + _pid + ". Projects open: " + _portal.Projects.Count;
    }

    public static string OpenProject(string path)
    {
        if (!File.Exists(path)) throw new Exception("File not found: " + path);
        Project p = Portal().Projects.Open(new FileInfo(path));
        return "Opened project " + p.Name + " (" + p.Path.FullName + ")";
    }

    // ---------- backup ----------

    static bool _autoBackupDone;

    static string DefaultBackupFolder(Project p)
    {
        return Path.Combine(p.Path.Directory.Parent.FullName, "Backups");
    }

    public static string ArchiveProject(string folder, string name)
    {
        Project p = CurrentProject();
        folder = folder ?? DefaultBackupFolder(p);
        Directory.CreateDirectory(folder);
        name = name ?? (p.Name + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        if (!name.EndsWith(".zap21", StringComparison.OrdinalIgnoreCase)) name += ".zap21";
        bool unsaved = false;
        try { unsaved = (bool)p.GetAttribute("IsModified"); } catch { }
        p.Archive(new DirectoryInfo(folder), name, ProjectArchivationMode.DiscardRestorableDataAndCompressed);
        var file = new FileInfo(Path.Combine(folder, name));
        return "Archived to " + file.FullName + (file.Exists ? " (" + (file.Length / 1024) + " KB)" : "") +
               (unsaved ? ". Note: the project had unsaved changes; the archive holds the last saved state." : ".");
    }

    // Called once per server session before the first tool that changes the project.
    public static string AutoBackupOnce()
    {
        if (_autoBackupDone) return null;
        _autoBackupDone = true;
        try { return "Safety backup: " + ArchiveProject(null, null); }
        catch (Exception e) { return "Safety backup FAILED (continuing): " + Tools.Describe(e); }
    }

    public static string RetrieveProject(string archive, string targetFolder)
    {
        if (!File.Exists(archive)) throw new Exception("Archive not found: " + archive);
        if (Directory.Exists(targetFolder) && Directory.EnumerateFileSystemEntries(targetFolder).Any())
            throw new Exception("Target folder is not empty: " + targetFolder);
        TiaPortal portal = Portal();
        if (portal.Projects.Count > 0) throw new Exception("Close the open project in TIA first (one project at a time).");
        Project p = portal.Projects.Retrieve(new FileInfo(archive), new DirectoryInfo(targetFolder));
        return "Retrieved " + p.Name + " to " + p.Path.FullName + " and opened it.";
    }

    public static string SaveProjectAs(string folder)
    {
        Project p = CurrentProject();
        var target = new DirectoryInfo(folder);
        if (!target.Parent.Exists) throw new Exception("Parent folder does not exist: " + target.Parent.FullName);
        if (target.Exists && target.EnumerateFileSystemInfos().Any()) throw new Exception("Target folder is not empty: " + target.FullName);
        MethodInfo saveAs = p.GetType().GetMethod("SaveAs", new[] { typeof(DirectoryInfo) });
        if (saveAs == null) throw new Exception("Project.SaveAs is not available in this Openness version.");
        saveAs.Invoke(p, new object[] { target });
        Project now = CurrentProject();
        return "Saved as " + now.Path.FullName + " (TIA now works on this copy; the old project files are unchanged).";
    }

    public static string SaveProject()
    {
        Project p = CurrentProject();
        try { p.Save(); }
        catch (Exception e)
        {
            if (e.Message.IndexOf("online mode", StringComparison.OrdinalIgnoreCase) < 0) throw;
            string off = GoOfflineAll();
            p.Save();
            return "Saved project " + p.Name + " (went offline first: " + off + ")";
        }
        return "Saved project " + p.Name;
    }

    // Save/compile are refused while TIA is online: take every online device offline.
    public static string GoOfflineAll()
    {
        var done = new List<string>();
        foreach (Device d in Devices())
            foreach (DeviceItem it in d.DeviceItems)
            {
                var op = it.GetService<Siemens.Engineering.Online.OnlineProvider>();
                if (op != null && op.State != Siemens.Engineering.Online.OnlineState.Offline) { op.GoOffline(); done.Add(d.Name); }
            }
        return done.Count == 0 ? "nothing was online" : string.Join(", ", done);
    }

    // ---------- project structure ----------

    static List<Device> AllDevices(Project project)
    {
        var list = new List<Device>();
        list.AddRange(project.Devices);
        list.AddRange(project.UngroupedDevicesGroup.Devices);
        AddGroupDevices(project.DeviceGroups, list);
        return list;
    }

    static void AddGroupDevices(DeviceUserGroupComposition groups, List<Device> list)
    {
        foreach (DeviceUserGroup g in groups)
        {
            list.AddRange(g.Devices);
            AddGroupDevices(g.Groups, list);
        }
    }

    static void CollectPlcs(DeviceItemComposition items, Device device, List<KeyValuePair<Device, PlcSoftware>> found)
    {
        foreach (DeviceItem item in items)
        {
            SoftwareContainer sc = item.GetService<SoftwareContainer>();
            PlcSoftware plc = sc != null ? sc.Software as PlcSoftware : null;
            if (plc != null) found.Add(new KeyValuePair<Device, PlcSoftware>(device, plc));
            CollectPlcs(item.DeviceItems, device, found);
        }
    }

    static List<KeyValuePair<Device, PlcSoftware>> AllPlcs(Project project)
    {
        var found = new List<KeyValuePair<Device, PlcSoftware>>();
        foreach (Device d in AllDevices(project)) CollectPlcs(d.DeviceItems, d, found);
        return found;
    }

    static PlcSoftware FindPlc(string name)
    {
        var plcs = AllPlcs(CurrentProject());
        if (plcs.Count == 0) throw new Exception("The project has no PLC. Add one with tia_add_device.");
        if (name == null)
        {
            if (plcs.Count == 1) return plcs[0].Value;
            throw new Exception("Several PLCs in the project, pass plc: " + string.Join(", ", plcs.Select(p => p.Value.Name)));
        }
        foreach (var p in plcs)
            if (string.Equals(p.Value.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Key.Name, name, StringComparison.OrdinalIgnoreCase))
                return p.Value;
        throw new Exception("PLC '" + name + "' not found. PLCs: " + string.Join(", ", plcs.Select(p => p.Value.Name)));
    }

    public static string ProjectTree()
    {
        Project project = CurrentProject();
        var sb = new StringBuilder();
        sb.AppendLine("Project: " + project.Name + " | " + project.Path.FullName);
        foreach (Device d in AllDevices(project))
        {
            sb.AppendLine("Device: " + d.Name + " [" + d.TypeIdentifier + "]");
            foreach (DeviceItem item in d.DeviceItems)
                if (!string.IsNullOrEmpty(item.TypeIdentifier))
                    sb.AppendLine("  Item: " + item.Name + " [" + item.TypeIdentifier + "]");
            var plcs = new List<KeyValuePair<Device, PlcSoftware>>();
            CollectPlcs(d.DeviceItems, d, plcs);
            foreach (var kv in plcs)
            {
                PlcSoftware plc = kv.Value;
                sb.AppendLine("  PLC software: " + plc.Name);
                sb.AppendLine("    Program blocks:");
                DumpBlocks(plc.BlockGroup, "      ", sb);
                sb.AppendLine("    PLC data types:");
                DumpTypes(plc.TypeGroup, "      ", sb);
                sb.AppendLine("    Tag tables:");
                foreach (PlcTagTable t in AllTagTables(plc))
                    sb.AppendLine("      " + t.Name + " (" + t.Tags.Count + " tags)");
            }
        }
        return sb.ToString();
    }

    static void DumpBlocks(PlcBlockGroup group, string indent, StringBuilder sb)
    {
        foreach (PlcBlock b in group.Blocks)
            sb.AppendLine(indent + BlockKind(b) + " " + b.Name + " (#" + b.Number + ", " + b.ProgrammingLanguage + ")");
        foreach (PlcBlockUserGroup g in group.Groups)
        {
            sb.AppendLine(indent + "[" + g.Name + "]");
            DumpBlocks(g, indent + "  ", sb);
        }
    }

    static void DumpTypes(PlcTypeGroup group, string indent, StringBuilder sb)
    {
        foreach (PlcType t in group.Types) sb.AppendLine(indent + t.Name);
        foreach (PlcTypeUserGroup g in group.Groups)
        {
            sb.AppendLine(indent + "[" + g.Name + "]");
            DumpTypes(g, indent + "  ", sb);
        }
    }

    static string BlockKind(PlcBlock b)
    {
        return b.GetType().Name;
    }

    static PlcBlock FindBlock(PlcBlockGroup group, string name)
    {
        PlcBlock b = group.Blocks.Find(name);
        if (b != null) return b;
        foreach (PlcBlockUserGroup g in group.Groups)
        {
            b = FindBlock(g, name);
            if (b != null) return b;
        }
        return null;
    }

    // ---------- devices ----------

    static string NormalizeTypeId(string t)
    {
        t = t.Trim();
        return t.Contains(":") ? t : "OrderNumber:" + t;
    }

    public static string AddDevice(string typeId, string name, string deviceName)
    {
        Project project = CurrentProject();
        Device d = project.Devices.CreateWithItem(NormalizeTypeId(typeId), name, deviceName ?? name);
        var plcs = new List<KeyValuePair<Device, PlcSoftware>>();
        CollectPlcs(d.DeviceItems, d, plcs);
        return "Created device " + d.Name + " [" + d.TypeIdentifier + "]" +
               (plcs.Count > 0 ? ", PLC software: " + plcs[0].Value.Name : "") +
               ". Not saved yet.";
    }

    // ---------- blocks ----------

    static string TempFile(string fileName)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tia-mcp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, fileName);
    }

    public static string ImportScl(string plcName, string sourceName, string scl, string group)
    {
        PlcSoftware plc = FindPlc(plcName);
        var before = new HashSet<string>(AllBlocks(plc.BlockGroup).Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
        if (Path.GetExtension(sourceName) == "") sourceName += ".scl";
        string path = TempFile(Path.GetFileName(sourceName));
        File.WriteAllText(path, scl, new UTF8Encoding(true));

        PlcExternalSourceComposition sources = plc.ExternalSourceGroup.ExternalSources;
        PlcExternalSource old = sources.Find(sourceName);
        if (old != null) old.Delete();
        PlcExternalSource src = sources.CreateFromFile(sourceName, path);
        src.GenerateBlocksFromSource();

        var sb = new StringBuilder();
        sb.AppendLine("Generated blocks from " + sourceName + " in " + plc.Name + ". Not saved yet.");
        if (!string.IsNullOrEmpty(group))
        {
            var created = AllBlocks(plc.BlockGroup).Where(b => !before.Contains(b.Name)).Select(b => b.Name).ToList();
            foreach (string n in created)
            {
                try { sb.AppendLine(MoveBlock(plc.Name, n, group)); }
                catch (Exception e) { sb.AppendLine("WARNING: " + n + " was created but not moved to '" + group + "': " + Tools.Describe(e)); }
            }
        }
        sb.AppendLine("Program blocks now:");
        DumpBlocks(plc.BlockGroup, "  ", sb);
        return sb.ToString();
    }

    public static string ExportBlock(string plcName, string blockName, string format)
    {
        PlcSoftware plc = FindPlc(plcName);
        PlcBlock block = FindBlock(plc.BlockGroup, blockName);
        if (block == null) throw new Exception("Block '" + blockName + "' not found in " + plc.Name);

        string ext = null;
        if (block is DataBlock) ext = ".db";
        else if (block.ProgrammingLanguage == ProgrammingLanguage.SCL) ext = ".scl";
        else if (block.ProgrammingLanguage == ProgrammingLanguage.STL) ext = ".awl";

        format = format.ToLowerInvariant();
        bool asSource = format == "source" || (format == "auto" && ext != null);
        if (asSource && ext == null)
            throw new Exception("Block " + blockName + " is " + block.ProgrammingLanguage + "; source export only works for SCL/STL/DB. Use format 'xml'.");

        string path = TempFile(block.Name + (asSource ? ext : ".xml"));
        if (asSource)
            plc.ExternalSourceGroup.GenerateSource(new[] { block }, new FileInfo(path), GenerateOptions.None);
        else
            block.Export(new FileInfo(path), ExportOptions.WithDefaults);
        string text = File.ReadAllText(path);
        try { Directory.Delete(Path.GetDirectoryName(path), true); } catch { }
        return text;
    }

    public static string ImportBlockXml(string plcName, string xml)
    {
        PlcSoftware plc = FindPlc(plcName);
        string path = TempFile("import.xml");
        File.WriteAllText(path, xml, new UTF8Encoding(true));
        var imported = plc.BlockGroup.Blocks.Import(new FileInfo(path), ImportOptions.Override);
        try { Directory.Delete(Path.GetDirectoryName(path), true); } catch { }
        return "Imported into " + plc.Name + ": " + string.Join(", ", imported.Select(b => b.Name)) + ". Not saved yet.";
    }

    // ---------- compile ----------

    public static string ProjectAttribute(string filter, string name, string value)
    {
        Project p = CurrentProject();
        if (name == null)
        {
            var sb = new StringBuilder();
            foreach (var info in p.GetAttributeInfos())
            {
                if (filter != null && info.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                object v;
                try { v = p.GetAttribute(info.Name); } catch { continue; }
                sb.AppendLine(info.Name + " [" + info.AccessMode + "] = " + v);
            }
            return sb.Length == 0 ? "No matching project attributes." : sb.ToString();
        }
        if (value == null) return name + " = " + p.GetAttribute(name);
        object current = p.GetAttribute(name);
        object typed = value;
        if (current != null && current.GetType().IsEnum) typed = Enum.Parse(current.GetType(), value, true);
        else if (current is bool) typed = bool.Parse(value);
        else if (current is int) typed = int.Parse(value);
        p.SetAttribute(name, typed);
        return "Project " + name + ": " + current + " -> " + p.GetAttribute(name) + ". Not saved yet.";
    }

    public static string CpuAttribute(string plcName, string name, string value)
    {
        var pair = PlcPair(plcName);
        DeviceItem cpu = CpuItem(pair.Key);
        if (name == null)
        {
            var sb = new StringBuilder();
            foreach (var info in cpu.GetAttributeInfos())
            {
                object v;
                try { v = cpu.GetAttribute(info.Name); } catch { continue; }
                sb.AppendLine(info.Name + " [" + info.AccessMode + "] = " + v + (v != null && v.GetType().IsEnum ? "  {" + string.Join(",", Enum.GetNames(v.GetType())) + "}" : ""));
            }
            return sb.ToString();
        }
        if (value == null) return name + " = " + cpu.GetAttribute(name);
        object current = cpu.GetAttribute(name);
        object typed = value;
        if (current != null && current.GetType().IsEnum) typed = Enum.Parse(current.GetType(), value, true);
        else if (current is bool) typed = bool.Parse(value);
        else if (current is int) typed = int.Parse(value);
        cpu.SetAttribute(name, typed);
        return name + ": " + current + " -> " + cpu.GetAttribute(name) + ". Not saved yet.";
    }

    public static string ChangeCpuType(string plcName, string typeId)
    {
        var pair = PlcPair(plcName);
        DeviceItem cpu = CpuItem(pair.Key);
        string before = cpu.TypeIdentifier;
        cpu.ChangeType(NormalizeTypeId(typeId));
        DeviceItem after = CpuItem(pair.Key);
        return pair.Key.Name + ": " + before + " -> " + after.TypeIdentifier + ". Not saved yet. Compile with hardware=true before downloading.";
    }

    public static string CompileHardware(string plcName)
    {
        var pair = PlcPair(plcName);
        DeviceItem cpu = CpuItem(pair.Key);
        ICompilable c = cpu.GetService<ICompilable>();
        if (c == null) throw new Exception("Hardware compile not available for " + pair.Key.Name);
        CompilerResult r = c.Compile();
        var sb = new StringBuilder();
        sb.AppendLine(pair.Key.Name + " (hardware + software): " + r.State + " (errors=" + r.ErrorCount + ", warnings=" + r.WarningCount + ")");
        DumpCompilerMessages(r.Messages, "  ", sb, 200);
        return sb.ToString();
    }

    public static string Compile(string plcName)
    {
        GoOfflineAll();   // compiling is refused in online mode
        var targets = new List<PlcSoftware>();
        if (plcName != null) targets.Add(FindPlc(plcName));
        else targets.AddRange(AllPlcs(CurrentProject()).Select(kv => kv.Value));
        if (targets.Count == 0) throw new Exception("No PLC in the project.");

        var sb = new StringBuilder();
        foreach (PlcSoftware plc in targets)
        {
            CompilerResult r = plc.GetService<ICompilable>().Compile();
            sb.AppendLine(plc.Name + ": " + r.State + " (errors=" + r.ErrorCount + ", warnings=" + r.WarningCount + ")");
            DumpMessages(r.Messages, "  ", sb);
        }
        return sb.ToString();
    }

    static void DumpMessages(CompilerResultMessageComposition messages, string indent, StringBuilder sb)
    {
        foreach (CompilerResultMessage m in messages)
        {
            string text = ((m.Path ?? "") + " " + (m.Description ?? "")).Trim();
            if (text.Length > 0) sb.AppendLine(indent + "[" + m.State + "] " + text);
            DumpMessages(m.Messages, indent + "  ", sb);
        }
    }

    // ---------- block groups / move / delete / rename ----------

    static List<PlcBlock> AllBlocks(PlcBlockGroup group)
    {
        var list = new List<PlcBlock>(group.Blocks);
        foreach (PlcBlockUserGroup g in group.Groups) list.AddRange(AllBlocks(g));
        return list;
    }

    static PlcBlockGroup GroupContaining(PlcBlockGroup group, string blockName)
    {
        if (group.Blocks.Find(blockName) != null) return group;
        foreach (PlcBlockUserGroup g in group.Groups)
        {
            PlcBlockGroup r = GroupContaining(g, blockName);
            if (r != null) return r;
        }
        return null;
    }

    static PlcBlockGroup FindGroup(PlcSoftware plc, string path, bool create)
    {
        PlcBlockGroup g = plc.BlockGroup;
        if (string.IsNullOrEmpty(path)) return g;
        foreach (string raw in path.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string part = raw.Trim();
            PlcBlockUserGroup next = g.Groups.Find(part);
            if (next == null)
            {
                if (!create) throw new Exception("Block group '" + path + "' not found.");
                next = g.Groups.Create(part);
            }
            g = next;
        }
        return g;
    }

    public static string CreateBlockGroup(string plcName, string path)
    {
        PlcSoftware plc = FindPlc(plcName);
        FindGroup(plc, path, true);
        return "Block group '" + path + "' exists in " + plc.Name + ". Not saved yet.";
    }

    public static string MoveBlock(string plcName, string blockName, string groupPath)
    {
        PlcSoftware plc = FindPlc(plcName);
        PlcBlock block = FindBlock(plc.BlockGroup, blockName);
        if (block == null) throw new Exception("Block '" + blockName + "' not found in " + plc.Name);
        if (!block.IsConsistent)
        {
            // Inconsistent blocks cannot be exported, so compile first. Compile the whole PLC software:
            // a block-level compile can pop a modal "cannot be compiled" dialog in TIA that blocks Openness.
            plc.GetService<ICompilable>().Compile();
            block = FindBlock(plc.BlockGroup, blockName);
            if (block == null || !block.IsConsistent)
                throw new Exception(blockName + " has compile errors and cannot be moved. Fix them first (see tia_compile).");
        }
        PlcBlockGroup source = GroupContaining(plc.BlockGroup, block.Name);
        PlcBlockGroup target = FindGroup(plc, groupPath, true);
        if (source == target) return block.Name + " is already in '" + groupPath + "'.";

        // Openness has no move: export -> delete -> import into the target group (restore on failure).
        string path = TempFile(block.Name + ".xml");
        block.Export(new FileInfo(path), ExportOptions.WithDefaults);
        string name = block.Name;
        block.Delete();
        try
        {
            target.Blocks.Import(new FileInfo(path), ImportOptions.Override);
        }
        catch (Exception e)
        {
            try { source.Blocks.Import(new FileInfo(path), ImportOptions.Override); } catch { }
            throw new Exception("Move failed, block restored to its original group: " + Tools.Describe(e));
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(path), true); } catch { }
        }
        return "Moved " + name + " to '" + (string.IsNullOrEmpty(groupPath) ? "(root)" : groupPath) + "'. Not saved yet.";
    }

    static PlcTag FindTag(PlcSoftware plc, string name, string table)
    {
        foreach (PlcTagTable t in AllTagTables(plc))
        {
            if (table != null && !string.Equals(t.Name, table, StringComparison.OrdinalIgnoreCase)) continue;
            PlcTag tag = t.Tags.Find(name);
            if (tag != null) return tag;
        }
        throw new Exception("Tag '" + name + "' not found" + (table != null ? " in table " + table : "") + ".");
    }

    static PlcTagTable FindTagTable(PlcSoftware plc, string name)
    {
        PlcTagTable t = AllTagTables(plc).FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (t == null) throw new Exception("Tag table '" + name + "' not found.");
        return t;
    }

    static DeviceItem FindModule(Device d, int slot)
    {
        foreach (DeviceItem rack in d.DeviceItems)
            foreach (DeviceItem m in rack.DeviceItems)
                if (m.PositionNumber == slot && !m.IsBuiltIn) return m;
        throw new Exception("No module in slot " + slot + " of " + d.Name + ".");
    }

    public static string Delete(string kind, string name, string plcName, string table, int? slot)
    {
        switch ((kind ?? "").ToLowerInvariant())
        {
            case "block":
            {
                PlcSoftware plc = FindPlc(plcName);
                PlcBlock b = FindBlock(plc.BlockGroup, name);
                if (b == null) throw new Exception("Block '" + name + "' not found in " + plc.Name);
                b.Delete();
                return "Deleted block " + name + ". Not saved yet.";
            }
            case "block_group":
            {
                PlcSoftware plc = FindPlc(plcName);
                var g = FindGroup(plc, name, false) as PlcBlockUserGroup;
                if (g == null) throw new Exception("Cannot delete the root program blocks folder.");
                int count = AllBlocks(g).Count;
                g.Delete();
                return "Deleted block group '" + name + "' with " + count + " block(s). Not saved yet.";
            }
            case "tag":
            {
                PlcTag tag = FindTag(FindPlc(plcName), name, table);
                tag.Delete();
                return "Deleted tag " + name + ". Not saved yet.";
            }
            case "tag_table":
            {
                PlcTagTable t = FindTagTable(FindPlc(plcName), name);
                if (t.IsDefault) throw new Exception("The default tag table cannot be deleted.");
                int count = t.Tags.Count;
                t.Delete();
                return "Deleted tag table " + name + " with " + count + " tag(s). Not saved yet.";
            }
            case "device":
            {
                Device d = FindDevice(name);
                string n = d.Name;
                d.Delete();
                return "Deleted device " + n + ". Not saved yet.";
            }
            case "module":
            {
                if (!slot.HasValue) throw new Exception("Pass slot to delete a module.");
                DeviceItem m = FindModule(FindDevice(name), slot.Value);
                string n = m.Name;
                m.Delete();
                return "Deleted module " + n + " from slot " + slot + ". Not saved yet.";
            }
        }
        throw new Exception("Unknown kind '" + kind + "'. Use block, block_group, tag, tag_table, device or module.");
    }

    public static string Rename(string kind, string name, string newName, string plcName, string table)
    {
        switch ((kind ?? "").ToLowerInvariant())
        {
            case "block":
            {
                PlcSoftware plc = FindPlc(plcName);
                PlcBlock b = FindBlock(plc.BlockGroup, name);
                if (b == null) throw new Exception("Block '" + name + "' not found in " + plc.Name);
                b.Name = newName;
                break;
            }
            case "block_group":
            {
                var g = FindGroup(FindPlc(plcName), name, false) as PlcBlockUserGroup;
                if (g == null) throw new Exception("Cannot rename the root program blocks folder.");
                g.Name = newName;
                break;
            }
            case "tag": FindTag(FindPlc(plcName), name, table).Name = newName; break;
            case "tag_table": FindTagTable(FindPlc(plcName), name).Name = newName; break;
            case "device": FindDevice(name).SetAttribute("Name", newName); break;
            default: throw new Exception("Unknown kind '" + kind + "'. Use block, block_group, tag, tag_table or device.");
        }
        return "Renamed " + kind + " '" + name + "' to '" + newName + "'. Not saved yet.";
    }

    // ---------- hardware ----------

    static Device FindDevice(string name)
    {
        var devs = AllDevices(CurrentProject());
        if (devs.Count == 0) throw new Exception("The project has no devices.");
        if (name == null)
        {
            if (devs.Count == 1) return devs[0];
            throw new Exception("Several devices, pass device: " + string.Join(", ", devs.Select(d => d.Name)));
        }
        foreach (Device d in devs)
        {
            if (string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) return d;
            foreach (DeviceItem i in d.DeviceItems)
                if (string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)) return d;
        }
        throw new Exception("Device '" + name + "' not found. Devices: " + string.Join(", ", devs.Select(d => d.Name)));
    }

    public static string CatalogSearch(string filter, int max)
    {
        IList<CatalogEntry> entries = Portal().HardwareCatalog.Find(filter);
        var sb = new StringBuilder();
        sb.AppendLine(entries.Count + " catalog entries for '" + filter + "'" + (entries.Count > max ? " (showing first " + max + ")" : ""));
        foreach (CatalogEntry e in entries.Take(max))
        {
            string desc = (e.Description ?? "").Replace("\r", " ").Replace("\n", " ");
            if (desc.Length > 140) desc = desc.Substring(0, 140) + "...";
            sb.AppendLine(e.ArticleNumber + " | " + e.Version + " | " + e.TypeIdentifier + " | " + e.TypeName + " | " + e.CatalogPath + (desc.Length > 0 ? " | " + desc : ""));
        }
        return sb.ToString();
    }

    static string NodeAttr(Node n, string attribute)
    {
        try { object v = n.GetAttribute(attribute); return v == null ? "" : v.ToString(); }
        catch { return "?"; }
    }

    static void DumpHwItem(DeviceItem it, string indent, StringBuilder sb)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(it.TypeIdentifier)) parts.Add(it.TypeIdentifier);
        foreach (Address a in it.Addresses)
        {
            if (a.IoType != AddressIoType.Input && a.IoType != AddressIoType.Output) continue;
            int bytes = Math.Max(1, (a.Length + 7) / 8);
            parts.Add((a.IoType == AddressIoType.Input ? "I " : "Q ") + a.StartAddress + ".." + (a.StartAddress + bytes - 1) + " (" + a.Length + " bit)");
        }
        NetworkInterface ni = it.GetService<NetworkInterface>();
        if (ni != null)
        {
            foreach (Node n in ni.Nodes)
                parts.Add(n.NodeType + " " + NodeAttr(n, "Address") + " / " + NodeAttr(n, "SubnetMask") +
                          (n.ConnectedSubnet != null ? " on " + n.ConnectedSubnet.Name : " (no subnet)"));
            foreach (IoController c in ni.IoControllers)
                parts.Add("IO controller" + (c.IoSystem != null ? " of " + c.IoSystem.Name : " (no IO system)"));
            foreach (IoConnector c in ni.IoConnectors)
                parts.Add("IO device" + (c.ConnectedToIoSystem != null ? " in " + c.ConnectedToIoSystem.Name : " (not assigned)"));
        }
        sb.AppendLine(indent + "[" + it.PositionNumber + "] " + it.Name + (parts.Count > 0 ? "  | " + string.Join(" | ", parts) : ""));
        foreach (DeviceItem child in it.DeviceItems) DumpHwItem(child, indent + "  ", sb);
    }

    public static string ListHardware(string deviceName)
    {
        Project project = CurrentProject();
        var devices = deviceName == null ? AllDevices(project) : new List<Device> { FindDevice(deviceName) };
        var sb = new StringBuilder();
        foreach (Device d in devices)
        {
            sb.AppendLine("Device: " + d.Name + " [" + d.TypeIdentifier + "]");
            foreach (DeviceItem it in d.DeviceItems) DumpHwItem(it, "  ", sb);
        }
        if (project.Subnets.Count > 0)
        {
            sb.AppendLine("Subnets:");
            foreach (Subnet s in project.Subnets)
            {
                sb.AppendLine("  " + s.Name + " (" + s.NetType + ")");
                foreach (IoSystem io in s.IoSystems)
                    sb.AppendLine("    IO system: " + io.Name + " #" + io.Number + ", IO devices: " + io.ConnectedIoDevices.Count);
            }
        }
        return sb.ToString();
    }

    static HardwareObject FindPlugTarget(DeviceItemComposition items, string typeId, string name, int slot)
    {
        foreach (DeviceItem it in items)
        {
            try { if (it.CanPlugNew(typeId, name, slot)) return it; } catch { }
            HardwareObject r = FindPlugTarget(it.DeviceItems, typeId, name, slot);
            if (r != null) return r;
        }
        return null;
    }

    public static string PlugModule(string deviceName, string typeId, int slot, string name)
    {
        Device d = FindDevice(deviceName);
        typeId = NormalizeTypeId(typeId);
        if (name == null) name = "Module_" + slot;
        HardwareObject target = FindPlugTarget(d.DeviceItems, typeId, name, slot);
        if (target == null)
            throw new Exception("Cannot plug " + typeId + " into slot " + slot + " of " + d.Name +
                                ". The slot may be taken, the module may not fit this rack, or the version is wrong (check tia_list_hardware / tia_catalog_search).");
        DeviceItem m = target.PlugNew(typeId, name, slot);
        var sb = new StringBuilder();
        sb.AppendLine("Plugged into slot " + slot + " of " + target.Name + ". Not saved yet.");
        DumpHwItem(m, "  ", sb);
        return sb.ToString();
    }

    static List<NetworkInterface> EthernetInterfaces(Device d, string interfaceName, List<string> names)
    {
        var found = new List<NetworkInterface>();
        CollectInterfaces(d.DeviceItems, interfaceName, found, names);
        return found;
    }

    static void CollectInterfaces(DeviceItemComposition items, string interfaceName, List<NetworkInterface> found, List<string> names)
    {
        foreach (DeviceItem it in items)
        {
            NetworkInterface ni = it.GetService<NetworkInterface>();
            if (ni != null && ni.Nodes.Count > 0 && ni.Nodes[0].NodeType.ToString() == "Ethernet")
            {
                names.Add(it.Name);
                if (interfaceName == null || string.Equals(it.Name, interfaceName, StringComparison.OrdinalIgnoreCase)) found.Add(ni);
            }
            CollectInterfaces(it.DeviceItems, interfaceName, found, names);
        }
    }

    static NetworkInterface EthernetInterface(Device d, string interfaceName)
    {
        var names = new List<string>();
        var found = EthernetInterfaces(d, interfaceName, names);
        if (found.Count == 0)
            throw new Exception("No Ethernet interface" + (interfaceName != null ? " named '" + interfaceName + "'" : "") + " on " + d.Name +
                                (names.Count > 0 ? ". Interfaces: " + string.Join(", ", names) : "."));
        return found[0];
    }

    public static string SetNetwork(string deviceName, string ip, string mask, string subnetName, string interfaceName)
    {
        Device d = FindDevice(deviceName);
        Node node = EthernetInterface(d, interfaceName).Nodes[0];
        if (ip != null) node.SetAttribute("Address", ip);
        if (mask != null) node.SetAttribute("SubnetMask", mask);
        if (subnetName != null)
        {
            if (node.ConnectedSubnet != null && !string.Equals(node.ConnectedSubnet.Name, subnetName, StringComparison.OrdinalIgnoreCase))
                node.DisconnectFromSubnet();
            if (node.ConnectedSubnet == null)
            {
                Subnet s = CurrentProject().Subnets.Find(subnetName);
                if (s != null) node.ConnectToSubnet(s); else node.CreateAndConnectToSubnet(subnetName);
            }
        }
        return d.Name + ": " + NodeAttr(node, "Address") + " / " + NodeAttr(node, "SubnetMask") +
               (node.ConnectedSubnet != null ? " on " + node.ConnectedSubnet.Name : " (no subnet)") + ". Not saved yet.";
    }

    public static string ConnectIoDevice(string ioDeviceName, string controllerName, string subnetName)
    {
        Device dev = FindDevice(ioDeviceName);
        Device ctl = FindDevice(controllerName);
        var ctlNames = new List<string>();
        NetworkInterface ctlNi = EthernetInterfaces(ctl, null, ctlNames).FirstOrDefault(n => n.IoControllers.Count > 0);
        if (ctlNi == null) throw new Exception(ctl.Name + " has no PROFINET IO controller interface.");
        var devNames = new List<string>();
        NetworkInterface devNi = EthernetInterfaces(dev, null, devNames).FirstOrDefault(n => n.IoConnectors.Count > 0);
        if (devNi == null) throw new Exception(dev.Name + " is not a PROFINET IO device.");

        Node cn = ctlNi.Nodes[0];
        Subnet subnet = cn.ConnectedSubnet;
        if (subnet == null)
        {
            subnet = CurrentProject().Subnets.Find(subnetName);
            if (subnet != null) cn.ConnectToSubnet(subnet); else subnet = cn.CreateAndConnectToSubnet(subnetName);
        }
        Node dn = devNi.Nodes[0];
        if (dn.ConnectedSubnet == null) dn.ConnectToSubnet(subnet);
        else if (!string.Equals(dn.ConnectedSubnet.Name, subnet.Name, StringComparison.OrdinalIgnoreCase))
            throw new Exception(dev.Name + " is on subnet " + dn.ConnectedSubnet.Name + " but " + ctl.Name + " is on " + subnet.Name + ".");

        IoController ioc = ctlNi.IoControllers[0];
        IoSystem sys = ioc.IoSystem ?? ioc.CreateIoSystem("PROFINET IO-System");
        IoConnector con = devNi.IoConnectors[0];
        if (con.ConnectedToIoSystem != null) con.DisconnectFromIoSystem();
        con.ConnectToIoSystem(sys);
        return dev.Name + " assigned to " + sys.Name + " of " + ctl.Name + " on subnet " + subnet.Name + ". Not saved yet.";
    }

    // ---------- helpers shared with HmiOps ----------

    public static List<Device> Devices() { return AllDevices(CurrentProject()); }

    public static KeyValuePair<Device, PlcSoftware> PlcPair(string plcName)
    {
        PlcSoftware plc = FindPlc(plcName);
        return AllPlcs(CurrentProject()).First(kv => kv.Value.Equals(plc) || kv.Value.Name == plc.Name);
    }

    public static DeviceItem CpuItem(Device d)
    {
        DeviceItem found = FindCpu(d.DeviceItems);
        if (found == null) throw new Exception("No CPU found in " + d.Name);
        return found;
    }

    static DeviceItem FindCpu(DeviceItemComposition items)
    {
        foreach (DeviceItem it in items)
        {
            SoftwareContainer sc = it.GetService<SoftwareContainer>();
            if (sc != null && sc.Software is PlcSoftware) return it;
            DeviceItem r = FindCpu(it.DeviceItems);
            if (r != null) return r;
        }
        return null;
    }

    public static Node EthernetNode(Device d) { return EthernetInterface(d, null).Nodes[0]; }

    public static void DumpCompilerMessages(CompilerResultMessageComposition messages, string indent, StringBuilder sb, int maxLines)
    {
        foreach (CompilerResultMessage m in messages)
        {
            if (sb.Length > maxLines * 200) return;
            string text = ((m.Path ?? "") + " " + (m.Description ?? "")).Trim();
            if (text.Length > 0 && m.State != CompilerResultState.Success) sb.AppendLine(indent + "[" + m.State + "] " + text);
            DumpCompilerMessages(m.Messages, indent + "  ", sb, maxLines);
        }
    }

    // ---------- download (PLCSIM only) ----------

    // Answers for TIA's download dialogs. Only used for PLCSIM targets, so overwriting/stopping is fine.
    static readonly Dictionary<string, string> DownloadAnswers = new Dictionary<string, string>
    {
        { "StopModules", "StopAll" },
        { "StartModules", "StartModule" },
        { "OverwriteSystemData", "Overwrite" },
        { "AlarmTextLibrariesDownload", "ConsistentDownload" },
        { "DifferentTargetConfiguration", "AcceptAll" },
        { "InitializeMemory", "AcceptAll" },
        { "ActiveTestCanBeAborted", "AcceptAll" },
        { "ActiveTestCanPreventDownload", "AcceptAll" },
        { "ExpandDownload", "Download" },
        { "ProtectionLevelChanged", "ContinueDownloading" },
        { "SelectiveDeleteDownload", "AcceptAll" },
        { "OverwriteOnMemoryCard", "Load" },
        { "ResetModule", "DeleteAll" },
        { "WaitOnReboot", "Wait" },
        { "UserManagementDownload", "DownloadAllUserManagementDataResetToProject" },
    };

    static List<string> _downloadLog;

    static void AnswerDownloadDialog(Siemens.Engineering.Download.Configurations.DownloadConfiguration c)
    {
        Type t = c.GetType();
        PropertyInfo sel = t.GetProperty("CurrentSelection");
        PropertyInfo chk = t.GetProperty("Checked");
        string answer;
        if (sel != null && sel.CanWrite && DownloadAnswers.TryGetValue(t.Name, out answer))
        {
            sel.SetValue(c, Enum.Parse(sel.PropertyType, answer), null);
            _downloadLog.Add(t.Name + " -> " + answer);
        }
        else if (chk != null && chk.CanWrite)
        {
            chk.SetValue(c, true, null);
            _downloadLog.Add(t.Name + " -> checked");
        }
        else
        {
            _downloadLog.Add(t.Name + " (no automatic answer)");
        }
    }

    // PLCSIM only: TIA asks whether to trust the simulated PLC's TLS certificate (a new instance has a new one).
    // Called from Download / GoOnline after the target was checked to be the PLCSIM adapter.
    static void TrustPlcsimCertificate(Siemens.Engineering.Online.Configurations.OnlineConfiguration c)
    {
        var tls = c as Siemens.Engineering.Online.Configurations.TlsVerificationConfiguration;
        if (tls != null)
        {
            string info = "";
            try { info = Convert.ToString(tls.VerificationInfo); } catch { }
            tls.CurrentSelection = Siemens.Engineering.Online.Configurations.TlsVerificationConfigurationSelection.Trusted;
            if (_downloadLog != null) _downloadLog.Add("TLS certificate of " + tls.PlcName + " -> Trusted (PLCSIM)" + (info.Length > 0 ? " [" + info.Replace('\r', ' ').Replace('\n', ' ') + "]" : ""));
        }
        else if (_downloadLog != null) _downloadLog.Add(c.GetType().Name + " (online legitimation, no automatic answer)");
    }

    public static string Download(string plcName, string pcInterfaceName, bool hardware, bool software)
    {
        if (pcInterfaceName.IndexOf("PLCSIM", StringComparison.OrdinalIgnoreCase) < 0)
            throw new Exception("Refused: this tool only downloads to PLCSIM (simulated) targets, never to a real PLC.");

        PlcSoftware plc = FindPlc(plcName);
        var pair = PlcPair(plc.Name);
        DownloadProvider dp = null;
        foreach (DeviceItem item in pair.Key.DeviceItems)
        {
            dp = item.GetService<DownloadProvider>();
            if (dp != null) break;
        }
        if (dp == null) throw new Exception("No download provider found for " + plc.Name);

        // The connection configuration cannot change while TIA is online with this PLC.
        foreach (DeviceItem item in pair.Key.DeviceItems)
        {
            var op = item.GetService<Siemens.Engineering.Online.OnlineProvider>();
            if (op != null && op.State != Siemens.Engineering.Online.OnlineState.Offline) op.GoOffline();
        }

        ConfigurationMode mode = dp.Configuration.Modes.FirstOrDefault(m => m.Name == "PN/IE");
        if (mode == null) throw new Exception("PN/IE download mode not available. Modes: " + string.Join(", ", dp.Configuration.Modes.Select(m => m.Name)));
        ConfigurationPcInterface pc = mode.PcInterfaces.FirstOrDefault(p => p.Name.IndexOf(pcInterfaceName, StringComparison.OrdinalIgnoreCase) >= 0);
        if (pc == null)
            throw new Exception("PG/PC interface '" + pcInterfaceName + "' not found. Available: " + string.Join(", ", mode.PcInterfaces.Select(p => p.Name)));
        if (pc.Name.IndexOf("PLCSIM", StringComparison.OrdinalIgnoreCase) < 0)
            throw new Exception("Refused: '" + pc.Name + "' is not a PLCSIM interface.");
        ConfigurationTargetInterface target = pc.TargetInterfaces.FirstOrDefault();
        if (target == null) throw new Exception("No target interface on " + pc.Name);

        // Address the PLC by the IP configured in the project.
        string ip = NodeAttr(EthernetNode(pair.Key), "Address");
        ConfigurationAddress address = target.Addresses.Find(ip) ?? target.Addresses.Create(ip);
        dp.Configuration.ApplyConfiguration(target);

        DownloadOptions opts = DownloadOptions.None;
        if (hardware) opts |= DownloadOptions.Hardware;
        if (software) opts |= DownloadOptions.Software;

        _downloadLog = new List<string>();
        DownloadResult r;
        // Only while downloading to PLCSIM: answer TIA's confirmation prompts (e.g. trust the simulated
        // PLC's certificate) and record every prompt/notification so the result shows what was accepted.
        TiaPortal portal = Portal();
        EventHandler<ConfirmationEventArgs> onConfirm = (s, e) =>
        {
            ConfirmationResult pick = (e.Choices & ConfirmationChoices.YesToAll) != 0 ? ConfirmationResult.YesToAll
                                    : (e.Choices & ConfirmationChoices.Yes) != 0 ? ConfirmationResult.Yes
                                    : ConfirmationResult.Ok;
            e.Result = pick;
            e.IsHandled = true;
            _downloadLog.Add("Confirmed '" + e.Caption + ": " + e.Text + "' -> " + pick);
        };
        EventHandler<NotificationEventArgs> onNotify = (s, e) =>
        {
            e.IsHandled = true;
            _downloadLog.Add("Notice '" + e.Caption + ": " + e.Text + "'");
        };
        portal.Confirmation += onConfirm;
        portal.Notification += onNotify;
        dp.Configuration.OnlineLegitimation += TrustPlcsimCertificate;
        try
        {
            r = dp.Download(target, address, AnswerDownloadDialog, AnswerDownloadDialog, opts);
        }
        catch (Exception e)
        {
            throw new Exception(Tools.Describe(e) + " | target " + ip + " via " + pc.Name +
                                " | dialogs: " + (_downloadLog.Count > 0 ? string.Join("; ", _downloadLog) : "(none)") +
                                " | accessible devices: " + AccessibleDevices(pc), e);
        }
        finally
        {
            portal.Confirmation -= onConfirm;
            portal.Notification -= onNotify;
            dp.Configuration.OnlineLegitimation -= TrustPlcsimCertificate;
        }

        var sb = new StringBuilder();
        sb.AppendLine("Download of " + plc.Name + " via " + pc.Name + " / " + target.Name + ": " + r.State +
                      " (errors=" + r.ErrorCount + ", warnings=" + r.WarningCount + ")");
        if (_downloadLog.Count > 0) sb.AppendLine("Dialogs answered: " + string.Join("; ", _downloadLog));
        DumpDownloadMessages(r.Messages, "  ", sb);
        return sb.ToString();
    }

    // ---------- HMI download (simulation only) ----------

    static DownloadProvider HmiDownloadProvider(string hmiName, out Device dev)
    {
        dev = null;
        foreach (Device d in Devices())
        {
            if (hmiName != null && !d.Name.Equals(hmiName, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (DeviceItem it in d.DeviceItems)
            {
                var sc = it.GetService<SoftwareContainer>();
                bool isHmi = sc != null && (sc.Software is Siemens.Engineering.HmiUnified.HmiSoftware || sc.Software is Siemens.Engineering.Hmi.HmiTarget);
                var dp = it.GetService<DownloadProvider>();
                if (dp == null) foreach (DeviceItem sub in it.DeviceItems) { dp = sub.GetService<DownloadProvider>(); if (dp != null) break; }
                if (dp != null && (isHmi || hmiName != null)) { dev = d; return dp; }
            }
        }
        return null;
    }

    public static string HmiDownloadInfo(string hmiName)
    {
        Device dev;
        DownloadProvider dp = HmiDownloadProvider(hmiName, out dev);
        if (dp == null) return "No DownloadProvider for " + (hmiName ?? "any HMI") + " in Openness.";
        var sb = new StringBuilder("Download options of " + dev.Name + ":\n");
        foreach (ConfigurationMode m in dp.Configuration.Modes)
        {
            sb.AppendLine("  mode " + m.Name);
            foreach (ConfigurationPcInterface pc in m.PcInterfaces)
            {
                sb.AppendLine("    pc " + pc.Name);
                foreach (ConfigurationTargetInterface t in pc.TargetInterfaces) sb.AppendLine("      target " + t.Name);
            }
        }
        return sb.ToString();
    }

    static bool IsSimulationTarget(string pcName, string targetName, string address)
    {
        string s = (pcName + " " + targetName).ToLowerInvariant();
        return s.Contains("plcsim") || s.Contains("simulat") || address == "127.0.0.1" || (address ?? "").ToLowerInvariant() == "localhost";
    }

    public static string HmiDownload(string hmiName, string modeName, string pcName, string targetName, string address)
    {
        Device dev;
        DownloadProvider dp = HmiDownloadProvider(hmiName, out dev);
        if (dp == null) throw new Exception("No DownloadProvider for " + (hmiName ?? "any HMI") + ". Use hmi_download_info.");
        ConfigurationMode mode = modeName == null ? dp.Configuration.Modes.First() : dp.Configuration.Modes.FirstOrDefault(m => m.Name.Equals(modeName, StringComparison.OrdinalIgnoreCase));
        if (mode == null) throw new Exception("Mode not found. Use hmi_download_info.");
        ConfigurationPcInterface pc = pcName == null ? mode.PcInterfaces.First() : mode.PcInterfaces.FirstOrDefault(p => p.Name.IndexOf(pcName, StringComparison.OrdinalIgnoreCase) >= 0);
        if (pc == null) throw new Exception("PC interface not found. Use hmi_download_info.");
        ConfigurationTargetInterface target = targetName == null ? pc.TargetInterfaces.First() : pc.TargetInterfaces.FirstOrDefault(t => t.Name.IndexOf(targetName, StringComparison.OrdinalIgnoreCase) >= 0);
        if (target == null) throw new Exception("Target interface not found. Use hmi_download_info.");
        if (!IsSimulationTarget(pc.Name, target.Name, address))
            throw new Exception("Refused: '" + pc.Name + " / " + target.Name + "' is not a simulation target. This tool only loads simulated HMIs.");
        ConfigurationAddress addr = address == null ? null : (target.Addresses.Find(address) ?? target.Addresses.Create(address));
        dp.Configuration.ApplyConfiguration(target);
        _downloadLog = new List<string>();
        TiaPortal portal = Portal();
        EventHandler<ConfirmationEventArgs> onConfirm = (s, e) =>
        {
            ConfirmationResult pick = (e.Choices & ConfirmationChoices.YesToAll) != 0 ? ConfirmationResult.YesToAll
                                    : (e.Choices & ConfirmationChoices.Yes) != 0 ? ConfirmationResult.Yes : ConfirmationResult.Ok;
            e.Result = pick; e.IsHandled = true;
            _downloadLog.Add("Confirmed '" + e.Caption + ": " + e.Text + "' -> " + pick);
        };
        EventHandler<NotificationEventArgs> onNotify = (s, e) => { e.IsHandled = true; _downloadLog.Add("Notice '" + e.Caption + ": " + e.Text + "'"); };
        portal.Confirmation += onConfirm; portal.Notification += onNotify;
        DownloadResult r;
        try { r = dp.Download(target, addr, AnswerDownloadDialog, AnswerDownloadDialog, DownloadOptions.Software); }
        finally { portal.Confirmation -= onConfirm; portal.Notification -= onNotify; }
        var sb = new StringBuilder("HMI download of " + dev.Name + " via " + pc.Name + " / " + target.Name + ": " + r.State + " (errors=" + r.ErrorCount + ", warnings=" + r.WarningCount + ")\n");
        if (_downloadLog.Count > 0) sb.AppendLine("Dialogs answered: " + string.Join("; ", _downloadLog));
        DumpDownloadMessages(r.Messages, "  ", sb);
        return sb.ToString();
    }

    static string AccessibleDevices(ConfigurationPcInterface pc)
    {
        try
        {
            var list = new List<string>();
            foreach (object d in (System.Collections.IEnumerable)pc.GetAccessibleDevices())
            {
                var parts = new List<string>();
                foreach (PropertyInfo p in d.GetType().GetProperties())
                {
                    if (p.Name == "Parent" || p.GetIndexParameters().Length > 0) continue;
                    try { object v = p.GetValue(d, null); if (v != null && !(v is System.Collections.IEnumerable && !(v is string))) parts.Add(p.Name + "=" + v); } catch { }
                }
                list.Add("{" + string.Join(", ", parts) + "}");
            }
            return list.Count == 0 ? "(none)" : string.Join("; ", list);
        }
        catch (Exception e) { return "(scan failed: " + e.Message + ")"; }
    }

    static void DumpDownloadMessages(DownloadResultMessageComposition messages, string indent, StringBuilder sb)
    {
        foreach (DownloadResultMessage m in messages)
        {
            if (!string.IsNullOrEmpty(m.Message)) sb.AppendLine(indent + "[" + m.State + "] " + m.Message);
            DumpDownloadMessages(m.Messages, indent + "  ", sb);
        }
    }

    // ---------- tags ----------

    // Finds a PLC tag by name in every PLC of the project: returns { address, data type }.
    public static string[] ResolvePlcTagAddress(string name)
    {
        var hits = new List<string[]>();
        foreach (var p in AllPlcs(CurrentProject()))
            foreach (PlcTagTable t in AllTagTables(p.Value))
            {
                PlcTag tag = t.Tags.Find(name);
                if (tag != null) hits.Add(new[] { tag.LogicalAddress, tag.DataTypeName, p.Value.Name });
            }
        if (hits.Count == 0) return null;
        if (hits.Count > 1) throw new Exception("PLC tag '" + name + "' exists in several PLCs: " + string.Join(", ", hits.Select(h => h[2])));
        return hits[0];
    }

    static List<PlcTagTable> AllTagTables(PlcSoftware plc)
    {
        var list = new List<PlcTagTable>();
        CollectTagTables(plc.TagTableGroup, list);
        return list;
    }

    static void CollectTagTables(PlcTagTableGroup group, List<PlcTagTable> list)
    {
        list.AddRange(group.TagTables);
        foreach (PlcTagTableUserGroup g in group.Groups) CollectTagTables(g, list);
    }

    public static string ListTags(string plcName, string tableName)
    {
        PlcSoftware plc = FindPlc(plcName);
        var sb = new StringBuilder();
        foreach (PlcTagTable t in AllTagTables(plc))
        {
            if (tableName != null && !string.Equals(t.Name, tableName, StringComparison.OrdinalIgnoreCase)) continue;
            sb.AppendLine("Table: " + t.Name + " (" + t.Tags.Count + " tags)");
            foreach (PlcTag tag in t.Tags)
                sb.AppendLine("  " + tag.Name + " | " + tag.DataTypeName + " | " + tag.LogicalAddress);
        }
        return sb.Length == 0 ? "No matching tag tables." : sb.ToString();
    }

    public static string AddTag(string plcName, string tableName, string name, string dataType, string address)
    {
        PlcSoftware plc = FindPlc(plcName);
        PlcTagTable table = AllTagTables(plc).FirstOrDefault(t => string.Equals(t.Name, tableName, StringComparison.OrdinalIgnoreCase));
        bool created = false;
        if (table == null) { table = plc.TagTableGroup.TagTables.Create(tableName); created = true; }
        if (table.Tags.Find(name) != null) throw new Exception("Tag '" + name + "' already exists in " + table.Name);
        PlcTag tag = table.Tags.Create(name, dataType, address);
        return (created ? "Created tag table " + table.Name + ". " : "") +
               "Added tag " + tag.Name + " | " + tag.DataTypeName + " | " + tag.LogicalAddress + ". Not saved yet.";
    }
}
