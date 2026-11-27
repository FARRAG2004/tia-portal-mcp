// PLCSIM Advanced V8.0 operations (Siemens.Simatic.Simulation.Runtime API) used by the MCP tools.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Siemens.Simatic.Simulation.Runtime;

static class Sim
{
    // Strong references to every instance interface we hand out. If an IInstance object is garbage
    // collected, PLCSIM Advanced shuts that virtual PLC down, so they must stay referenced for the
    // lifetime of SimHost.
    static readonly Dictionary<int, IInstance> Held = new Dictionary<int, IInstance>();

    static IInstance Hold(int id, IInstance inst)
    {
        Held[id] = inst;
        return inst;
    }

    static IInstance ById(int id)
    {
        IInstance inst;
        if (Held.TryGetValue(id, out inst)) return inst;
        return Hold(id, SimulationRuntimeManager.CreateInterface(id));
    }

    static void EnsureManager()
    {
        if (!SimulationRuntimeManager.IsRuntimeManagerAvailable)
            throw new Exception("PLCSIM Advanced Runtime Manager is not available. Check that PLCSIM Advanced V8.0 is installed and running.");
    }

    static IInstance Get(string name)
    {
        EnsureManager();
        SInstanceInfo[] infos = SimulationRuntimeManager.RegisteredInstanceInfo;
        if (infos.Length == 0) throw new Exception("No PLCSIM Advanced instances. Create one with sim_create.");
        if (name == null)
        {
            if (infos.Length == 1) return ById(infos[0].ID);
            throw new Exception("Several instances, pass instance: " + string.Join(", ", infos.Select(i => i.Name)));
        }
        foreach (SInstanceInfo i in infos)
            if (string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))
                return ById(i.ID);
        throw new Exception("Instance '" + name + "' not found. Instances: " + string.Join(", ", infos.Select(i => i.Name)));
    }

    static string Ips(IInstance inst)
    {
        try
        {
            SIPSuite4[] suites = inst.ControllerIPSuite4;
            if (suites == null || suites.Length == 0) return "(no IP)";
            return string.Join(", ", suites.Select(s => s.IPAddress.IPString + "/" + s.SubnetMask.IPString));
        }
        catch { return "(no IP)"; }
    }

    static string Describe(IInstance inst)
    {
        return inst.Name + " | " + inst.CPUType + " | " + inst.OperatingState + " | " + inst.CommunicationInterface +
               " | IP " + Ips(inst) + (string.IsNullOrEmpty(inst.ControllerName) ? "" : " | project PLC: " + inst.ControllerName);
    }

    public static string Status()
    {
        EnsureManager();
        var sb = new StringBuilder();
        sb.AppendLine("PLCSIM Advanced runtime version " + SimulationRuntimeManager.Version + ", network mode " + SimulationRuntimeManager.NetworkMode);
        SInstanceInfo[] infos = SimulationRuntimeManager.RegisteredInstanceInfo;
        sb.AppendLine("Instances: " + infos.Length);
        foreach (SInstanceInfo i in infos)
        {
            try { sb.AppendLine("  " + Describe(ById(i.ID))); }
            catch (Exception e) { sb.AppendLine("  " + i.Name + " (error: " + e.Message + ")"); }
        }
        return sb.ToString();
    }

    public static string SetNetworkMode(string mode)
    {
        EnsureManager();
        SimulationRuntimeManager.NetworkMode = (ENetworkMode)Enum.Parse(typeof(ENetworkMode), mode, true);
        return "Network mode is now " + SimulationRuntimeManager.NetworkMode;
    }

    public static string Create(string name, string cpuType, string ip, string mask)
    {
        EnsureManager();
        if (SimulationRuntimeManager.RegisteredInstanceInfo.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new Exception("Instance '" + name + "' already exists.");
        // An IP only works over TCP/IP (TIA download + HMI through the PLCSIM virtual adapter).
        if (ip != null && SimulationRuntimeManager.NetworkMode == ENetworkMode.Softbus)
        {
            if (SimulationRuntimeManager.RegisteredInstanceInfo.Length > 0)
                throw new Exception("PLCSIM is in Softbus mode and other instances exist; power them off and call sim_set_network_mode TCPIPSingleAdapter.");
            SimulationRuntimeManager.NetworkMode = ENetworkMode.TCPIPSingleAdapter;
            // Right after switching from Softbus the TCP/IP interface is not ready yet: the first
            // create failed with -48 CommunicationInterfaceNotAvailable (2026-11-26). Give it time.
            System.Threading.Thread.Sleep(3000);
        }
        IInstance inst = null;
        ERuntimeErrorCode rc = ERuntimeErrorCode.OK;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (inst == null)
                {
                    inst = cpuType == null
                        ? SimulationRuntimeManager.RegisterInstance(name)
                        : SimulationRuntimeManager.RegisterInstance((ECPUType)Enum.Parse(typeof(ECPUType), cpuType, true), name);
                    SInstanceInfo created = SimulationRuntimeManager.RegisteredInstanceInfo.First(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
                    Hold(created.ID, inst);
                }
                rc = inst.PowerOn(60000);
                break;
            }
            catch (Exception e)
            {
                if (attempt >= 5 || e.ToString().IndexOf("CommunicationInterfaceNotAvailable", StringComparison.OrdinalIgnoreCase) < 0) throw;
                System.Threading.Thread.Sleep(2000);
            }
        }
        if (ip != null) inst.SetIPSuite(0, new SIPSuite4(ip, mask ?? "255.255.255.0", "0.0.0.0"), true);
        return "Created and powered on (" + rc + "): " + Describe(inst);
    }

    public static string Control(string name, string action)
    {
        IInstance inst = Get(name);
        switch ((action ?? "").ToLowerInvariant())
        {
            case "power_on": inst.PowerOn(60000); break;
            case "power_off": inst.PowerOff(60000); break;
            case "run": inst.Run(30000); break;
            case "stop": inst.Stop(30000); break;
            case "memory_reset": inst.MemoryReset(60000); break;
            case "delete":
            {
                string n = inst.Name;
                if (inst.OperatingState != EOperatingState.Off) inst.PowerOff(60000);
                MethodInfo un = inst.GetType().GetMethod("UnregisterInstance", Type.EmptyTypes);
                if (un == null) throw new Exception("This PLCSIM Advanced API has no UnregisterInstance; delete it in the PLCSIM Advanced control panel.");
                un.Invoke(inst, null);
                foreach (var kv in Held.Where(kv => kv.Value == inst).ToList()) Held.Remove(kv.Key);
                return "Deleted instance " + n + ".";
            }
            default: throw new Exception("Unknown action. Use power_on, power_off, run, stop, memory_reset or delete.");
        }
        return Describe(inst);
    }

    public static string ShutdownAll()
    {
        int n = 0;
        if (SimulationRuntimeManager.IsRuntimeManagerAvailable)
            foreach (SInstanceInfo i in SimulationRuntimeManager.RegisteredInstanceInfo)
            {
                try
                {
                    IInstance inst = SimulationRuntimeManager.CreateInterface(i.ID);
                    if (inst.OperatingState != EOperatingState.Off) inst.PowerOff(60000);
                    MethodInfo un = inst.GetType().GetMethod("UnregisterInstance", Type.EmptyTypes);
                    if (un != null) un.Invoke(inst, null);
                    n++;
                }
                catch { }
            }
        return "Powered off " + n + " instance(s); SimHost is stopping.";
    }

    public static string SetIp(string name, string ip, string mask)
    {
        IInstance inst = Get(name);
        inst.SetIPSuite(0, new SIPSuite4(ip, mask ?? "255.255.255.0", "0.0.0.0"), true);
        return Describe(inst);
    }

    static STagInfo[] Tags(IInstance inst)
    {
        inst.UpdateTagList(ETagListDetails.IOMCTDB, false);
        return inst.TagInfos;
    }

    public static string ListTags(string name, string filter, int max)
    {
        IInstance inst = Get(name);
        var tags = Tags(inst).Where(t => t.PrimitiveDataType != EPrimitiveDataType.Struct &&
                                         (filter == null || t.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        var sb = new StringBuilder();
        sb.AppendLine(tags.Count + " tags" + (tags.Count > max ? " (showing " + max + ")" : ""));
        foreach (STagInfo t in tags.Take(max)) sb.AppendLine("  " + t.Name + " | " + t.PrimitiveDataType + " | " + t.Area);
        return sb.ToString();
    }

    static string Format(SDataValue v)
    {
        switch (v.Type)
        {
            case EPrimitiveDataType.Bool: return v.Bool ? "TRUE" : "FALSE";
            case EPrimitiveDataType.Int8: return v.Int8.ToString();
            case EPrimitiveDataType.Int16: return v.Int16.ToString();
            case EPrimitiveDataType.Int32: return v.Int32.ToString();
            case EPrimitiveDataType.Int64: return v.Int64.ToString();
            case EPrimitiveDataType.UInt8: return v.UInt8.ToString();
            case EPrimitiveDataType.UInt16: return v.UInt16.ToString();
            case EPrimitiveDataType.UInt32: return v.UInt32.ToString();
            case EPrimitiveDataType.UInt64: return v.UInt64.ToString();
            case EPrimitiveDataType.Float: return v.Float.ToString(CultureInfo.InvariantCulture);
            case EPrimitiveDataType.Double: return v.Double.ToString(CultureInfo.InvariantCulture);
            case EPrimitiveDataType.Char: return ((char)(byte)v.Char).ToString();
            case EPrimitiveDataType.WChar: return v.WChar.ToString();
        }
        return "(" + v.Type + ")";
    }

    public static string Read(string name, string tagList)
    {
        IInstance inst = Get(name);
        Tags(inst);
        var sb = new StringBuilder();
        foreach (string raw in tagList.Split(','))
        {
            string tag = raw.Trim();
            if (tag.Length == 0) continue;
            try { sb.AppendLine(tag + " = " + Format(inst.Read(tag))); }
            catch (Exception e) { sb.AppendLine(tag + " : ERROR " + e.Message); }
        }
        return sb.ToString();
    }

    public static string Write(string name, string tag, string value)
    {
        IInstance inst = Get(name);
        STagInfo[] tags = Tags(inst);
        STagInfo info = tags.FirstOrDefault(t => string.Equals(t.Name, tag, StringComparison.OrdinalIgnoreCase));
        if (info.Name == null) throw new Exception("Tag '" + tag + "' not found in the simulated PLC (use sim_list_tags).");
        tag = info.Name;
        CultureInfo ci = CultureInfo.InvariantCulture;
        switch (info.PrimitiveDataType)
        {
            case EPrimitiveDataType.Bool:
                string v = value.Trim().ToLowerInvariant();
                inst.WriteBool(tag, v == "1" || v == "true" || v == "on");
                break;
            case EPrimitiveDataType.Int8: inst.WriteInt8(tag, sbyte.Parse(value, ci)); break;
            case EPrimitiveDataType.Int16: inst.WriteInt16(tag, short.Parse(value, ci)); break;
            case EPrimitiveDataType.Int32: inst.WriteInt32(tag, int.Parse(value, ci)); break;
            case EPrimitiveDataType.Int64: inst.WriteInt64(tag, long.Parse(value, ci)); break;
            case EPrimitiveDataType.UInt8: inst.WriteUInt8(tag, byte.Parse(value, ci)); break;
            case EPrimitiveDataType.UInt16: inst.WriteUInt16(tag, ushort.Parse(value, ci)); break;
            case EPrimitiveDataType.UInt32: inst.WriteUInt32(tag, uint.Parse(value, ci)); break;
            case EPrimitiveDataType.UInt64: inst.WriteUInt64(tag, ulong.Parse(value, ci)); break;
            case EPrimitiveDataType.Float: inst.WriteFloat(tag, float.Parse(value, ci)); break;
            case EPrimitiveDataType.Double: inst.WriteDouble(tag, double.Parse(value, ci)); break;
            default: throw new Exception("Writing " + info.PrimitiveDataType + " is not supported.");
        }
        return tag + " := " + Format(inst.Read(tag));
    }
}
