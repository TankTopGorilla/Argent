using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Phase0.CadSpike
{
    /// <summary>
    /// Phase-0 spike entry point. DISPOSABLE experimental code.
    /// Modes:  probe  -> reflection dump of the Occt.NET API surface
    ///         all    -> full import/transform/export/reimport/distance spike
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            // unbuffered output — a native crash must not lose already-produced log lines
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
            Console.WriteLine($"[RUN] pid={Environment.ProcessId} start={DateTime.UtcNow:HH:mm:ss.fff}Z mode={(args.Length > 0 ? args[0] : "all")}");
            // MUST run before any Occt type is touched (JIT/assembly-load order matters).
            NativeLoader.Configure();

            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "all";
            try
            {
                switch (mode)
                {
                    case "probe": return CapabilityProbe();
                    case "all": return Spike.Run();
                    case "igesbrep": return Spike.IgesBRepMode();
                    case "sew": return Spike.SewPipeline();
                    case "geomrec": return (Environment.GetEnvironmentVariable("GM_POPTEST") == "1") ? Spike.PopupTest() : Spike.RunGeomRec();
                    case "pairdemo": return Spike.RunPairDemo();
                    case "surfaceprobe": return Spike.SurfaceProbe();
                    case "licprobe": return Spike.LicProbe();
                    case "popuptest": return (Environment.GetEnvironmentVariable("PT_GEOMREC") == "1") ? Spike.RunGeomRec() : Spike.PopupTest();
                    default:
                        Console.WriteLine("usage: Phase0.CadSpike [probe|all|igesbrep|sew|geomrec|pairdemo|surfaceprobe]");
                        return 2;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("FATAL: " + ex);
                return 1;
            }
        }

        private static int CapabilityProbe()
        {
            // Touching a trivial Occt type forces the assembly (and its native deps) to load.
            var asm = typeof(Occt.gp_XYZ).Assembly;
            Console.WriteLine("=== Occt.NET capability probe ===");
            Console.WriteLine("Assembly: " + asm.FullName);
            Console.WriteLine("Location: " + asm.Location);

            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).ToArray()!;
                Console.WriteLine($"(ReflectionTypeLoadException: {ex.LoaderExceptions.Length} loader errors; continuing with {types.Length} types)");
            }
            Console.WriteLine("Total public/exported types visible: " + types.Length);

            var wanted = new[]
            {
                // STEP / IGES I/O
                "STEPControl_Reader", "STEPControl_Writer", "STEPControl_StepModelType",
                "IGESControl_Reader", "IGESControl_Writer",
                "IFSelect_ReturnStatus", "Interface_Static",
                // shape model / traversal / building
                "TopoDS_Shape", "TopoDS_Compound", "TopoDS_Solid", "TopoDS", "TopExp_Explorer",
                "TopAbs_ShapeEnum", "BRep_Builder", "BRep_Tool",
                // transforms
                "gp_Trsf", "gp_Vec", "gp_Pnt", "gp_Ax1", "gp_Dir", "BRepBuilderAPI_Transform",
                // validity / bounds
                "BRepCheck_Analyzer", "Bnd_Box", "BRepBndLib",
                // distance / interference (THE critical capability for Phase 2)
                "BRepExtrema_DistShapeShape", "BRepExtrema_DistanceSS",
                "BRepAlgoAPI_Common", "BRepAlgoAPI_Fuse", "BRepAlgoAPI_Section",
                "BRepAlgoAPI_Check", "BOPAlgo_ArgumentAnalyzer",
                // mass properties (interference volume)
                "BRepGProp", "GProp_GProps",
                // optional export
                "StlAPI_Writer",
                // misc used by the spike
                "BRepBuilderAPI_MakeEdge", "BRepBuilderAPI_MakeWire", "ShapeFix_Shape",
                // IGES BRep-mode + sewing pipeline
                "BRepToIGES", "BRepToIGESBRep", "BRepBuilderAPI_Sewing", "BRepBuilderAPI_MakeSolid",
                "TopoDS_Shell", "ShapeFix_Shell", "ShapeFix_Solid", "BRepLib",
            };

            Console.WriteLine();
            Console.WriteLine("--- presence check ---");
            foreach (var name in wanted)
            {
                var matches = types.Where(x => x.Name == name).ToArray();
                if (matches.Length == 0)
                {
                    Console.WriteLine("MISSING  " + name);
                    continue;
                }
                foreach (var t in matches)
                {
                    int nMethods = t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Length;
                    Console.WriteLine($"EXPOSED  {name}  ->  {t.FullName}  (declared public methods: {nMethods}, base: {t.BaseType?.Name})");
                }
            }

            var dump = new[]
            {
                "STEPControl_Writer", "IGESControl_Writer", "XSControl_Reader", "STEPControl_Reader", "IGESControl_Reader",
                "BRepExtrema_DistShapeShape", "BRepAlgoAPI_Common", "BRepGProp", "GProp_GProps", "BRepBndLib",
                "Bnd_Box", "TopoDS_Shape", "TopoDS_Builder", "BRep_Builder", "BRepCheck_Analyzer", "TopExp_Explorer",
                "Interface_Static", "gp_Trsf", "BRepBuilderAPI_Transform", "BRepBuilderAPI_MakeEdge",
                "BRepBuilderAPI_MakeWire", "StlAPI_Writer",
            };

            Console.WriteLine();
            Console.WriteLine("--- member dump (public, declared, incl. base classes) ---");
            foreach (var name in dump)
            {
                var t = types.FirstOrDefault(x => x.FullName == "Occt." + name)
                        ?? types.FirstOrDefault(x => x.Name == name);
                if (t == null) continue;
                Console.WriteLine($"[{name}]");
                int level = 0;
                for (Type? cur = t; cur != null && cur != typeof(object) && level < 6; cur = cur.BaseType, level++)
                {
                    var methods = cur.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                        .Where(m => !m.Name.StartsWith("get_") && !m.Name.StartsWith("set_") && !m.Name.Contains("NativeInstance") && m.Name != "Cast" && m.Name != "To")
                        .ToArray();
                    var ctors = cur.GetConstructors(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                        .Where(c => c.GetParameters().All(p => !p.ParameterType.Name.Contains("IntPtr") && p.ParameterType.Name != cur.Name))
                        .ToArray();
                    if (cur != t)
                        Console.WriteLine($"  (base {cur.Name}:)");
                    foreach (var m in methods)
                    {
                        string pars = string.Join(", ", m.GetParameters()
                            .Select(p => (p.IsOut ? "out " : "") + p.ParameterType.Name.TrimEnd('&') + " " + p.Name));
                        Console.WriteLine($"  {(m.IsStatic ? "static " : "")}{m.ReturnType.Name} {m.Name}({pars})");
                    }
                    if (cur == t)
                        foreach (var c in ctors)
                        {
                            string pars = string.Join(", ", c.GetParameters()
                                .Select(p => p.ParameterType.Name + " " + p.Name));
                            Console.WriteLine($"  ctor({pars})");
                        }
                }
            }
            Console.WriteLine();
            Console.WriteLine("--- property dump ---");
            foreach (var name in new[] { "TopoDS_Shape", "GProp_GProps", "TopExp_Explorer", "TopoDS_Solid", "TopoDS_Compound", "gp_Pnt", "BRepAlgoAPI_Common", "BRepBuilderAPI_Transform" })
            {
                var t = types.FirstOrDefault(x => x.FullName == "Occt." + name);
                if (t == null) continue;
                Console.WriteLine($"[{name}]");
                foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                    Console.WriteLine($"  {p.PropertyType.Name} {p.Name}");
            }
            return 0;
        }
    }
}
