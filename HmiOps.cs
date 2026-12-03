// HMI operations (WinCC Unified via its object API; classic Comfort/Advanced via SimaticML import).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.HmiTags;
using Siemens.Engineering.HmiUnified.UI.Base;
using Siemens.Engineering.HmiUnified.UI.Dynamization;
using Siemens.Engineering.HmiUnified.UI.Dynamization.Tag;
using Siemens.Engineering.HmiUnified.UI.Enum;
using Siemens.Engineering.HmiUnified.UI.Screens;
using Siemens.Engineering.HmiUnified.UI.Widgets;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.CommunicationConnections;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;

class HmiEntry
{
    public Device Device;
    public DeviceItem Item;
    public HmiSoftware Unified;   // WinCC Unified
    public HmiTarget Classic;     // WinCC Basic/Comfort/Advanced
    public string Name { get { return Unified != null ? Unified.Name : Classic.Name; } }
    public string Kind { get { return Unified != null ? "Unified" : "Comfort/Advanced"; } }
}

static partial class Hmi
{
    // ---------- lookup ----------

    static void CollectHmis(Device d, DeviceItemComposition items, List<HmiEntry> found)
    {
        foreach (DeviceItem it in items)
        {
            SoftwareContainer sc = it.GetService<SoftwareContainer>();
            if (sc != null && sc.Software is HmiSoftware) found.Add(new HmiEntry { Device = d, Item = it, Unified = (HmiSoftware)sc.Software });
            else if (sc != null && sc.Software is HmiTarget) found.Add(new HmiEntry { Device = d, Item = it, Classic = (HmiTarget)sc.Software });
            CollectHmis(d, it.DeviceItems, found);
        }
    }

    public static List<string> Names() { return AllHmis().Select(h => h.Device.Name).ToList(); }

    static List<HmiEntry> AllHmis()
    {
        var found = new List<HmiEntry>();
        foreach (Device d in Tia.Devices()) CollectHmis(d, d.DeviceItems, found);
        return found;
    }

    static HmiEntry Find(string name)
    {
        var all = AllHmis();
        if (all.Count == 0) throw new Exception("The project has no HMI. Add one with tia_add_device (search the catalog for e.g. 'MTP700 Unified' or 'TP700 Comfort').");
        if (name == null)
        {
            if (all.Count == 1) return all[0];
            throw new Exception("Several HMIs, pass hmi: " + string.Join(", ", all.Select(h => h.Device.Name)));
        }
        foreach (HmiEntry h in all)
            if (string.Equals(h.Device.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))
                return h;
        throw new Exception("HMI '" + name + "' not found. HMIs: " + string.Join(", ", all.Select(h => h.Device.Name)));
    }

    static HmiSoftware RequireUnified(HmiEntry h)
    {
        if (h.Unified == null) throw new Exception(h.Device.Name + " is a Comfort/Advanced panel; use the hmi_comfort_* tools for it.");
        return h.Unified;
    }

    static HmiTarget RequireClassic(HmiEntry h)
    {
        if (h.Classic == null) throw new Exception(h.Device.Name + " is a Unified panel; use the Unified hmi_* tools for it.");
        return h.Classic;
    }

    // ---------- connection (integrated, works for Unified and Comfort) ----------

    static CommunicationManagement RuntimeCommManagement(HmiEntry h)
    {
        return h.Item.GetService<CommunicationManagement>();
    }

    static List<Siemens.Engineering.HW.CommunicationConnections.HmiConnection> IntegratedConnections(HmiEntry h)
    {
        var list = new List<Siemens.Engineering.HW.CommunicationConnections.HmiConnection>();
        CommunicationManagement cm = RuntimeCommManagement(h);
        if (cm == null) return list;
        foreach (Connection c in cm.Connections)
        {
            var hc = c as Siemens.Engineering.HW.CommunicationConnections.HmiConnection;
            if (hc != null) list.Add(hc);
        }
        return list;
    }

    static string DefaultConnection(HmiEntry h)
    {
        var conns = IntegratedConnections(h);
        if (conns.Count == 1) return conns[0].LocalConnectionName;
        if (conns.Count == 0) throw new Exception(h.Device.Name + " has no PLC connection yet. Call hmi_connect_plc first.");
        throw new Exception("Several connections, pass connection: " + string.Join(", ", conns.Select(c => c.LocalConnectionName)));
    }

    public static string ConnectPlc(string hmiName, string plcName)
    {
        HmiEntry h = Find(hmiName);
        KeyValuePair<Device, PlcSoftware> plc = Tia.PlcPair(plcName);
        DeviceItem cpu = Tia.CpuItem(plc.Key);
        Node plcNode = Tia.EthernetNode(plc.Key);
        Node hmiNode = Tia.EthernetNode(h.Device);

        if (plcNode.ConnectedSubnet == null) throw new Exception(plc.Key.Name + " is not connected to a subnet. Use tia_set_network with subnet first.");
        if (hmiNode.ConnectedSubnet == null) hmiNode.ConnectToSubnet(plcNode.ConnectedSubnet);
        else if (hmiNode.ConnectedSubnet.Name != plcNode.ConnectedSubnet.Name)
            throw new Exception(h.Device.Name + " is on subnet " + hmiNode.ConnectedSubnet.Name + " but " + plc.Key.Name + " is on " + plcNode.ConnectedSubnet.Name + ".");

        foreach (var existing in IntegratedConnections(h))
            if (existing.PartnerTarget != null && existing.PartnerTarget.Name == cpu.Name)
                return "Already connected: " + existing.LocalConnectionName + " (" + h.Device.Name + " <-> " + plc.Key.Name + ").";

        // HMI connections live on the HMI runtime item (the one holding the HMI software), partner = PLC CPU item.
        CommunicationManagement cm = RuntimeCommManagement(h);
        if (cm == null) throw new Exception("No connection management on " + h.Device.Name);
        var conn = cm.Connections.Create<Siemens.Engineering.HW.CommunicationConnections.HmiConnection>(hmiNode, cpu, plcNode);
        return "Created HMI connection " + conn.LocalConnectionName + ": " + h.Device.Name + " (" + conn.LocalAddress + ") <-> " +
               plc.Key.Name + " (" + conn.PartnerAddress + "). Not saved yet.";
    }

    // ---------- overview ----------

    public static string Tree(string hmiName)
    {
        var sb = new StringBuilder();
        foreach (HmiEntry h in hmiName == null ? AllHmis() : new List<HmiEntry> { Find(hmiName) })
        {
            sb.AppendLine("HMI: " + h.Device.Name + " [" + h.Kind + "] software " + h.Name);
            foreach (var c in IntegratedConnections(h))
                sb.AppendLine("  Connection: " + c.LocalConnectionName + " -> " + (c.PartnerTarget != null ? c.PartnerTarget.Name : "?") + " " + c.PartnerAddress);
            if (h.Unified != null)
            {
                sb.AppendLine("  Start screen: " + (string.IsNullOrEmpty(h.Unified.RuntimeSettings.StartScreen) ? "(none)" : h.Unified.RuntimeSettings.StartScreen));
                foreach (HmiScreen s in h.Unified.Screens)
                {
                    sb.AppendLine("  Screen: " + s.Name + " (" + s.Width + "x" + s.Height + ")");
                    foreach (HmiScreenItemBase it in s.ScreenItems)
                        sb.AppendLine("    " + it.GetType().Name.Replace("Hmi", "") + " " + it.Name + Geometry(it));
                }
                foreach (HmiTag t in h.Unified.Tags)
                    sb.AppendLine("  Tag: " + t.Name + " | " + t.DataType + " | " + (string.IsNullOrEmpty(t.PlcTag) ? "internal" : t.Connection + ": " + t.PlcTag));
            }
            else
            {
                foreach (Siemens.Engineering.Hmi.Screen.Screen s in h.Classic.ScreenFolder.Screens)
                    sb.AppendLine("  Screen: " + s.Name);
                foreach (Siemens.Engineering.Hmi.Tag.TagTable tt in h.Classic.TagFolder.TagTables)
                {
                    sb.AppendLine("  Tag table: " + tt.Name + " (" + tt.Tags.Count + " tags)");
                    foreach (Siemens.Engineering.Hmi.Tag.Tag t in tt.Tags) sb.AppendLine("    " + t.Name);
                }
            }
        }
        return sb.Length == 0 ? "No HMIs in the project." : sb.ToString();
    }

    static string Geometry(object item)
    {
        object l = Prop(item, "Left"), t = Prop(item, "Top"), w = Prop(item, "Width"), h = Prop(item, "Height");
        if (l != null) return " @(" + l + "," + t + ") " + w + "x" + h;
        object cx = Prop(item, "CenterX"), cy = Prop(item, "CenterY"), r = Prop(item, "Radius");
        if (cx != null) return " center(" + cx + "," + cy + ") r=" + r;
        return "";
    }

    static object Prop(object o, string name)
    {
        PropertyInfo p = o.GetType().GetProperty(name);
        if (p == null) return null;
        try { return p.GetValue(o, null); } catch { return null; }
    }

    // ---------- Unified tags ----------

    public static string AddTag(string hmiName, string name, string plcTag, string connection, string table, string dataType)
    {
        HmiEntry h = Find(hmiName);
        if (h.Classic != null) return ComfortAddTags(h, new[] { new ComfortTag { Name = name, PlcTag = plcTag, DataType = dataType } }, connection, table);
        HmiSoftware hmi = h.Unified;

        if (table != null && hmi.TagTables.Find(table) == null) hmi.TagTables.Create(table);
        HmiTag tag = hmi.Tags.Find(name);
        bool created = tag == null;
        if (tag == null) tag = table != null ? hmi.Tags.Create(name, table) : hmi.Tags.Create(name);
        if (plcTag != null)
        {
            tag.Connection = connection ?? DefaultConnection(h);
            tag.PlcTag = plcTag;
        }
        else if (dataType != null)
        {
            tag.DataType = dataType;
        }
        return (created ? "Created" : "Updated") + " HMI tag " + tag.Name + " | " + tag.DataType + " | " +
               (string.IsNullOrEmpty(tag.PlcTag) ? "internal" : tag.Connection + ": " + tag.PlcTag) + ". Not saved yet.";
    }

    // ---------- Unified screens ----------

    static readonly Dictionary<string, string> ItemTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "button", "HmiButton" }, { "iofield", "HmiIOField" }, { "io_field", "HmiIOField" }, { "text", "HmiText" },
        { "circle", "HmiCircle" }, { "rectangle", "HmiRectangle" }, { "ellipse", "HmiEllipse" }, { "line", "HmiLine" },
        { "bar", "HmiBar" }, { "gauge", "HmiGauge" }, { "slider", "HmiSlider" }, { "toggle", "HmiToggleSwitch" },
        { "toggleswitch", "HmiToggleSwitch" }, { "clock", "HmiClock" }, { "alarm_control", "HmiAlarmControl" },
        { "trend_control", "HmiTrendControl" }, { "symbolic_iofield", "HmiSymbolicIOField" }, { "checkbox", "HmiCheckBoxGroup" },
        { "graphic", "HmiGraphicView" }, { "textbox", "HmiTextBox" }, { "listbox", "HmiListBox" },
    };

    static Type[] _unifiedTypes;
    static Type UnifiedType(string className)
    {
        if (_unifiedTypes == null)
        {
            Assembly a = typeof(HmiSoftware).Assembly;
            try { _unifiedTypes = a.GetExportedTypes(); }
            catch (ReflectionTypeLoadException e) { _unifiedTypes = e.Types.Where(t => t != null).ToArray(); }
        }
        return _unifiedTypes.FirstOrDefault(t => t.Name == className && t.IsClass && !t.IsAbstract && t.Namespace != null && t.Namespace.Contains(".UI."));
    }

    static HmiScreen FindScreen(HmiSoftware hmi, string name)
    {
        HmiScreen s = hmi.Screens.Find(name);
        if (s == null) throw new Exception("Screen '" + name + "' not found. Screens: " + string.Join(", ", hmi.Screens.Select(x => x.Name)));
        return s;
    }

    public static string CreateScreen(string hmiName, string name, int? width, int? height, string backColor, bool startScreen)
    {
        HmiEntry h = Find(hmiName);
        HmiSoftware hmi = RequireUnified(h);
        HmiScreen s = hmi.Screens.Find(name) ?? hmi.Screens.Create(name);
        if (width.HasValue) s.Width = (uint)width.Value;
        if (height.HasValue) s.Height = (uint)height.Value;
        if (backColor != null) s.BackColor = ParseColor(backColor);
        // The first screen becomes the start screen automatically, otherwise runtime opens blank.
        bool makeStart = startScreen || string.IsNullOrEmpty(hmi.RuntimeSettings.StartScreen);
        if (makeStart) hmi.RuntimeSettings.StartScreen = s.Name;
        return "Screen " + s.Name + " (" + s.Width + "x" + s.Height + ") on " + h.Device.Name +
               (makeStart ? ", set as start screen" : "") + ". Not saved yet.";
    }

    static string UnifiedText(string text)
    {
        if (text.TrimStart().StartsWith("<body>")) return text;
        string esc = System.Security.SecurityElement.Escape(text);
        return "<body><p>" + esc + "</p></body>";
    }

    static void SetText(object item, string propName, string text)
    {
        var mt = Prop(item, propName) as MultilingualText;
        if (mt == null) throw new Exception(item.GetType().Name + " has no " + propName + ".");
        foreach (MultilingualTextItem i in mt.Items) i.Text = UnifiedText(text);
    }

    static void SetScript(object eventHandlers, string eventName, string code)
    {
        MethodInfo create = eventHandlers.GetType().GetMethod("Create");
        MethodInfo find = eventHandlers.GetType().GetMethod("Find");
        Type evType = create.GetParameters()[0].ParameterType;
        object ev = Enum.Parse(evType, eventName, true);
        object handler = find.Invoke(eventHandlers, new[] { ev }) ?? create.Invoke(eventHandlers, new[] { ev });
        object script = Prop(handler, "Script");
        script.GetType().GetProperty("ScriptCode").SetValue(script, code, null);
    }

    static string JsString(string s) { return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }

    public static string AddItem(string hmiName, string screenName, string type, string name, int left, int top, int width, int height,
                                 string text, string tag, string colorTag, string onColor, string offColor,
                                 string pressTag, string toggleTag, string gotoScreen, string onClickScript,
                                 Dictionary<string, object> properties, double? min, double? max)
    {
        return AddItem(hmiName, screenName, type, name, left, top, width, height, text, tag, colorTag, onColor, offColor,
                       pressTag, toggleTag, gotoScreen, onClickScript, properties, min, max, null, null, null);
    }

    public static string AddItem(string hmiName, string screenName, string type, string name, int left, int top, int width, int height,
                                 string text, string tag, string colorTag, string onColor, string offColor,
                                 string pressTag, string toggleTag, string gotoScreen, string onClickScript,
                                 Dictionary<string, object> properties, double? min, double? max,
                                 string visibleTag, string enableTag, string trendTags)
    {
        HmiEntry h = Find(hmiName);
        HmiSoftware hmi = RequireUnified(h);
        HmiScreen screen = FindScreen(hmi, screenName);
        if (properties != null) foreach (var kv in properties) CheckResourceList(hmi, kv.Key, kv.Value);   // before the item exists

        string className;
        if (!ItemTypes.TryGetValue(type, out className)) className = type.StartsWith("Hmi") ? type : "Hmi" + type;
        Type t = UnifiedType(className);
        if (t == null) throw new Exception("Unknown item type '" + type + "'. Known: " + string.Join(", ", ItemTypes.Keys));

        if (screen.ScreenItems.Find(name) != null) throw new Exception("Screen item '" + name + "' already exists on " + screen.Name);
        MethodInfo create = screen.ScreenItems.GetType().GetMethods()
            .First(m => m.Name == "Create" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1)
            .MakeGenericMethod(t);
        object item = create.Invoke(screen.ScreenItems, new object[] { name });

        var notes = new List<string>();
        // geometry
        if (t.GetProperty("Left") != null)
        {
            SetProp(item, "Left", left); SetProp(item, "Top", top);
            if (t.GetProperty("Width") != null && t.GetProperty("Width").CanWrite) SetProp(item, "Width", width);
            if (t.GetProperty("Height") != null && t.GetProperty("Height").CanWrite) SetProp(item, "Height", height);
        }
        else if (t.GetProperty("CenterX") != null)
        {
            SetProp(item, "CenterX", left + width / 2); SetProp(item, "CenterY", top + height / 2);
            if (t.GetProperty("Radius") != null) SetProp(item, "Radius", Math.Min(width, height) / 2);
            if (t.GetProperty("RadiusX") != null) { SetProp(item, "RadiusX", width / 2); SetProp(item, "RadiusY", height / 2); }
        }

        if (text != null) SetText(item, "Text", text);

        DynamizationBaseComposition dyns = Prop(item, "Dynamizations") as DynamizationBaseComposition;
        if (tag != null)
        {
            string prop = t.GetProperty("ProcessValue") != null ? "ProcessValue" : t.GetProperty("Value") != null ? "Value" : null;
            if (prop == null) throw new Exception(className + " has no ProcessValue to bind a tag to.");
            TagDynamization d = dyns.Create<TagDynamization>(prop);
            d.Tag = tag;
            notes.Add(prop + " <- " + tag);
        }
        if (colorTag != null)
        {
            // Script dynamization (not a mapping table: an unconfigured mapping table crashed TIA V21).
            var sd = dyns.Create<Siemens.Engineering.HmiUnified.UI.Dynamization.Script.ScriptDynamization>("BackColor");
            sd.ScriptCode = "return Tags(" + JsString(colorTag) + ").Read() ? " + ArgbHex(onColor ?? "#00C000") + " : " + ArgbHex(offColor ?? "#808080") + ";";
            PropertyInfo tp = sd.Trigger.GetType().GetProperty("Type");
            tp.SetValue(sd.Trigger, Enum.Parse(tp.PropertyType, "AutomaticTags"), null);
            notes.Add("BackColor <- " + colorTag + " (0=" + (offColor ?? "#808080") + ", 1=" + (onColor ?? "#00C000") + ")");
        }
        // Visible / Enabled by a Bool tag (script dynamization, same approach as BackColor). Prefix '!' to invert.
        foreach (var vk in new[] { new[] { "Visible", visibleTag }, new[] { "Enabled", enableTag } })
        {
            if (vk[1] == null) continue;
            if (t.GetProperty(vk[0]) == null) throw new Exception(className + " has no " + vk[0] + " property.");
            bool inv = vk[1].StartsWith("!");
            string tn = vk[1].TrimStart('!');
            var sd = dyns.Create<Siemens.Engineering.HmiUnified.UI.Dynamization.Script.ScriptDynamization>(vk[0]);
            sd.ScriptCode = "return " + (inv ? "!" : "") + "Boolean(Tags(" + JsString(tn) + ").Read());";
            PropertyInfo tp = sd.Trigger.GetType().GetProperty("Type");
            tp.SetValue(sd.Trigger, Enum.Parse(tp.PropertyType, "AutomaticTags"), null);
            notes.Add(vk[0] + " <- " + vk[1]);
        }
        // Trend control: one trend per tag ("Speed,Level").
        if (trendTags != null)
        {
            var tc = item as Siemens.Engineering.HmiUnified.UI.Controls.HmiTrendControl;
            if (tc == null) throw new Exception("trend_tags only applies to type trend_control.");
            object area = tc.TrendAreas.Count > 0 ? (object)tc.TrendAreas[0] : CreateByName(tc.TrendAreas, "TrendArea_1");
            object trends = Prop(area, "Trends");
            foreach (string tagName in trendTags.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                // HmiTrendPartComposition.Create() takes no name (V21).
                MethodInfo create0 = trends.GetType().GetMethod("Create", Type.EmptyTypes);
                object trend = create0 != null ? create0.Invoke(trends, null) : CreateByName(trends, tagName.Trim());
                object ds = Prop(trend, "DataSourceY");
                ds.GetType().GetProperty("Source").SetValue(ds, tagName.Trim(), null);
                notes.Add("trend " + tagName.Trim());
            }
        }

        object events = Prop(item, "EventHandlers");
        if (pressTag != null)
        {
            SetScript(events, "Down", "Tags(" + JsString(pressTag) + ").Write(true);");
            SetScript(events, "Up", "Tags(" + JsString(pressTag) + ").Write(false);");
            notes.Add("momentary " + pressTag);
        }
        if (toggleTag != null)
        {
            SetScript(events, "Up", "let t = Tags(" + JsString(toggleTag) + ");\nt.Write(!t.Read());");
            notes.Add("toggles " + toggleTag);
        }
        if (gotoScreen != null)
        {
            SetScript(events, "Up", "HMIRuntime.UI.SysFct.ChangeScreen(" + JsString(gotoScreen) + ", \"~\");");
            notes.Add("goes to " + gotoScreen);
        }
        if (onClickScript != null)
        {
            SetScript(events, "Up", onClickScript);
            notes.Add("custom Up script");
        }

        if (min.HasValue || max.HasValue)
        {
            SetRange(item, min, max);
            notes.Add("range " + min + ".." + max);
        }
        if (properties != null)
            foreach (var kv in properties)
            {
                SetPath(item, kv.Key, kv.Value);
                notes.Add(kv.Key + "=" + kv.Value);
            }

        return "Added " + className.Replace("Hmi", "") + " " + name + " to " + screen.Name + Geometry(item) +
               (notes.Count > 0 ? " | " + string.Join("; ", notes) : "") + ". Not saved yet.";
    }

    static object CreateByName(object composition, string name)
    {
        MethodInfo m = composition.GetType().GetMethods().FirstOrDefault(x => x.Name == "Create" && !x.IsGenericMethodDefinition &&
                                                                              x.GetParameters().Length == 1 && x.GetParameters()[0].ParameterType == typeof(string));
        if (m == null) throw new Exception(composition.GetType().Name + " has no Create(name).");
        return m.Invoke(composition, new object[] { name });
    }

    // ---------- Unified alarms ----------
    // kind discrete: tag = Bool (or Word + bit); analog: tag + condition (>, >=, <, <=, ==, <>) + value.
    public static string AddAlarm(string hmiName, string kind, string name, string tag, int? bit, string text,
                                  string alarmClass, string condition, double? value)
    {
        HmiSoftware hmi = RequireUnified(Find(hmiName));
        kind = (kind ?? "discrete").ToLowerInvariant();
        if (hmi.Tags.Find(tag) == null) throw new Exception("HMI tag '" + tag + "' not found (hmi_add_tag first).");
        string cls = alarmClass ?? "Alarm";
        if (hmi.AlarmClasses.Find(cls) == null)
            throw new Exception("Alarm class '" + cls + "' not found. Classes: " + string.Join(", ", hmi.AlarmClasses.Select(c => c.Name)));
        Siemens.Engineering.HmiUnified.HmiAlarm.HmiAlarmCommon.AlarmBase alarm;
        if (kind == "discrete")
        {
            var a = hmi.DiscreteAlarms.Find(name) ?? hmi.DiscreteAlarms.Create(name);
            a.RaisedStateTag = tag;
            a.RaisedStateTagBitNumber = (uint)(bit ?? 0);
            alarm = a;
        }
        else if (kind == "analog")
        {
            var a = hmi.AnalogAlarms.Find(name) ?? hmi.AnalogAlarms.Create(name);
            a.RaisedStateTag = tag;
            var map = new Dictionary<string, string> { { ">", "UpperLimit" }, { ">=", "UpperLimitOrEqual" }, { "<", "LowerLimit" }, { "<=", "LowerLimitOrEqual" }, { "==", "Equal" }, { "<>", "NotEqual" } };
            string cond;
            if (!map.TryGetValue(condition ?? ">", out cond)) throw new Exception("condition must be > >= < <= == <>.");
            a.Condition = (Siemens.Engineering.HmiUnified.HmiAlarm.HmiAlarmCommon.HmiAlarmCondition)Enum.Parse(typeof(Siemens.Engineering.HmiUnified.HmiAlarm.HmiAlarmCommon.HmiAlarmCondition), cond);
            a.ConditionValue = value ?? 0.0;
            alarm = a;
        }
        else throw new Exception("kind must be discrete or analog.");
        alarm.AlarmClass = cls;
        foreach (MultilingualTextItem i in alarm.EventText.Items) i.Text = UnifiedText(text ?? name);
        return "Alarm " + name + " (" + kind + ", class " + cls + ") on " + tag + (kind == "discrete" ? " bit " + (bit ?? 0) : " " + condition + " " + value) + ". Not saved yet.";
    }

    static string ArgbHex(string color)
    {
        return "0x" + ((uint)ParseColor(color).ToArgb()).ToString("X8");
    }

    static Color ParseColor(string s)
    {
        s = s.Trim();
        if (s.StartsWith("#"))
        {
            string hex = s.Substring(1);
            if (hex.Length == 6) hex = "FF" + hex;
            return Color.FromArgb(int.Parse(hex, NumberStyles.HexNumber));
        }
        Color named = Color.FromName(s);
        if (named.IsKnownColor) return named;
        throw new Exception("Bad color '" + s + "'. Use #RRGGBB or a name like Green.");
    }

    // Supports dotted paths into sub-parts, e.g. "StraightScale.EndValue" or "Font.Size".
    // TIA accepts any name for ResourceList (symbolic I/O field text list) without complaint -> check it here.
    static void CheckResourceList(HmiSoftware hmi, string path, object value)
    {
        if (!string.Equals(path, "ResourceList", StringComparison.OrdinalIgnoreCase)) return;
        string n = Convert.ToString(value);
        if (string.IsNullOrEmpty(n) || hmi.HmiTextLists.Find(n) != null || hmi.HmiGraphicLists.Find(n) != null) return;
        throw new Exception("No text or graphic list named '" + n + "'. Text lists: " +
                            string.Join(", ", hmi.HmiTextLists.Select(x => x.Name)) + " (create one with hmi_text_list).");
    }

    static void SetPath(object o, string path, object value)
    {
        string[] parts = path.Split('.');
        for (int i = 0; i < parts.Length - 1; i++)
        {
            object next = Prop(o, parts[i]);
            if (next == null) throw new Exception(o.GetType().Name + " has no part " + parts[i] + ".");
            o = next;
        }
        SetProp(o, parts[parts.Length - 1], value);
    }

    static void SetRange(object item, double? min, double? max)
    {
        foreach (string part in new[] { "StraightScale", "CurvedScale" })
        {
            object scale = Prop(item, part);
            if (scale == null) continue;
            if (min.HasValue) SetProp(scale, "BeginValue", min.Value);
            if (max.HasValue) SetProp(scale, "EndValue", max.Value);
            return;
        }
        if (min.HasValue) SetProp(item, "MinimumValue", min.Value);
        if (max.HasValue) SetProp(item, "MaximumValue", max.Value);
    }

    public static string SetProperties(string hmiName, string screenName, string itemName, Dictionary<string, object> properties, double? min, double? max)
    {
        return SetProperties(hmiName, screenName, itemName, properties, min, max, null);
    }

    // scripts: {"Left": "return 28 + Tags('Pos').Read() * 7.2;"} -> ScriptDynamization on that property,
    // triggered by the tags it reads (AutomaticTags). An existing dynamization on the property is replaced.
    public static string SetProperties(string hmiName, string screenName, string itemName, Dictionary<string, object> properties, double? min, double? max, Dictionary<string, object> scripts)
    {
        HmiSoftware hmi = RequireUnified(Find(hmiName));
        HmiScreen screen = FindScreen(hmi, screenName);
        object item = screen.ScreenItems.Find(itemName);
        if (item == null) throw new Exception("Item '" + itemName + "' not found on " + screenName);
        var done = new List<string>();
        if (min.HasValue || max.HasValue) { SetRange(item, min, max); done.Add("range " + min + ".." + max); }
        if (properties != null)
            foreach (var kv in properties) { CheckResourceList(hmi, kv.Key, kv.Value); SetPath(item, kv.Key, kv.Value); done.Add(kv.Key + "=" + kv.Value); }
        if (scripts != null && scripts.Count > 0)
        {
            DynamizationBaseComposition dyns = Prop(item, "Dynamizations") as DynamizationBaseComposition;
            foreach (var kv in scripts)
            {
                if (item.GetType().GetProperty(kv.Key) == null) throw new Exception(item.GetType().Name + " has no property " + kv.Key + ".");
                foreach (object old in dyns.Cast<object>().ToList())
                {
                    PropertyInfo pn = old.GetType().GetProperty("PropertyName");
                    if (pn != null && string.Equals(Convert.ToString(pn.GetValue(old, null)), kv.Key, StringComparison.OrdinalIgnoreCase))
                        old.GetType().GetMethod("Delete").Invoke(old, null);
                }
                var sd = dyns.Create<Siemens.Engineering.HmiUnified.UI.Dynamization.Script.ScriptDynamization>(kv.Key);
                sd.ScriptCode = Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                PropertyInfo tp = sd.Trigger.GetType().GetProperty("Type");
                tp.SetValue(sd.Trigger, Enum.Parse(tp.PropertyType, "AutomaticTags"), null);
                done.Add(kv.Key + " <- script");
            }
        }
        return "Updated " + screenName + "/" + itemName + ": " + string.Join("; ", done) + ". Not saved yet.";
    }

    static void SetProp(object o, string name, object value)
    {
        PropertyInfo p = o.GetType().GetProperty(name);
        if (p == null || !p.CanWrite) throw new Exception(o.GetType().Name + " has no writable property " + name + ".");
        Type pt = p.PropertyType;
        object v = value;
        if (value is Color || pt.IsInstanceOfType(value)) v = value;
        else if (pt == typeof(Color)) v = ParseColor(Convert.ToString(value, CultureInfo.InvariantCulture));
        else if (pt.IsEnum) v = Enum.Parse(pt, Convert.ToString(value, CultureInfo.InvariantCulture), true);
        else if (pt == typeof(bool)) v = Convert.ToBoolean(value, CultureInfo.InvariantCulture);
        else v = Convert.ChangeType(value, pt, CultureInfo.InvariantCulture);
        p.SetValue(o, v, null);
    }

    public static string Delete(string hmiName, string kind, string name)
    {
        HmiEntry h = Find(hmiName);
        HmiSoftware hmi = RequireUnified(h);
        switch ((kind ?? "").ToLowerInvariant())
        {
            case "screen": FindScreen(hmi, name).Delete(); break;
            case "item":
            {
                string[] parts = name.Split('/');
                if (parts.Length != 2) throw new Exception("For kind=item use name 'Screen/Item'.");
                var it = FindScreen(hmi, parts[0]).ScreenItems.Find(parts[1]);
                if (it == null) throw new Exception("Item '" + parts[1] + "' not found on " + parts[0]);
                it.GetType().GetMethod("Delete").Invoke(it, null);
                break;
            }
            case "tag":
            {
                HmiTag t = hmi.Tags.Find(name);
                if (t == null) throw new Exception("HMI tag '" + name + "' not found.");
                t.Delete();
                break;
            }
            default: throw new Exception("Unknown kind. Use screen, item (Screen/Item) or tag.");
        }
        return "Deleted " + kind + " " + name + " on " + h.Device.Name + ". Not saved yet.";
    }

    static ICompilable FindCompilable(DeviceItemComposition items)
    {
        foreach (DeviceItem it in items)
        {
            ICompilable c = it.GetService<ICompilable>();
            if (c != null) return c;
            c = FindCompilable(it.DeviceItems);
            if (c != null) return c;
        }
        return null;
    }

    public static string Compile(string hmiName)
    {
        Tia.GoOfflineAll();   // compiling is refused in online mode
        HmiEntry h = Find(hmiName);
        if (h.Unified != null)
            return h.Device.Name + " is WinCC Unified: TIA V21 Openness has no compile for Unified. " +
                   "TIA compiles it automatically on 'Start simulation' or download (right-click the HMI in the project tree).";
        ICompilable c = h.Item.GetService<ICompilable>() ?? FindCompilable(h.Device.DeviceItems);
        if (c == null)
        {
            object sw = h.Unified != null ? (object)h.Unified : h.Classic;
            MethodInfo gs = sw.GetType().GetMethods().FirstOrDefault(m => m.Name == "GetService" && m.IsGenericMethodDefinition);
            if (gs != null) c = gs.MakeGenericMethod(typeof(ICompilable)).Invoke(sw, null) as ICompilable;
        }
        if (c == null) throw new Exception("Compile not available for " + h.Device.Name);
        CompilerResult r = c.Compile();
        var sb = new StringBuilder();
        sb.AppendLine(h.Device.Name + ": " + r.State + " (errors=" + r.ErrorCount + ", warnings=" + r.WarningCount + ")");
        Tia.DumpCompilerMessages(r.Messages, "  ", sb, 200);
        return sb.ToString();
    }

    // ---------- Comfort/Advanced (classic WinCC) via SimaticML import ----------

    public class ComfortTag { public string Name, PlcTag, DataType; }

    public static string ComfortAddTags(HmiEntry h, IEnumerable<ComfortTag> tags, string connection, string table)
    {
        HmiTarget target = RequireClassic(h);
        table = table ?? "Default tag table";
        connection = connection ?? DefaultConnection(h);
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        sb.AppendLine("<Document><Engineering version=\"V21\" />");
        sb.AppendLine("<Hmi.Tag.TagTable ID=\"0\"><AttributeList><Name>" + X(table) + "</Name></AttributeList><ObjectList>");
        // Openness V21 rejects every symbolic PLC-tag link in SimaticML (ControllerTag, PlcTag, ...),
        // so PLC tags are bound by absolute address (AddressAccessMode=Absolute + LogicalAddress),
        // resolved from the PLC tag tables. Optimized DB members have no address -> clear error.
        int id = 1;
        foreach (ComfortTag t in tags)
        {
            string address = null, dataType = t.DataType;
            if (t.PlcTag != null)
            {
                if (t.PlcTag.StartsWith("%")) address = t.PlcTag;
                else
                {
                    string[] r = Tia.ResolvePlcTagAddress(t.PlcTag);
                    if (r == null)
                        throw new Exception("'" + t.PlcTag + "' is not a PLC tag-table tag. Comfort panels are bound by absolute address here, " +
                            "so use a PLC tag (I/Q/M) or pass the address directly, e.g. plc_tag='%M10.0' with data_type='Bool'. Optimized DB members cannot be bound this way.");
                    address = r[0];
                    if (dataType == null) dataType = r[1];
                }
                if (dataType == null) throw new Exception("data_type is required when plc_tag is an address (" + t.PlcTag + ").");
            }
            if (dataType == null) throw new Exception("data_type is required for internal tag " + t.Name + ".");
            sb.AppendLine("<Hmi.Tag.Tag ID=\"" + id++ + "\" CompositionName=\"Tags\"><AttributeList>");
            if (address != null)
            {
                sb.AppendLine("<AddressAccessMode>Absolute</AddressAccessMode>");
                sb.AppendLine("<LogicalAddress>" + X(address) + "</LogicalAddress>");
            }
            sb.AppendLine("<Name>" + X(t.Name) + "</Name>");
            sb.AppendLine("</AttributeList><LinkList>");
            if (address != null)
            {
                sb.AppendLine("<AcquisitionCycle TargetID=\"@OpenLink\"><Name>1 s</Name></AcquisitionCycle>");
                sb.AppendLine("<Connection TargetID=\"@OpenLink\"><Name>" + X(connection) + "</Name></Connection>");
            }
            sb.AppendLine("<DataType TargetID=\"@OpenLink\"><Name>" + X(dataType) + "</Name></DataType>");
            sb.AppendLine("</LinkList></Hmi.Tag.Tag>");
        }
        sb.AppendLine("</ObjectList></Hmi.Tag.TagTable></Document>");

        // Import overwrites the whole table, so merge with existing tags first.
        var existing = target.TagFolder.TagTables.Find(table);
        string merged = sb.ToString();
        if (existing != null && existing.Tags.Count > 0)
            merged = MergeComfortTags(existing, merged);

        string path = TempXml("tags.xml", merged);
        target.TagFolder.TagTables.Import(new FileInfo(path), ImportOptions.Override);
        return "Imported " + tags.Count() + " tag(s) into " + h.Device.Name + " / " + table + " via " + connection + ". Not saved yet.";
    }

    static string MergeComfortTags(Siemens.Engineering.Hmi.Tag.TagTable existing, string newXml)
    {
        string exportPath = Path.Combine(Path.GetTempPath(), "tia-mcp", Guid.NewGuid().ToString("N"), "existing.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(exportPath));
        existing.Export(new FileInfo(exportPath), ExportOptions.None);
        var oldDoc = System.Xml.Linq.XDocument.Load(exportPath);
        var newDoc = System.Xml.Linq.XDocument.Parse(newXml);
        var newTags = newDoc.Descendants("Hmi.Tag.Tag").ToList();
        var newNames = new HashSet<string>(newTags.Select(t => (string)t.Element("AttributeList").Element("Name")), StringComparer.OrdinalIgnoreCase);
        var oldTable = oldDoc.Descendants("Hmi.Tag.TagTable").First();
        var objList = oldTable.Element("ObjectList");
        if (objList == null) { objList = new System.Xml.Linq.XElement("ObjectList"); oldTable.Add(objList); }
        foreach (var t in objList.Elements("Hmi.Tag.Tag").Where(t => newNames.Contains((string)t.Element("AttributeList").Element("Name"))).ToList()) t.Remove();
        int maxId = 0;
        foreach (var e in oldDoc.Descendants())
        {
            int v; var a = e.Attribute("ID");
            if (a != null && int.TryParse(a.Value, System.Globalization.NumberStyles.HexNumber, null, out v) && v > maxId) maxId = v;
        }
        foreach (var t in newTags) { t.SetAttributeValue("ID", (++maxId).ToString("X")); objList.Add(t); }  // SimaticML IDs are hex
        return oldDoc.ToString();
    }

    static string X(string s) { return System.Security.SecurityElement.Escape(s); }

    static string TempXml(string fileName, string content)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tia-mcp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, fileName);
        File.WriteAllText(path, content, new UTF8Encoding(true));
        return path;
    }

    public static string ComfortImportScreenXml(string hmiName, string xml)
    {
        HmiTarget target = RequireClassic(Find(hmiName));
        string path = TempXml("screen.xml", xml);
        target.ScreenFolder.Screens.Import(new FileInfo(path), ImportOptions.Override);
        return "Imported screen XML into " + target.Name + ". Not saved yet.";
    }

    public static string ComfortImportTextList(string hmiName, string xml)
    {
        HmiTarget target = RequireClassic(Find(hmiName));
        target.TextLists.Import(new FileInfo(TempXml("textlist.xml", xml)), ImportOptions.Override);
        return "Imported text list XML into " + target.Name + ". Not saved yet.";
    }

    public static string ComfortExportTextList(string hmiName, string name)
    {
        HmiTarget target = RequireClassic(Find(hmiName));
        var tl = target.TextLists.Find(name);
        if (tl == null) throw new Exception("Text list '" + name + "' not found. Lists: " + string.Join(", ", target.TextLists.Select(x => x.Name)));
        string path = Path.Combine(Path.GetTempPath(), "tia-mcp", Guid.NewGuid().ToString("N"), "textlist.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        tl.Export(new FileInfo(path), ExportOptions.WithDefaults);
        return File.ReadAllText(path);
    }

    public static string ComfortExportTags(string hmiName, string table)
    {
        HmiTarget target = RequireClassic(Find(hmiName));
        table = table ?? "Default tag table";
        var t = target.TagFolder.TagTables.Find(table);
        if (t == null) throw new Exception("Tag table '" + table + "' not found.");
        string path = Path.Combine(Path.GetTempPath(), "tia-mcp", Guid.NewGuid().ToString("N"), "tags.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        t.Export(new FileInfo(path), ExportOptions.None);
        return File.ReadAllText(path);
    }

    public static string ComfortImportTagsXml(string hmiName, string xml)
    {
        HmiTarget target = RequireClassic(Find(hmiName));
        string path = TempXml("tags.xml", xml);
        target.TagFolder.TagTables.Import(new FileInfo(path), ImportOptions.Override);
        return "Imported tag table XML into " + target.Name + ". Not saved yet.";
    }

    // ---------- Comfort screen generator (SimaticML format found by trial + a hand-made sample, see TIA_NOTES gotcha 16) ----------

    static string CItem(Dictionary<string, object> d, string k)
    {
        object v;
        if (!d.TryGetValue(k, out v) || v == null) return null;
        return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
    }

    static string RgbOf(string hex, string dflt)
    {
        string h = (hex ?? dflt).TrimStart('#');
        if (h.Length == 8) h = h.Substring(2);
        int v = int.Parse(h, System.Globalization.NumberStyles.HexNumber);
        return ((v >> 16) & 255) + ", " + ((v >> 8) & 255) + ", " + (v & 255);
    }

    static string MlText(ref int id, string composition, string text)
    {
        string body = X("<body><p>" + X(text) + "</p></body>");
        return "<MultilingualText ID=\"" + (id++).ToString("X") + "\" CompositionName=\"" + composition + "\"><ObjectList><MultilingualTextItem ID=\"" + (id++).ToString("X") +
               "\" CompositionName=\"Items\"><AttributeList><Culture>en-US</Culture><Text>" + body + "</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText>";
    }

    static string TagProperty(ref int id, string property, string tag)
    {
        return "<Hmi.Screen.Property ID=\"" + (id++).ToString("X") + "\" CompositionName=\"Properties\"><AttributeList><Name>" + property + "</Name></AttributeList><ObjectList>" +
               "<Hmi.Dynamic.TagConnectionDynamic ID=\"" + (id++).ToString("X") + "\" CompositionName=\"Dynamic\"><LinkList><Tag TargetID=\"@OpenLink\"><Name>" + X(tag) +
               "</Name></Tag></LinkList></Hmi.Dynamic.TagConnectionDynamic></ObjectList></Hmi.Screen.Property>";
    }

    static string BitEvent(ref int id, string evt, string function, string tag)
    {
        return "<Hmi.Event.Event ID=\"" + (id++).ToString("X") + "\" CompositionName=\"Events\"><AttributeList><Name>" + evt + "</Name></AttributeList><ObjectList>" +
               "<Hmi.Event.FunctionListEventHandler ID=\"" + (id++).ToString("X") + "\" CompositionName=\"EventHandler\"><ObjectList>" +
               "<Hmi.Event.FunctionListEntry ID=\"" + (id++).ToString("X") + "\" CompositionName=\"FunctionListEntries\"><AttributeList><Name>" + function + "</Name><Type>SystemFunction</Type></AttributeList><ObjectList>" +
               "<Hmi.Event.FunctionListEntryParameter ID=\"" + (id++).ToString("X") + "\" CompositionName=\"Parameters\"><AttributeList><Name>Tag</Name></AttributeList>" +
               "<LinkList><Value TargetID=\"@OpenLink\"><Name>" + X(tag) + "</Name></Value></LinkList></Hmi.Event.FunctionListEntryParameter>" +
               "</ObjectList></Hmi.Event.FunctionListEntry></ObjectList></Hmi.Event.FunctionListEventHandler></ObjectList></Hmi.Event.Event>";
    }

    // ActivateScreen system function: parameter "Screen name" linked to the screen (verified V21).
    static string ScreenEvent(ref int id, string evt, string screen)
    {
        return "<Hmi.Event.Event ID=\"" + (id++).ToString("X") + "\" CompositionName=\"Events\"><AttributeList><Name>" + evt + "</Name></AttributeList><ObjectList>" +
               "<Hmi.Event.FunctionListEventHandler ID=\"" + (id++).ToString("X") + "\" CompositionName=\"EventHandler\"><ObjectList>" +
               "<Hmi.Event.FunctionListEntry ID=\"" + (id++).ToString("X") + "\" CompositionName=\"FunctionListEntries\"><AttributeList><Name>ActivateScreen</Name><Type>SystemFunction</Type></AttributeList><ObjectList>" +
               "<Hmi.Event.FunctionListEntryParameter ID=\"" + (id++).ToString("X") + "\" CompositionName=\"Parameters\"><AttributeList><Name>Screen name</Name></AttributeList>" +
               "<LinkList><Value TargetID=\"@OpenLink\"><Name>" + X(screen) + "</Name></Value></LinkList></Hmi.Event.FunctionListEntryParameter>" +
               // without "Object number" the compile fails: "The parameter of a function is not available"
               "<Hmi.Event.FunctionListEntryParameter ID=\"" + (id++).ToString("X") + "\" CompositionName=\"Parameters\"><AttributeList><Name>Object number</Name>" +
               "<Value Type=\"System.Int32\">0</Value></AttributeList></Hmi.Event.FunctionListEntryParameter>" +
               "</ObjectList></Hmi.Event.FunctionListEntry></ObjectList></Hmi.Event.FunctionListEventHandler></ObjectList></Hmi.Event.Event>";
    }

    static string ColorAnimation(ref int id, string tag, string offRgb, string onRgb)
    {
        return "<Hmi.Dynamic.RangeAppearanceAnimation ID=\"" + (id++).ToString("X") + "\" CompositionName=\"Animations\"><AttributeList><Name>RangeAppearanceAnimation</Name></AttributeList><ObjectList>" +
               "<Hmi.Dynamic.TagElementTrigger ID=\"" + (id++).ToString("X") + "\" CompositionName=\"RangeTag\"><LinkList><Tag TargetID=\"@OpenLink\"><Name>" + X(tag) + "</Name></Tag></LinkList></Hmi.Dynamic.TagElementTrigger>" +
               "<Hmi.Dynamic.Range ID=\"" + (id++).ToString("X") + "\" CompositionName=\"RangeValues\"><AttributeList><BackColor>" + offRgb + "</BackColor><FlashingType>No</FlashingType><ForeColor>0, 0, 0</ForeColor><LowerLimit>0</LowerLimit><UpperLimit>0</UpperLimit></AttributeList></Hmi.Dynamic.Range>" +
               "<Hmi.Dynamic.Range ID=\"" + (id++).ToString("X") + "\" CompositionName=\"RangeValues\"><AttributeList><BackColor>" + onRgb + "</BackColor><FlashingType>No</FlashingType><ForeColor>0, 0, 0</ForeColor><LowerLimit>1</LowerLimit><UpperLimit>1</UpperLimit></AttributeList></Hmi.Dynamic.Range>" +
               "</ObjectList></Hmi.Dynamic.RangeAppearanceAnimation>";
    }

    // Builds a whole Comfort screen (import replaces an existing screen of the same name).
    // Item keys: type (button|text|iofield|circle|bar), name, left, top, width, height, text,
    // tag (iofield/bar process value), mode (iofield: Output|Input|InOutput), format (iofield pattern, e.g. 9999.9),
    // press_tag (button: SetBit on Press, ResetBit on Release), color_tag/on_color/off_color (circle lamp),
    // back_color (#RRGGBB), min/max (bar), font_size.
    public static string ComfortBuildScreen(string hmiName, string name, System.Collections.IEnumerable items)
    {
        HmiTarget target = RequireClassic(Find(hmiName));
        var tagNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tt in target.TagFolder.TagTables) foreach (var tg in tt.Tags) tagNames.Add(tg.Name);

        int id = 2;
        var sb = new StringBuilder();
        var summary = new List<string>();
        foreach (object o in items)
        {
            var d = o as Dictionary<string, object>;
            if (d == null) throw new Exception("Each item must be an object.");
            string type = (CItem(d, "type") ?? "").ToLowerInvariant();
            string iname = CItem(d, "name");
            if (iname == null) throw new Exception("Item without name.");
            int left = int.Parse(CItem(d, "left") ?? "0"), top = int.Parse(CItem(d, "top") ?? "0");
            string w = CItem(d, "width"), hgt = CItem(d, "height");
            foreach (string k in new[] { "tag", "press_tag", "color_tag", "visible_tag", "enable_tag" })
            {
                string t = CItem(d, k);
                if (t != null && !tagNames.Contains(t)) throw new Exception("Item " + iname + ": HMI tag '" + t + "' does not exist on " + target.Name + ". Create it with hmi_add_tag first.");
            }
            var attrs = new StringBuilder();
            attrs.Append("<Left>" + left + "</Left><Top>" + top + "</Top><ObjectName>" + X(iname) + "</ObjectName>");
            if (CItem(d, "back_color") != null) attrs.Append("<BackColor>" + RgbOf(CItem(d, "back_color"), null) + "</BackColor><UseDesignColorSchema>false</UseDesignColorSchema>");
            var objs = new StringBuilder();
            string font = CItem(d, "font_size");
            string fontXml = font == null ? "" :
                "<Hmi.Globalization.MultiLingualFont ID=\"" + (id++).ToString("X") + "\" CompositionName=\"Font\"><ObjectList><Hmi.Globalization.FontItem ID=\"" + (id++).ToString("X") +
                "\" CompositionName=\"Items\"><AttributeList><Culture>en-US</Culture><FontFamily>Tahoma</FontFamily><FontSize>" + font + "</FontSize><FontStyle>Regular</FontStyle></AttributeList></Hmi.Globalization.FontItem></ObjectList></Hmi.Globalization.MultiLingualFont>";
            string element;
            switch (type)
            {
                case "button":
                    element = "Hmi.Screen.Button";
                    attrs.Append("<Width>" + (w ?? "160") + "</Width><Height>" + (hgt ?? "60") + "</Height>");
                    objs.Append(fontXml);
                    string txt = CItem(d, "text") ?? iname;
                    objs.Append(MlText(ref id, "TextOff", txt)).Append(MlText(ref id, "TextOn", txt));
                    if (CItem(d, "press_tag") != null)
                        objs.Append(BitEvent(ref id, "Press", "SetBit", CItem(d, "press_tag"))).Append(BitEvent(ref id, "Release", "ResetBit", CItem(d, "press_tag")));
                    if (CItem(d, "goto_screen") != null)
                    {
                        if (target.ScreenFolder.Screens.Find(CItem(d, "goto_screen")) == null && !CItem(d, "goto_screen").Equals(name, StringComparison.OrdinalIgnoreCase))
                            throw new Exception("Item " + iname + ": screen '" + CItem(d, "goto_screen") + "' does not exist yet. Build it first.");
                        objs.Append(ScreenEvent(ref id, "Click", CItem(d, "goto_screen")));
                    }
                    break;
                case "rectangle":
                    element = "Hmi.Screen.Rectangle";
                    attrs.Append("<Width>" + (w ?? "200") + "</Width><Height>" + (hgt ?? "100") + "</Height>");
                    break;
                case "line":
                    // A real Hmi.Screen.Line with Height 0 CRASHES TIA V21 (seen twice): draw straight lines as thin rectangles.
                    element = "Hmi.Screen.Rectangle";
                    bool vertical = CItem(d, "vertical") != null && CItem(d, "vertical").ToLowerInvariant() == "true";
                    string thick = CItem(d, "thickness") ?? "2";
                    attrs.Append(vertical ? "<Width>" + thick + "</Width><Height>" + (hgt ?? w ?? "100") + "</Height>"
                                          : "<Width>" + (w ?? "200") + "</Width><Height>" + thick + "</Height>");
                    attrs.Append("<BorderWidth>0</BorderWidth>");
                    if (CItem(d, "back_color") == null) attrs.Append("<BackColor>0, 0, 0</BackColor><UseDesignColorSchema>false</UseDesignColorSchema>");
                    break;
                case "text":
                    element = "Hmi.Screen.TextField";
                    attrs.Append("<Width>" + (w ?? "300") + "</Width><Height>" + (hgt ?? "40") + "</Height>");
                    objs.Append(fontXml).Append(MlText(ref id, "Text", CItem(d, "text") ?? iname));
                    break;
                case "iofield":
                    element = "Hmi.Screen.IOField";
                    attrs.Append("<Width>" + (w ?? "160") + "</Width><Height>" + (hgt ?? "50") + "</Height><Mode>" + (CItem(d, "mode") ?? "Output") + "</Mode>");
                    if (CItem(d, "format") != null) attrs.Append("<FormatPattern>" + X(CItem(d, "format")) + "</FormatPattern>");
                    objs.Append(fontXml);
                    if (CItem(d, "tag") != null) objs.Append(TagProperty(ref id, "ProcessValue", CItem(d, "tag")));
                    break;
                case "circle":
                    element = "Hmi.Screen.Circle";
                    int r = int.Parse(CItem(d, "radius") ?? (w != null ? (int.Parse(w) / 2).ToString() : "40"));
                    attrs.Append("<Radius>" + r + "</Radius>");
                    if (CItem(d, "color_tag") != null)
                    {
                        if (CItem(d, "back_color") == null) attrs.Append("<UseDesignColorSchema>false</UseDesignColorSchema>");
                        objs.Append(ColorAnimation(ref id, CItem(d, "color_tag"), RgbOf(CItem(d, "off_color"), "#808080"), RgbOf(CItem(d, "on_color"), "#00C000")));
                    }
                    break;
                case "bar":
                    element = "Hmi.Screen.Bar";
                    attrs.Append("<Width>" + (w ?? "60") + "</Width><Height>" + (hgt ?? "300") + "</Height>");
                    attrs.Append("<MaximumValue>" + (CItem(d, "max") ?? "100") + "</MaximumValue><MinimumValue>" + (CItem(d, "min") ?? "0") + "</MinimumValue>");
                    if (CItem(d, "tag") != null) objs.Append(TagProperty(ref id, "ProcessValue", CItem(d, "tag")));
                    break;
                default:
                    throw new Exception("Item " + iname + ": unsupported type '" + type + "'. Supported: button, text, iofield, circle, bar, rectangle, line.");
            }
            // Visibility / operability by a tag (Bool: visible/enabled when 1; invert with visible_when/enabled_when = 0).
            if (CItem(d, "visible_tag") != null)
            {
                string v = CItem(d, "visible_when") ?? "1";
                objs.Append("<Hmi.Dynamic.VisibilityAnimation ID=\"" + (id++).ToString("X") + "\" CompositionName=\"Animations\"><AttributeList><Name>VisibilityAnimation</Name>" +
                            "<RangeEnd>" + v + "</RangeEnd><RangeStart>" + v + "</RangeStart><Visible>true</Visible></AttributeList><ObjectList>" +
                            "<Hmi.Dynamic.TagElementTrigger ID=\"" + (id++).ToString("X") + "\" CompositionName=\"VisibilityTag\"><LinkList><Tag TargetID=\"@OpenLink\"><Name>" + X(CItem(d, "visible_tag")) +
                            "</Name></Tag></LinkList></Hmi.Dynamic.TagElementTrigger></ObjectList></Hmi.Dynamic.VisibilityAnimation>");
            }
            if (CItem(d, "enable_tag") != null)
            {
                string v = CItem(d, "enabled_when") ?? "1";
                objs.Append("<Hmi.Dynamic.ObjectEnablingAnimation ID=\"" + (id++).ToString("X") + "\" CompositionName=\"Animations\"><AttributeList><Name>ObjectEnablingAnimation</Name>" +
                            "<ObjectEnabled>true</ObjectEnabled><RangeEnd>" + v + "</RangeEnd><RangeStart>" + v + "</RangeStart></AttributeList><ObjectList>" +
                            "<Hmi.Dynamic.TagElementTrigger ID=\"" + (id++).ToString("X") + "\" CompositionName=\"ObjectEnablingTag\"><LinkList><Tag TargetID=\"@OpenLink\"><Name>" + X(CItem(d, "enable_tag")) +
                            "</Name></Tag></LinkList></Hmi.Dynamic.TagElementTrigger></ObjectList></Hmi.Dynamic.ObjectEnablingAnimation>");
            }
            sb.Append("<" + element + " ID=\"" + (id++).ToString("X") + "\" CompositionName=\"ScreenItems\"><AttributeList>" + attrs + "</AttributeList>");
            if (objs.Length > 0) sb.Append("<ObjectList>" + objs + "</ObjectList>");
            sb.Append("</" + element + ">");
            summary.Add(type + " " + iname);
        }

        string xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V21\" /><Hmi.Screen.Screen ID=\"0\"><AttributeList><Name>" + X(name) +
                     "</Name></AttributeList><ObjectList><Hmi.Screen.ScreenLayer ID=\"1\" CompositionName=\"Layers\"><AttributeList><Index>0</Index></AttributeList><ObjectList>" +
                     sb + "</ObjectList></Hmi.Screen.ScreenLayer></ObjectList></Hmi.Screen.Screen></Document>";
        target.ScreenFolder.Screens.Import(new FileInfo(TempXml("screen.xml", xml)), ImportOptions.Override);
        return "Built Comfort screen " + name + " on " + target.Name + " with " + summary.Count + " item(s): " + string.Join(", ", summary) +
               ". Not saved yet. (Comfort start screen: not settable via Openness; panels made with hmi_comfort_create already start on 'Main'.)";
    }

    public static string ComfortExportScreen(string hmiName, string screen)
    {
        HmiTarget target = RequireClassic(Find(hmiName));
        var s = target.ScreenFolder.Screens.Find(screen);
        if (s == null) throw new Exception("Screen '" + screen + "' not found.");
        string path = Path.Combine(Path.GetTempPath(), "tia-mcp", Guid.NewGuid().ToString("N"), screen + ".xml");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        s.Export(new FileInfo(path), ExportOptions.None);
        return File.ReadAllText(path);
    }
}
