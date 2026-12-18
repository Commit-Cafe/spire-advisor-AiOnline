// Offline verification for a STS2 mod: loads the game + mod assemblies the way the game does,
// diverts the mod's logger into the console, runs the mod's Init(), waits for patches that are
// installed from a background thread, then reports which Harmony patches the mod actually installed
// and which of the expected targets are missing.
//
//   patch-verify <gameDataDir> <modDll> [dll ...] --owner <harmony id> --logger <logger type name>
//             [--expect <Type>:<Method>[:prefix|postfix]] ...
//
// Never runs game logic: only Harmony binding and reflection metadata.
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using HarmonyLib;
using BindingFlags = System.Reflection.BindingFlags;

internal static class Program
{
    static int Main(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine("usage: patch-verify <gameDataDir> <modDll> [dll ...] --owner <id> --logger <type> [--expect Type:Method[:prefix|postfix]]");
            return 2;
        }
        Console.OutputEncoding = Encoding.UTF8;
        var positional = new List<string>();
        string owner = "", loggerName = "";
        var expected = new List<(string Type, string Method, string Kind)>();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--owner": owner = args[++i]; break;
                case "--logger": loggerName = args[++i]; break;
                case "--expect":
                    var parts = args[++i].Split(':');
                    expected.Add((parts[0], parts[1], parts.Length > 2 ? parts[2] : "any"));
                    break;
                default: positional.Add(args[i]); break;
            }
        }
        var gameDir = Path.GetFullPath(positional[0]);
        var modDll = Path.GetFullPath(positional[1]);
        var extras = positional.Skip(2).Select(Path.GetFullPath).ToArray();

        AssemblyLoadContext.Default.Resolving += (ctx, an) =>
        {
            var p = Path.Combine(gameDir, an.Name + ".dll");
            return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
        };

        var harmony = new Harmony("patch-verify");
        var sts2 = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameDir, "sts2.dll"));
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameDir, "GodotSharp.dll"));
        foreach (var e in extras)
        {
            var a = AssemblyLoadContext.Default.LoadFromAssemblyPath(e);
            Console.WriteLine($"extra assembly: {a.GetName().Name}");
        }
        var mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(modDll);
        var modTypes = SafeGetTypes(mod);
        Console.WriteLine($"game: {sts2.GetName().Name}  mod: {mod.GetName().Name} {mod.GetName().Version}  mod types={modTypes.Length}  owner={owner}");

        var failures = 0;

        // ---- logger sink ----
        var logType = modTypes.FirstOrDefault(t => t.Name == loggerName);
        if (logType == null)
        {
            Console.WriteLine($"[FAIL] logger type {loggerName} not found in the mod");
            return 3;
        }
        foreach (var m in logType.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            var ps = m.GetParameters();
            if (m.Name == "Init" && ps.Length == 0)
            {
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(Program).GetMethod(nameof(SinkSkip), BindingFlags.Static | BindingFlags.NonPublic)));
            }
            else if ((m.Name is "Info" or "Warn" or "Error" or "Warning") && ps.Length == 1 && ps[0].ParameterType == typeof(string))
            {
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(Program).GetMethod(nameof(LogSink), BindingFlags.Static | BindingFlags.NonPublic)));
            }
        }

        // ---- Init() ----
        Console.WriteLine("\n== Init() ==");
        // The game's [ModInitializer("MethodName")] sits on the class; its argument names the static method to call.
        MethodInfo? init = null;
        foreach (var t in modTypes)
        {
            var attr = t.GetCustomAttributes(inherit: false).FirstOrDefault(a => a.GetType().Name == "ModInitializerAttribute");
            if (attr == null) continue;
            string name = attr.GetType().GetField("initializerMethod")?.GetValue(attr) as string ?? "Init";
            init = t.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (init != null) break;
        }
        if (init == null)
        {
            Console.WriteLine("[FAIL] no [ModInitializer] class found in the mod assembly");
            return 3;
        }
        try
        {
            init.Invoke(null, null);
            Console.WriteLine($"[OK] {init.DeclaringType?.FullName}.{init.Name}() completed without throwing");
        }
        catch (Exception e)
        {
            Console.WriteLine($"[FAIL] Init() threw: {e}");
            failures++;
        }

        // ---- wait for deferred patches ----
        bool AllExpected()
        {
            var installed = Installed(owner);
            return expected.All(e => installed.Any(i => i.Target == e.Type + "." + e.Method && (e.Kind == "any" || i.Kinds.Contains(e.Kind))));
        }
        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (!AllExpected() && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(200);
        }

        // ---- patches that actually landed ----
        Console.WriteLine("\n== Harmony patches installed by the mod ==");
        var list = Installed(owner);
        foreach (var i in list)
        {
            Console.WriteLine($"  {i.Target}({i.Params} params) : {string.Join("+", i.Kinds)}  [{string.Join(", ", i.Methods)}]");
        }
        Console.WriteLine($"  total: {list.Count}");

        Console.WriteLine("\n== required targets ==");
        foreach (var (type, method, kind) in expected)
        {
            var hits = list.Where(i => i.Target == type + "." + method && (kind == "any" || i.Kinds.Contains(kind))).ToList();
            if (hits.Count > 0)
            {
                Console.WriteLine($"  [OK]   {type}.{method} : {kind}");
            }
            else
            {
                Console.WriteLine($"  [FAIL] {type}.{method} : {kind} — not patched");
                failures++;
            }
        }

        Console.WriteLine($"\n{(failures == 0 ? "ALL PASS" : $"FAILED: {failures}")}");
        return failures == 0 ? 0 : 1;
    }

    static List<(string Target, int Params, List<string> Kinds, List<string> Methods)> Installed(string owner)
    {
        var result = new List<(string, int, List<string>, List<string>)>();
        foreach (var m in Harmony.GetAllPatchedMethods())
        {
            var info = Harmony.GetPatchInfo(m);
            if (info == null) continue;
            var kinds = new List<string>();
            var methods = new List<string>();
            foreach (var p in info.Prefixes.Where(p => p.owner == owner)) { kinds.Add("prefix"); methods.Add(Name(p.GetMethod(m))); }
            foreach (var p in info.Postfixes.Where(p => p.owner == owner)) { kinds.Add("postfix"); methods.Add(Name(p.GetMethod(m))); }
            foreach (var p in info.Transpilers.Where(p => p.owner == owner)) { kinds.Add("transpiler"); methods.Add(Name(p.GetMethod(m))); }
            if (kinds.Count == 0) continue;
            result.Add(($"{m.DeclaringType?.FullName}.{m.Name}", m.GetParameters().Length, kinds.Distinct().ToList(), methods));
        }
        return result;
    }

    static string Name(MethodInfo? mi)
    {
        if (mi == null) return "?";
        string g = mi.IsGenericMethod ? "<" + string.Join(",", mi.GetGenericArguments().Select(t => t.Name)) + ">" : "";
        return $"{mi.DeclaringType?.Name}.{mi.Name}{g}({string.Join(", ", mi.GetParameters().Select(p => p.ParameterType.Name))})";
    }

    static bool LogSink(string __0)
    {
        Console.WriteLine($"  [mod log] {__0}");
        return false;
    }

    static bool SinkSkip() => false;

    static Type[] SafeGetTypes(Assembly a)
    {
        try { return a.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null).ToArray()!; }
    }
}
