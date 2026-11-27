// LAD generator: builds a LAD FB/FC (SimaticML FlgNet v5) from a small JSON description and imports it.
// Format verified on TIA V21 (2026-11-27) with hand-written samples that import + compile with 0 errors:
//   Contact (+Negated operand), O (Card n) for OR branches, Coil/SCoil/RCoil, TON/TOF/TP (Version 1.0, time_type),
//   CTU (value_type), Gt/Ge/Lt/Le/Eq/Ne (SrcType, pins pre/in1/in2/out), Add (Card, SrcType), Move (Card 1, out1),
//   TypedConstant for T#.., LiteralConstant + ConstantType for numbers, OpenCon for unused box outputs.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;

static partial class Tia
{
    class LadNet
    {
        public int Uid = 21;
        public StringBuilder Parts = new StringBuilder();   // Access elements first, then Part elements
        public StringBuilder Accesses = new StringBuilder();
        public List<string> Wires = new List<string>();
        // source endpoint xml -> sink endpoint xmls (one wire per source)
        public List<KeyValuePair<string, List<string>>> Flow = new List<KeyValuePair<string, List<string>>>();
        public bool IsFb;
        public Dictionary<string, string> Statics; // auto-declared instances name -> datatype
        public PlcSoftware Plc;
        public Dictionary<string, string> InstanceDbs; // global instance DB -> FB name (created before import if missing)

        public int Next() { return Uid++; }

        public void Connect(string source, string sink)
        {
            foreach (var kv in Flow) if (kv.Key == source) { kv.Value.Add(sink); return; }
            Flow.Add(new KeyValuePair<string, List<string>>(source, new List<string> { sink }));
        }
    }

    static string NameCon(int uid, string pin) { return "<NameCon UId=\"" + uid + "\" Name=\"" + pin + "\" />"; }
    const string PowerRail = "<Powerrail />";

    static string LStr(Dictionary<string, object> d, string k)
    {
        object v;
        if (d == null || !d.TryGetValue(k, out v) || v == null) return null;
        return Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    // Operand -> Access element, returns its UId.
    // "#x" / "#x.y" = local (block interface), "T#5S"/"16#FF"/... = typed constant, TRUE/FALSE, numbers,
    // everything else = global tag or DB member ("DB_Motor1.Run", quotes optional).
    static int Operand(LadNet n, string op, string typeHint)
    {
        if (op == null) throw new Exception("Missing operand.");
        op = op.Trim();
        int uid = n.Next();
        string up = op.ToUpperInvariant();
        if (op.StartsWith("%"))
            throw new Exception("Absolute address " + op + ": create a PLC tag for it (tia_add_tag) and use the tag name.");
        if (op.StartsWith("#"))
        {
            n.Accesses.Append("<Access Scope=\"LocalVariable\" UId=\"" + uid + "\"><Symbol>" + Components(op.Substring(1)) + "</Symbol></Access>");
        }
        else if (op.IndexOf('#') > 0)
        {
            n.Accesses.Append("<Access Scope=\"TypedConstant\" UId=\"" + uid + "\"><Constant><ConstantValue>" + LX(op) + "</ConstantValue></Constant></Access>");
        }
        else if (up == "TRUE" || up == "FALSE")
        {
            n.Accesses.Append("<Access Scope=\"LiteralConstant\" UId=\"" + uid + "\"><Constant><ConstantType>Bool</ConstantType><ConstantValue>" + up + "</ConstantValue></Constant></Access>");
        }
        else if (IsNumber(op))
        {
            string t = typeHint ?? (op.IndexOfAny(new[] { '.', 'e', 'E' }) >= 0 ? "Real" : "Int");
            if ((t == "Real" || t == "LReal") && op.IndexOfAny(new[] { '.', 'e', 'E' }) < 0) op += ".0";
            n.Accesses.Append("<Access Scope=\"LiteralConstant\" UId=\"" + uid + "\"><Constant><ConstantType>" + t + "</ConstantType><ConstantValue>" + op + "</ConstantValue></Constant></Access>");
        }
        else
        {
            n.Accesses.Append("<Access Scope=\"GlobalVariable\" UId=\"" + uid + "\"><Symbol>" + Components(op) + "</Symbol></Access>");
        }
        return uid;
    }

    static string LX(string s) { return System.Security.SecurityElement.Escape(s); }

    static bool IsNumber(string s)
    {
        double d;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
    }

    static string Components(string path)
    {
        var sb = new StringBuilder();
        foreach (string c in path.Split('.')) sb.Append("<Component Name=\"" + LX(c.Trim().Trim('"')) + "\" />");
        return sb.ToString();
    }

    static void Wire(LadNet n, string from, string to) { n.Wires.Add(from + to); }

    static string Ident(int uid) { return "<IdentCon UId=\"" + uid + "\" />"; }

    static readonly Dictionary<string, string> CmpParts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { ">", "Gt" }, { "gt", "Gt" }, { ">=", "Ge" }, { "ge", "Ge" }, { "<", "Lt" }, { "lt", "Lt" },
        { "<=", "Le" }, { "le", "Le" }, { "==", "Eq" }, { "=", "Eq" }, { "eq", "Eq" }, { "<>", "Ne" }, { "!=", "Ne" }, { "ne", "Ne" }
    };

    // Builds the power flow for a logic expression fed from 'src'; returns the output endpoint.
    static string BuildLogic(LadNet n, object expr, string src)
    {
        var d = expr as Dictionary<string, object>;
        if (d == null) throw new Exception("Each logic element must be an object like {\"no\":\"Start_PB\"}.");
        if (d.ContainsKey("no") || d.ContainsKey("nc"))
        {
            bool nc = d.ContainsKey("nc");
            int op = Operand(n, LStr(d, nc ? "nc" : "no"), "Bool");
            int c = n.Next();
            n.Parts.Append(nc ? "<Part Name=\"Contact\" UId=\"" + c + "\"><Negated Name=\"operand\" /></Part>" : "<Part Name=\"Contact\" UId=\"" + c + "\" />");
            n.Connect(src, NameCon(c, "in"));
            Wire(n, Ident(op), NameCon(c, "operand"));
            return NameCon(c, "out");
        }
        if (d.ContainsKey("p") || d.ContainsKey("n"))
        {
            // Edge contacts: pin 'pre' (not 'in'), operand + 'bit' (edge memory bit).
            bool pos = d.ContainsKey("p");
            string mem = LStr(d, "mem");
            if (mem == null) throw new Exception("Edge contact needs \"mem\": a Bool used as edge memory, e.g. \"#EdgeMem1\" (one per edge).");
            int op = Operand(n, LStr(d, pos ? "p" : "n"), "Bool");
            int bit = Operand(n, mem, "Bool");
            int c = n.Next();
            n.Parts.Append("<Part Name=\"" + (pos ? "PContact" : "NContact") + "\" UId=\"" + c + "\" />");
            n.Connect(src, NameCon(c, "pre"));
            Wire(n, Ident(op), NameCon(c, "operand"));
            Wire(n, Ident(bit), NameCon(c, "bit"));
            return NameCon(c, "out");
        }
        if (d.ContainsKey("not"))
        {
            // LAD's NOT contact has no usable SimaticML name ('Not' is the EN/ENO bitwise box), so NOT is
            // applied with De Morgan: NOT no = nc, NOT and = or of NOTs, NOT cmp = inverse compare.
            return BuildLogic(n, Negate(d["not"]), src);
        }
        if (d.ContainsKey("and"))
        {
            string s = src;
            foreach (object e in (IEnumerable)d["and"]) s = BuildLogic(n, e, s);
            return s;
        }
        if (d.ContainsKey("or"))
        {
            var outs = new List<string>();
            foreach (object e in (IEnumerable)d["or"]) outs.Add(BuildLogic(n, e, src));
            if (outs.Count == 1) return outs[0];
            int o = n.Next();
            n.Parts.Append("<Part Name=\"O\" UId=\"" + o + "\"><TemplateValue Name=\"Card\" Type=\"Cardinality\">" + outs.Count + "</TemplateValue></Part>");
            for (int i = 0; i < outs.Count; i++) n.Connect(outs[i], NameCon(o, "in" + (i + 1)));
            return NameCon(o, "out");
        }
        if (d.ContainsKey("cmp"))
        {
            string part;
            if (!CmpParts.TryGetValue(LStr(d, "cmp"), out part)) throw new Exception("cmp must be one of > >= < <= == <>.");
            string type = LStr(d, "type") ?? "Int";
            int in1 = Operand(n, LStr(d, "in1"), type), in2 = Operand(n, LStr(d, "in2"), type);
            int c = n.Next();
            n.Parts.Append("<Part Name=\"" + part + "\" UId=\"" + c + "\"><TemplateValue Name=\"SrcType\" Type=\"Type\">" + type + "</TemplateValue></Part>");
            n.Connect(src, NameCon(c, "pre"));
            Wire(n, Ident(in1), NameCon(c, "in1"));
            Wire(n, Ident(in2), NameCon(c, "in2"));
            return NameCon(c, "out");
        }
        throw new Exception("Unknown logic element: " + string.Join(",", d.Keys) + ". Use no, nc, and, or, cmp.");
    }

    static readonly Dictionary<string, string> CmpInverse = new Dictionary<string, string>
    {
        { "Gt", "<=" }, { "Ge", "<" }, { "Lt", ">=" }, { "Le", ">" }, { "Eq", "<>" }, { "Ne", "==" }
    };

    static object Negate(object expr)
    {
        var d = expr as Dictionary<string, object>;
        if (d == null) throw new Exception("not: expects a logic object.");
        var r = new Dictionary<string, object>();
        if (d.ContainsKey("no")) { r["nc"] = d["no"]; return r; }
        if (d.ContainsKey("nc")) { r["no"] = d["nc"]; return r; }
        if (d.ContainsKey("not")) return d["not"];
        if (d.ContainsKey("and") || d.ContainsKey("or"))
        {
            var list = new List<object>();
            foreach (object e in (IEnumerable)(d.ContainsKey("and") ? d["and"] : d["or"])) list.Add(Negate(e));
            r[d.ContainsKey("and") ? "or" : "and"] = list;
            return r;
        }
        if (d.ContainsKey("cmp"))
        {
            string part;
            if (!CmpParts.TryGetValue(LStr(d, "cmp"), out part)) throw new Exception("cmp must be one of > >= < <= == <>.");
            foreach (var kv in d) r[kv.Key] = kv.Value;
            r["cmp"] = CmpInverse[part];
            return r;
        }
        throw new Exception("not: cannot negate an edge contact (p/n); put the edge result in a Bool first.");
    }

    // Box output that writes a tag (not power flow): operand or OpenCon.
    static void DataOut(LadNet n, int box, string pin, string target)
    {
        if (target == null) { int open = n.Next(); Wire(n, NameCon(box, pin), "<OpenCon UId=\"" + open + "\" />"); return; }
        Wire(n, NameCon(box, pin), Ident(Operand(n, target, null)));
    }

    static void DataIn(LadNet n, int box, string pin, string operand, string typeHint)
    {
        Wire(n, Ident(Operand(n, operand, typeHint)), NameCon(box, pin));
    }

    static void OutCoil(LadNet n, string kind, string operand, string src)
    {
        int op = Operand(n, operand, "Bool");
        int c = n.Next();
        n.Parts.Append("<Part Name=\"" + kind + "\" UId=\"" + c + "\" />");
        n.Connect(src, NameCon(c, "in"));
        Wire(n, Ident(op), NameCon(c, "operand"));
    }

    static void OptionalOut(LadNet n, int box, string pin, string target, bool asCoil)
    {
        if (target == null) { int open = n.Next(); Wire(n, NameCon(box, pin), "<OpenCon UId=\"" + open + "\" />"); return; }
        if (asCoil) { OutCoil(n, "Coil", target, NameCon(box, pin)); return; }
        int op = Operand(n, target, null);
        Wire(n, NameCon(box, pin), Ident(op));
    }

    static string Instance(LadNet n, string name, string datatype)
    {
        if (!n.IsFb) throw new Exception("Timers/counters/edge boxes need an FB (multi-instance). Use type FB.");
        if (name == null) throw new Exception("Timer/counter/edge box needs an instance name, e.g. \"instance\":\"T1\".");
        name = name.TrimStart('#');
        n.Statics[name] = datatype;
        int iu = n.Next();
        return "<Instance Scope=\"LocalVariable\" UId=\"" + iu + "\"><Component Name=\"" + LX(name) + "\" /></Instance>";
    }

    static int NextFreeDbNumber(PlcBlockGroup root)
    {
        var used = new HashSet<int>();
        CollectDbNumbers(root, used);
        int n = 1;
        while (used.Contains(n)) n++;
        return n;
    }

    static void CollectDbNumbers(PlcBlockGroup g, HashSet<int> used)
    {
        foreach (PlcBlock b in g.Blocks) if (b is DataBlock) used.Add(b.Number);
        foreach (PlcBlockUserGroup s in g.Groups) CollectDbNumbers(s, used);
    }

    // Interface of an existing block: (name, section, datatype) for Input/Output/InOut/Return.
    static List<string[]> BlockInterface(PlcBlock blk)
    {
        string path = TempFile("iface.xml");
        try { blk.Export(new FileInfo(path), ExportOptions.None); }
        catch
        {
            // Inconsistent blocks can't be exported: compile it once and retry.
            var c = blk.GetService<Siemens.Engineering.Compiler.ICompilable>();
            if (c != null) c.Compile();
            if (File.Exists(path)) File.Delete(path);
            blk.Export(new FileInfo(path), ExportOptions.None);
        }
        var doc = System.Xml.Linq.XDocument.Load(path);
        try { Directory.Delete(Path.GetDirectoryName(path), true); } catch { }
        var list = new List<string[]>();
        foreach (var sec in doc.Descendants().Where(e => e.Name.LocalName == "Section"))
        {
            string sn = (string)sec.Attribute("Name");
            if (sn != "Input" && sn != "Output" && sn != "InOut" && sn != "Return") continue;
            foreach (var m in sec.Elements().Where(e => e.Name.LocalName == "Member"))
            {
                string dt = (string)m.Attribute("Datatype");
                if (sn == "Return" && string.Equals(dt, "Void", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new[] { (string)m.Attribute("Name"), sn, dt });
            }
        }
        return list;
    }

    // {"call":"FB_Motor", "instance":"#M2" (multi-instance) or "DB_Motor2" (global, created if missing),
    //  "params":{"Start":"Start_PB", "Run":"#M2Run"}}; FC: no instance, Ret_Val via params too.
    static void BuildCall(LadNet n, Dictionary<string, object> o, string src)
    {
        string name = LStr(o, "call");
        PlcBlock blk = FindBlock(n.Plc.BlockGroup, name);
        if (blk == null) throw new Exception("call: block '" + name + "' not found.");
        string btype = blk is FB ? "FB" : blk is FC ? "FC" : null;
        if (btype == null) throw new Exception("call: '" + name + "' is not an FB or FC.");
        var iface = BlockInterface(blk);
        var prm = o.ContainsKey("params") ? o["params"] as Dictionary<string, object> : new Dictionary<string, object>();
        if (prm == null) throw new Exception("call: params must be an object {\"Param\":\"operand\"}.");
        foreach (string k in prm.Keys)
            if (!iface.Any(m => m[0].Equals(k, StringComparison.OrdinalIgnoreCase)))
                throw new Exception("call " + name + ": no parameter '" + k + "'. Parameters: " + string.Join(", ", iface.Select(m => m[0] + " (" + m[1] + " " + m[2] + ")")));

        string inst = "";
        if (btype == "FB")
        {
            string i = LStr(o, "instance");
            if (i == null) throw new Exception("call " + name + ": FB needs \"instance\": \"#Name\" (multi-instance) or a global DB name.");
            int iu = n.Next();
            if (i.StartsWith("#"))
            {
                if (!n.IsFb) throw new Exception("Multi-instance (#" + i.TrimStart('#') + ") needs the calling block to be an FB; use a global DB name instead.");
                n.Statics[i.TrimStart('#')] = "\"" + name + "\"";
                inst = "<Instance Scope=\"LocalVariable\" UId=\"" + iu + "\"><Component Name=\"" + LX(i.TrimStart('#')) + "\" /></Instance>";
            }
            else
            {
                n.InstanceDbs[i.Trim('"')] = name;
                inst = "<Instance Scope=\"GlobalVariable\" UId=\"" + iu + "\"><Component Name=\"" + LX(i.Trim('"')) + "\" /></Instance>";
            }
        }
        int c = n.Next();
        var ci = new StringBuilder("<Call UId=\"" + c + "\"><CallInfo Name=\"" + LX(name) + "\" BlockType=\"" + btype + "\">" + inst);
        foreach (var m in iface) ci.Append("<Parameter Name=\"" + LX(m[0]) + "\" Section=\"" + m[1] + "\" Type=\"" + LX(m[2]) + "\" />");
        ci.Append("</CallInfo></Call>");
        n.Parts.Append(ci.ToString());
        n.Connect(src, NameCon(c, "en"));
        foreach (var m in iface)
        {
            object v = null;
            foreach (var kv in prm) if (kv.Key.Equals(m[0], StringComparison.OrdinalIgnoreCase)) v = kv.Value;
            string val = v == null ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
            if (m[1] == "Input" || m[1] == "InOut")
            {
                if (val != null) DataIn(n, c, m[0], val, m[2].StartsWith("\"") ? null : m[2]);
                else if (btype == "FC" || m[1] == "InOut") throw new Exception("call " + name + ": parameter " + m[0] + " (" + m[1] + ") must be connected.");
            }
            else DataOut(n, c, m[0], val);
        }
    }

    static void BuildOutput(LadNet n, Dictionary<string, object> o, string src)
    {
        if (o.ContainsKey("coil")) { OutCoil(n, "Coil", LStr(o, "coil"), src); return; }
        if (o.ContainsKey("set")) { OutCoil(n, "SCoil", LStr(o, "set"), src); return; }
        if (o.ContainsKey("reset")) { OutCoil(n, "RCoil", LStr(o, "reset"), src); return; }
        if (o.ContainsKey("timer"))
        {
            string kind = LStr(o, "timer").ToUpperInvariant();
            if (kind != "TON" && kind != "TOF" && kind != "TP" && kind != "TONR") throw new Exception("timer must be TON, TOF, TP or TONR.");
            string inst = Instance(n, LStr(o, "instance"), kind + "_TIME");
            int b = n.Next();
            n.Parts.Append("<Part Name=\"" + kind + "\" Version=\"1.0\" UId=\"" + b + "\">" + inst + "<TemplateValue Name=\"time_type\" Type=\"Type\">Time</TemplateValue></Part>");
            n.Connect(src, NameCon(b, "IN"));
            if (kind == "TONR") DataIn(n, b, "R", LStr(o, "reset_by") ?? "FALSE", "Bool");
            DataIn(n, b, "PT", LStr(o, "pt") ?? "T#1S", "Time");
            OptionalOut(n, b, "Q", LStr(o, "q"), true);
            OptionalOut(n, b, "ET", LStr(o, "et"), false);
            return;
        }
        if (o.ContainsKey("counter"))
        {
            string kind = LStr(o, "counter").ToUpperInvariant();
            if (kind != "CTU" && kind != "CTD" && kind != "CTUD") throw new Exception("counter must be CTU, CTD or CTUD.");
            string vt = LStr(o, "type") ?? "Int";
            string inst = Instance(n, LStr(o, "instance"), kind + "_" + vt.ToUpperInvariant());
            int b = n.Next();
            n.Parts.Append("<Part Name=\"" + kind + "\" Version=\"1.0\" UId=\"" + b + "\">" + inst + "<TemplateValue Name=\"value_type\" Type=\"Type\">" + vt + "</TemplateValue></Part>");
            if (kind == "CTU")
            {
                n.Connect(src, NameCon(b, "CU"));
                DataIn(n, b, "R", LStr(o, "reset_by") ?? "FALSE", "Bool");
                DataIn(n, b, "PV", LStr(o, "pv") ?? "1", vt);
                OptionalOut(n, b, "Q", LStr(o, "q"), true);
            }
            else if (kind == "CTD")
            {
                n.Connect(src, NameCon(b, "CD"));
                DataIn(n, b, "LD", LStr(o, "load_by") ?? "FALSE", "Bool");
                DataIn(n, b, "PV", LStr(o, "pv") ?? "1", vt);
                OptionalOut(n, b, "Q", LStr(o, "q"), true);
            }
            else
            {
                if (LStr(o, "down_by") == null) throw new Exception("CTUD needs \"down_by\": the operand that counts down (the network logic counts up).");
                n.Connect(src, NameCon(b, "CU"));
                DataIn(n, b, "CD", LStr(o, "down_by"), "Bool");
                DataIn(n, b, "R", LStr(o, "reset_by") ?? "FALSE", "Bool");
                DataIn(n, b, "LD", LStr(o, "load_by") ?? "FALSE", "Bool");
                DataIn(n, b, "PV", LStr(o, "pv") ?? "1", vt);
                OptionalOut(n, b, "QU", LStr(o, "q"), true);
                OptionalOut(n, b, "QD", LStr(o, "qd"), true);
            }
            OptionalOut(n, b, "CV", LStr(o, "cv"), false);
            return;
        }
        if (o.ContainsKey("sr") || o.ContainsKey("rs"))
        {
            // SR: set dominant by logic, reset pin r1 (reset wins). RS: reset by logic, set pin s1 (set wins).
            bool sr = o.ContainsKey("sr");
            string other = LStr(o, sr ? "reset_by" : "set_by");
            if (other == null) throw new Exception(sr ? "sr needs \"reset_by\" (operand)." : "rs needs \"set_by\" (operand).");
            int b = n.Next();
            n.Parts.Append("<Part Name=\"" + (sr ? "Sr" : "Rs") + "\" UId=\"" + b + "\" />");
            n.Connect(src, NameCon(b, sr ? "s" : "r"));
            DataIn(n, b, sr ? "r1" : "s1", other, "Bool");
            DataIn(n, b, "operand", LStr(o, sr ? "sr" : "rs"), "Bool");
            OptionalOut(n, b, "q", LStr(o, "q"), true);
            return;
        }
        if (o.ContainsKey("edge"))
        {
            // R_TRIG / F_TRIG are EN/ENO boxes: logic -> EN, signal -> CLK, Q is a data output.
            string kind = LStr(o, "edge").ToUpperInvariant();
            if (kind != "R_TRIG" && kind != "F_TRIG") throw new Exception("edge must be R_TRIG or F_TRIG.");
            string inst = Instance(n, LStr(o, "instance"), kind);
            int b = n.Next();
            n.Parts.Append("<Part Name=\"" + kind + "\" Version=\"1.0\" UId=\"" + b + "\">" + inst + "</Part>");
            n.Connect(src, NameCon(b, "en"));
            DataIn(n, b, "CLK", LStr(o, "clk"), "Bool");
            DataOut(n, b, "Q", LStr(o, "q"));
            return;
        }
        if (o.ContainsKey("call")) { BuildCall(n, o, src); return; }
        if (o.ContainsKey("math"))
        {
            string part = LStr(o, "math");
            part = char.ToUpperInvariant(part[0]) + part.Substring(1).ToLowerInvariant();
            if (part != "Add" && part != "Sub" && part != "Mul" && part != "Div") throw new Exception("math must be Add, Sub, Mul or Div.");
            string type = LStr(o, "type") ?? "Int";
            int in1 = Operand(n, LStr(o, "in1"), type), in2 = Operand(n, LStr(o, "in2"), type);
            int outOp = Operand(n, LStr(o, "out"), type);
            int b = n.Next();
            string card = (part == "Add" || part == "Mul") ? "<TemplateValue Name=\"Card\" Type=\"Cardinality\">2</TemplateValue>" : "";
            n.Parts.Append("<Part Name=\"" + part + "\" UId=\"" + b + "\">" + card + "<TemplateValue Name=\"SrcType\" Type=\"Type\">" + type + "</TemplateValue></Part>");
            n.Connect(src, NameCon(b, "en"));
            Wire(n, Ident(in1), NameCon(b, "in1"));
            Wire(n, Ident(in2), NameCon(b, "in2"));
            Wire(n, NameCon(b, "out"), Ident(outOp));
            return;
        }
        if (o.ContainsKey("move"))
        {
            int inOp = Operand(n, LStr(o, "move"), LStr(o, "type"));
            int outOp = Operand(n, LStr(o, "out"), LStr(o, "type"));
            int b = n.Next();
            n.Parts.Append("<Part Name=\"Move\" UId=\"" + b + "\"><TemplateValue Name=\"Card\" Type=\"Cardinality\">1</TemplateValue></Part>");
            n.Connect(src, NameCon(b, "en"));
            Wire(n, Ident(inOp), NameCon(b, "in"));
            Wire(n, NameCon(b, "out1"), Ident(outOp));
            return;
        }
        throw new Exception("Unknown output: " + string.Join(",", o.Keys) + ". Use coil, set, reset, timer, counter, math, move.");
    }

    static string MlTitle(ref int id, string composition, string text)
    {
        return "<MultilingualText ID=\"" + (id++).ToString("X") + "\" CompositionName=\"" + composition + "\"><ObjectList><MultilingualTextItem ID=\"" + (id++).ToString("X") +
               "\" CompositionName=\"Items\"><AttributeList><Culture>en-US</Culture><Text>" + LX(text ?? "") + "</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText>";
    }

    // networks: [{ "title": "...", "logic": <expr>, "outputs": [ <output>, ... ] }]
    // interface: { "Input": [{"name":"x","type":"Bool"}], "Output": [...], "InOut": [...], "Static": [...], "Temp": [...] }
    public static string BuildLad(string plcName, string name, string type, int? number, string group, string comment,
                                  IEnumerable networks, Dictionary<string, object> iface)
    {
        PlcSoftware plc = FindPlc(plcName);
        type = (type ?? "FB").ToUpperInvariant();
        if (type != "FB" && type != "FC") throw new Exception("type must be FB or FC.");
        var statics = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var instanceDbs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var units = new StringBuilder();
        int id = 1, netCount = 0;

        foreach (object no in networks)
        {
            var nd = no as Dictionary<string, object>;
            if (nd == null) throw new Exception("Each network must be an object.");
            var n = new LadNet { IsFb = type == "FB", Statics = statics, Plc = plc, InstanceDbs = instanceDbs };
            object logic; nd.TryGetValue("logic", out logic);
            string signal = logic == null ? PowerRail : BuildLogic(n, logic, PowerRail);
            object outs; nd.TryGetValue("outputs", out outs);
            if (outs == null || !(outs is IEnumerable)) throw new Exception("Network " + (netCount + 1) + ": outputs is required (array).");
            foreach (object o in (IEnumerable)outs)
            {
                var od = o as Dictionary<string, object>;
                if (od == null) throw new Exception("Each output must be an object.");
                BuildOutput(n, od, signal);
            }
            var wires = new StringBuilder();
            foreach (var kv in n.Flow) wires.Append("<Wire UId=\"" + n.Next() + "\">" + kv.Key + string.Concat(kv.Value) + "</Wire>");
            foreach (string w in n.Wires) wires.Append("<Wire UId=\"" + n.Next() + "\">" + w + "</Wire>");
            netCount++;
            units.Append("<SW.Blocks.CompileUnit ID=\"" + (id++).ToString("X") + "\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource>" +
                         "<FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5\"><Parts>" + n.Accesses + n.Parts + "</Parts><Wires>" + wires +
                         "</Wires></FlgNet></NetworkSource><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList>" +
                         MlTitle(ref id, "Comment", LStr(nd, "comment")) + MlTitle(ref id, "Title", LStr(nd, "title")) + "</ObjectList></SW.Blocks.CompileUnit>");
        }
        if (netCount == 0) throw new Exception("networks is empty.");

        // Interface
        var sections = new StringBuilder();
        foreach (string sec in type == "FB" ? new[] { "Input", "Output", "InOut", "Static", "Temp", "Constant" } : new[] { "Input", "Output", "InOut", "Temp", "Constant", "Return" })
        {
            var members = new StringBuilder();
            var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            object list;
            if (iface != null && iface.TryGetValue(sec, out list) && list is IEnumerable)
                foreach (object m in (IEnumerable)list)
                {
                    var md = m as Dictionary<string, object>;
                    string mn = LStr(md, "name"), mt = LStr(md, "type");
                    if (mn == null || mt == null) throw new Exception("Interface members need name and type.");
                    declared.Add(mn);
                    members.Append("<Member Name=\"" + LX(mn) + "\" Datatype=\"" + LX(mt) + "\" />");
                }
            if (sec == "Static")
                foreach (var kv in statics)
                    if (!declared.Contains(kv.Key))
                        members.Append("<Member Name=\"" + LX(kv.Key) + "\" Datatype=\"" + LX(kv.Value) + "\"" + (kv.Value.StartsWith("\"") ? "" : " Version=\"1.0\"") + " />");
            if (sec == "Return") members.Append("<Member Name=\"Ret_Val\" Datatype=\"Void\" />");
            sections.Append(members.Length == 0 ? "<Section Name=\"" + sec + "\" />" : "<Section Name=\"" + sec + "\">" + members + "</Section>");
        }

        string xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V21\" /><SW.Blocks." + type + " ID=\"0\"><AttributeList>" +
                     (number.HasValue ? "<AutoNumber>false</AutoNumber>" : "<AutoNumber>true</AutoNumber>") +
                     "<Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\">" + sections + "</Sections></Interface>" +
                     "<MemoryLayout>Optimized</MemoryLayout><Name>" + LX(name) + "</Name><Namespace />" +
                     (number.HasValue ? "<Number>" + number.Value + "</Number>" : "") +
                     "<ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList>" +
                     MlTitle(ref id, "Comment", comment) + units + MlTitle(ref id, "Title", name) +
                     "</ObjectList></SW.Blocks." + type + "></Document>";

        string path = TempFile("lad.xml");
        File.WriteAllText(path, xml, new UTF8Encoding(true));
        PlcBlockGroup g = string.IsNullOrEmpty(group) ? (PlcBlockGroup)plc.BlockGroup : FindGroup(plc, group, true);
        var createdDbs = new List<string>();
        foreach (var kv in instanceDbs)
            if (FindBlock(plc.BlockGroup, kv.Key) == null)
            {
                // CreateInstanceDB(name, true, 0, fb) leaves the DB with the invalid number 0 -> pick a free number.
                g.Blocks.CreateInstanceDB(kv.Key, false, NextFreeDbNumber(plc.BlockGroup), kv.Value);
                createdDbs.Add(kv.Key + " (" + kv.Value + ")");
            }
        var imported = g.Blocks.Import(new FileInfo(path), ImportOptions.Override);
        try { Directory.Delete(Path.GetDirectoryName(path), true); } catch { }
        return "Built LAD " + type + " " + string.Join(", ", imported.Select(b => b.Name)) + " with " + netCount + " network(s)" +
               (statics.Count > 0 ? ", instances: " + string.Join(", ", statics.Select(kv => kv.Key + ":" + kv.Value)) : "") +
               (createdDbs.Count > 0 ? ", created instance DBs: " + string.Join(", ", createdDbs) : "") +
               (string.IsNullOrEmpty(group) ? "" : " in group " + group) + ". Not saved yet. Run tia_compile to check it." +
               (type == "FB" ? " Call it from an OB with an instance DB to run it." : "");
    }
}
