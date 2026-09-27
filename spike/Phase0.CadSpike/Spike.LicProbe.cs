// ══════════════════════════════════════════════════════════════════════════════
// TPNA_V2 Phase-0 CAD spike — DISPOSABLE experimental code.
// licprobe: reflect the wrapper's own license/popup API surface (no binary patching).
// ══════════════════════════════════════════════════════════════════════════════
using System;
using System.Linq;
using System.Reflection;
using Occt;

namespace Phase0.CadSpike
{
    internal static partial class Spike
    {
        internal static int LicProbe()
        {
            Console.WriteLine("=== Occt license/popup API surface probe ===");
            var asm = typeof(gp_XYZ).Assembly;
            Console.WriteLine("Assembly: " + asm.FullName);

            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
            Console.WriteLine($"types: {types.Length}");

            var interesting = types.Where(t =>
            {
                var n = t.FullName ?? t.Name;
                return n.IndexOf("License", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("Popup", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("Rockey", StringComparison.OrdinalIgnoreCase) >= 0;
            }).OrderBy(t => t.FullName).ToList();

            Console.WriteLine($"interesting types: {interesting.Count}");
            foreach (var t in interesting)
            {
                Console.WriteLine($"--- {t.FullName}  public={t.IsPublic} sealed={t.IsSealed} abstract={t.IsAbstract} base={t.BaseType?.FullName}");
                foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic |
                                               BindingFlags.Static | BindingFlags.Instance |
                                               BindingFlags.DeclaredOnly))
                    Console.WriteLine($"    {m.MemberType,-8} {m}");
            }

            var lic = asm.GetType("Occt.OcctLicense", false);
            Console.WriteLine();
            if (lic == null)
            {
                Console.WriteLine("Occt.OcctLicense NOT FOUND");
            }
            else
            {
                Console.WriteLine($"Occt.OcctLicense found: public={lic.IsPublic} sealed={lic.IsSealed} abstract={lic.IsAbstract}");
                foreach (var m in lic.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                                 BindingFlags.Static | BindingFlags.Instance |
                                                 BindingFlags.DeclaredOnly))
                    Console.WriteLine($"    method: {m}  (static={m.IsStatic}, ret={m.ReturnType.FullName})");
                foreach (var f in lic.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                                                BindingFlags.Static | BindingFlags.Instance |
                                                BindingFlags.DeclaredOnly))
                    Console.WriteLine($"    field: {f.FieldType.FullName} {f.Name} (static={f.IsStatic})");

                // deliberate: invoke zero-arg static methods and observe (watcher is running)
                var zeroArgStatics = lic.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                                    BindingFlags.Static | BindingFlags.DeclaredOnly)
                                       .Where(m => m.GetParameters().Length == 0).ToList();
                Console.WriteLine($"zero-arg static methods: {zeroArgStatics.Count}");
                foreach (var m in zeroArgStatics)
                {
                    Console.WriteLine($"INVOKING {lic.FullName}.{m.Name}() ...");
                    try
                    {
                        var r = m.Invoke(null, null);
                        Console.WriteLine($"  -> returned: {(r == null ? "<null>" : r.ToString())}");
                    }
                    catch (Exception ex)
                    {
                        var inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                        Console.WriteLine($"  -> threw: {inner.GetType().FullName}: {inner.Message}");
                    }
                }
            }

            Console.WriteLine("LICPROBE-DONE");
            return 0;
        }
    }
}
