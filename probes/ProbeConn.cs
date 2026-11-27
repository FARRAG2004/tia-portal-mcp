// Probe: find which device items expose CommunicationManagement and try creating an HMI connection
// HMI_Unified <-> PLC_1 in a few variants. Keeps the first one that works.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.CommunicationConnections;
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

    static void Walk(DeviceItemComposition items, string indent, List<DeviceItem> cms, List<Node> nodes)
    {
        foreach (DeviceItem it in items)
        {
            bool cm = it.GetService<CommunicationManagement>() != null;
            NetworkInterface ni = it.GetService<NetworkInterface>();
            Console.WriteLine(indent + it.Name + (cm ? "  [CommunicationManagement]" : "") + (ni != null ? "  [NetworkInterface nodes=" + ni.Nodes.Count + "]" : ""));
            if (cm) cms.Add(it);
            if (ni != null) foreach (Node n in ni.Nodes) nodes.Add(n);
            Walk(it.DeviceItems, indent + "  ", cms, nodes);
        }
    }

    static string Msg(Exception e)
    {
        var parts = new List<string>();
        for (Exception x = e; x != null; x = x.InnerException) parts.Add(x.GetType().Name + ": " + x.Message.Replace("\r", " ").Replace("\n", " "));
        return string.Join(" | ", parts);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        using (TiaPortal tia = TiaPortal.GetProcesses()[0].Attach())
        {
            Project p = tia.Projects[0];
            Device hmi = p.Devices.First(d => d.Name == "HMI_Unified");
            Device plc = p.Devices.First(d => d.Name == "PLC_1");
            var hmiCms = new List<DeviceItem>(); var hmiNodes = new List<Node>();
            var plcCms = new List<DeviceItem>(); var plcNodes = new List<Node>();
            Console.WriteLine("HMI_Unified:"); Walk(hmi.DeviceItems, "  ", hmiCms, hmiNodes);
            Console.WriteLine("PLC_1:"); Walk(plc.DeviceItems, "  ", plcCms, plcNodes);
            Node hn = hmiNodes.First(n => n.NodeType.ToString() == "Ethernet");
            Node pn = plcNodes.First(n => n.NodeType.ToString() == "Ethernet");
            Console.WriteLine("HMI node subnet=" + (hn.ConnectedSubnet != null ? hn.ConnectedSubnet.Name : "-") + ", PLC node subnet=" + (pn.ConnectedSubnet != null ? pn.ConnectedSubnet.Name : "-"));

            foreach (DeviceItem cmItem in hmiCms.Concat(plcCms))
            {
                var conns = cmItem.GetService<CommunicationManagement>().Connections;
                Console.WriteLine("Existing on " + cmItem.Name + ": " + string.Join(", ", conns.Select(c => c.ConnectionType + " " + c.LocalTarget.Name + "->" + (c.PartnerTarget != null ? c.PartnerTarget.Name : "?"))));
            }

            bool hmiSide;
            foreach (DeviceItem cmItem in hmiCms.Concat(plcCms))
            {
                hmiSide = hmiCms.Contains(cmItem);
                var partnerCandidates = hmiSide ? plcCms : hmiCms;
                foreach (DeviceItem partner in partnerCandidates)
                {
                    string label = cmItem.Name + " -> " + partner.Name;
                    try
                    {
                        var conns = cmItem.GetService<CommunicationManagement>().Connections;
                        var c = conns.Create<Siemens.Engineering.HW.CommunicationConnections.HmiConnection>(hmiSide ? hn : pn, partner, hmiSide ? pn : hn);
                        Console.WriteLine("OK   " + label + " name=" + c.LocalConnectionName + " local=" + c.LocalAddress + " partner=" + c.PartnerAddress + " valid=" + c.IsValid);
                        return;
                    }
                    catch (Exception e) { Console.WriteLine("FAIL " + label + ": " + Msg(e)); }
                }
            }
        }
    }
}
