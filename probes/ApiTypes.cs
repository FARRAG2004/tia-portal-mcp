// Offline reflection over the Openness DLLs (does NOT attach to TIA).
//   ApiTypes <dll name> <regex on type full name> [members]
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

class ApiTypes
{
    const string ApiDir = @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, a) =>
        {
            string f = Path.Combine(ApiDir, new AssemblyName(a.Name).Name + ".dll");
            return File.Exists(f) ? Assembly.LoadFrom(f) : null;
        };
        Assembly asm = Assembly.LoadFrom(Path.Combine(ApiDir, args[0]));
        Type[] types;
        try { types = asm.GetExportedTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
        var rx = new Regex(args[1]);
        bool members = args.Length > 2;
        foreach (Type t in types.Where(t => rx.IsMatch(t.FullName)).OrderBy(t => t.FullName))
        {
            Console.WriteLine(t.FullName + (t.IsEnum ? " = " + string.Join(",", Enum.GetNames(t)) : ""));
            if (!members || t.IsEnum) continue;
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                Console.WriteLine("   P " + p.Name + " : " + p.PropertyType.Name + (p.CanWrite ? " {set}" : ""));
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName))
                Console.WriteLine("   M " + m.Name + "(" + string.Join(", ", m.GetParameters().Select(x => x.ParameterType.Name + " " + x.Name)) + ")");
        }
        return 0;
    }
}
