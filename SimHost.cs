// SimHost: background process that owns the PLCSIM Advanced instances.
// PLCSIM Advanced instances shut down when TIA Openness is loaded in the same process, so the MCP server
// (which uses Openness) talks to this separate process over a local named pipe instead.
// Protocol: one JSON request per connection: {"op":"status","args":{...}} -> {"ok":true,"text":"..."}
// Writes nothing to stdout. Runs until it receives op "shutdown"; instances live as long as this process.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

static class SimHostProgram
{
    public const string PipeName = "tia-mcp-simhost";
    const string SimApiDir = @"C:\Program Files (x86)\Common Files\Siemens\PLCSIMADV\API\8.0";
    static readonly string LogFile = Path.Combine(Path.GetTempPath(), "tia-mcp-simhost.log");

    [STAThread]
    static int Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, a) =>
        {
            string f = Path.Combine(SimApiDir, new AssemblyName(a.Name).Name + ".dll");
            return File.Exists(f) ? Assembly.LoadFrom(f) : null;
        };
        try { Serve(); return 0; }
        catch (Exception e) { Log("fatal: " + e); return 1; }
    }

    public static void Log(string s)
    {
        try { File.AppendAllText(LogFile, DateTime.Now.ToString("s") + " " + s + Environment.NewLine); } catch { }
    }

    static void Serve()
    {
        var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        Log("SimHost started, PID " + System.Diagnostics.Process.GetCurrentProcess().Id);
        bool stop = false;
        while (!stop)
        {
            using (var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte))
            {
                pipe.WaitForConnection();
                var reader = new StreamReader(pipe, new UTF8Encoding(false));
                var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                string op = null, text;
                bool ok = true;
                try
                {
                    var req = json.Deserialize<Dictionary<string, object>>(reader.ReadLine() ?? "{}");
                    object o, a;
                    op = req.TryGetValue("op", out o) ? o as string : null;
                    var args = (req.TryGetValue("args", out a) ? a as Dictionary<string, object> : null) ?? new Dictionary<string, object>();
                    text = Dispatch(op, args);
                    if (op == "shutdown") stop = true;
                }
                catch (Exception e)
                {
                    ok = false;
                    var sb = new StringBuilder();
                    for (Exception x = e; x != null; x = x.InnerException) { if (sb.Length > 0) sb.Append(" -> "); sb.Append(x.Message.Trim()); }
                    text = sb.ToString();
                    Log(op + " failed: " + e);
                }
                try { writer.WriteLine(json.Serialize(new Dictionary<string, object> { { "ok", ok }, { "text", text } })); pipe.WaitForPipeDrain(); }
                catch (Exception e) { Log("reply failed: " + e.Message); }
            }
        }
        Log("SimHost stopped.");
    }

    static string Str(Dictionary<string, object> a, string k)
    {
        object v;
        if (!a.TryGetValue(k, out v) || v == null) return null;
        string s = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        return s.Trim().Length == 0 ? null : s;
    }

    static string Req(Dictionary<string, object> a, string k)
    {
        string s = Str(a, k);
        if (s == null) throw new Exception("Missing required argument: " + k);
        return s;
    }

    static string Dispatch(string op, Dictionary<string, object> a)
    {
        switch (op)
        {
            case "ping": return "pong";
            case "status": return Sim.Status() + "SimHost PID " + System.Diagnostics.Process.GetCurrentProcess().Id;
            case "set_network_mode": return Sim.SetNetworkMode(Req(a, "mode"));
            case "create": return Sim.Create(Req(a, "name"), Str(a, "cpu_type"), Str(a, "ip"), Str(a, "subnet_mask"));
            case "control": return Sim.Control(Str(a, "instance"), Req(a, "action"));
            case "set_ip": return Sim.SetIp(Str(a, "instance"), Req(a, "ip"), Str(a, "subnet_mask"));
            case "list_tags": return Sim.ListTags(Str(a, "instance"), Str(a, "filter"), Str(a, "max") == null ? 200 : int.Parse(Str(a, "max")));
            case "read": return Sim.Read(Str(a, "instance"), Req(a, "tags"));
            case "write": return Sim.Write(Str(a, "instance"), Str(a, "tag"), Str(a, "value"), Str(a, "values"));
            case "scale": return Sim.ScaleFactor(Str(a, "instance"), Str(a, "factor"));
            case "test":
            {
                object steps;
                a.TryGetValue("steps", out steps);
                return Sim.Test(Str(a, "instance"), steps, Str(a, "title"), Str(a, "report_path"), Str(a, "scale_factor"));
            }
            case "shutdown": return Sim.ShutdownAll();
        }
        throw new Exception("Unknown op: " + op);
    }
}
