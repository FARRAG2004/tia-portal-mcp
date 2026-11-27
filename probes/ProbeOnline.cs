// Probe: go online to PLC_1 through the PLCSIM virtual adapter and report the online state, then go offline.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.Connection;
using Siemens.Engineering.HW;
using Siemens.Engineering.Online;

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
            tia.Confirmation += (s, e) => { Console.WriteLine("CONFIRM: " + e.Caption + " | " + e.Text + " | " + e.DetailText + " | choices=" + e.Choices); e.Result = ConfirmationResult.Yes; e.IsHandled = true; };
            tia.Notification += (s, e) => { Console.WriteLine("NOTIFY: " + e.Caption + " | " + e.Text + " | " + e.DetailText); e.IsHandled = true; };
            tia.Authentication += (s, e) => { Console.WriteLine("AUTH event: " + e.GetType().Name); };
            Project p = tia.Projects[0];
            Device d = p.Devices.First(x => x.Name == "PLC_1");
            DeviceItem cpu = d.DeviceItems.First(x => x.GetService<OnlineProvider>() != null);
            OnlineProvider op = cpu.GetService<OnlineProvider>();
            ConfigurationMode mode = op.Configuration.Modes.First(m => m.Name == "PN/IE");
            ConfigurationPcInterface pc = mode.PcInterfaces.First(x => x.Name.Contains("PLCSIM"));
            ConfigurationTargetInterface t = pc.TargetInterfaces.First();
            Console.WriteLine("Apply: " + op.Configuration.ApplyConfiguration(t));
            try
            {
                OnlineState st = op.GoOnline();
                Console.WriteLine("GoOnline -> " + st + " / State=" + op.State);
            }
            catch (Exception e)
            {
                for (Exception x = e; x != null; x = x.InnerException) Console.WriteLine("  ex: " + x.GetType().Name + ": " + x.Message.Replace("\n", " "));
            }
            try { op.GoOffline(); } catch { }
            // Project CPU protection settings that matter for connecting
            foreach (var name in new[] { "ProtectionLevel", "AccessLevel", "PlcMasterSecretConfigured", "SecurePGPCCommunication", "OnlyAllowSecurePGPCandHMICommunication", "PlcCertificate", "FirmwareVersion" })
            {
                try { Console.WriteLine("  attr " + name + " = " + cpu.GetAttribute(name)); } catch { }
            }
            Console.WriteLine("Attributes with 'Secur' or 'Protect' or 'Certif' or 'Firmware':");
            foreach (var info in cpu.GetAttributeInfos())
                if (System.Text.RegularExpressions.Regex.IsMatch(info.Name, "Secur|Protect|Certif|Firmware|Password|Access", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    object v; try { v = cpu.GetAttribute(info.Name); } catch (Exception e) { v = "ERR " + e.Message.Split('\n')[0]; }
                    Console.WriteLine("  " + info.Name + " = " + v);
                }
        }
    }
}
