using Occt;
using TPNA_V2.Geometry.Cad;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>Generated files only — no fixture and no TestFiles write.</summary>
internal sealed class ImportTestFiles : IDisposable
{
    public string Root { get; } = Path.Combine(
        Path.GetTempPath(), "tpna-import-tests", Guid.NewGuid().ToString("N"));

    public ImportTestFiles() => Directory.CreateDirectory(Root);

    public string At(string name) => System.IO.Path.Combine(Root, name);

    public void Dispose()
    {
        try { Directory.Delete(Root, true); }
        catch (IOException) { }
    }

    public static TopoDS_Shape Cube(double sizeMm)
    {
        NativeLoader.Configure();
        return new BRepPrimAPI_MakeBox(sizeMm, sizeMm, sizeMm).Shape;
    }

    public static void WriteStep(string path, TopoDS_Shape shape, string? unit)
    {
        NativeLoader.Configure();
        // The STEP static parameters (write.step.unit among them) only exist once the controller
        // has loaded its resource; constructing the writer does that. Setting the parameter before
        // any writer exists is rejected, and depending on another test to warm it up is luck.
        var writer = new STEPControl_Writer();
        if (unit is not null)
        {
            Assert.True(Interface_Static.SetCVal("write.step.unit", unit),
                $"write.step.unit={unit} was rejected");
        }

        try
        {
            Assert.Equal(IFSelect_ReturnStatus.IFSelect_RetDone,
                writer.Transfer(shape, STEPControl_StepModelType.STEPControl_AsIs));
            Assert.Equal(IFSelect_ReturnStatus.IFSelect_RetDone, writer.Write(path));
        }
        finally
        {
            if (unit is not null)
                Assert.True(Interface_Static.SetCVal("write.step.unit", "MM"));
        }
    }

    public static void WriteTwoSolidStep(string path)
    {
        var builder = new BRep_Builder();
        builder.MakeCompound(out TopoDS_Compound compound);
        builder.Add(compound, Cube(20));
        builder.Add(compound, Translate(Cube(20), 30));
        WriteStep(path, compound, null);
    }

    public static void WriteIgesWithInchFlag(string path)
    {
        NativeLoader.Configure();
        var writer = new IGESControl_Writer();
        Assert.True(writer.AddShape(Cube(25.4)));
        writer.ComputeModel();
        Assert.True(writer.Write(path));

        const string mmToken = ",1.,2,2HMM,1,0.01,";
        const string inchToken = ",1.,1,2HIN,1,0.01,";
        string text = File.ReadAllText(path);
        Assert.Contains(mmToken, text);
        File.WriteAllText(path, text.Replace(mmToken, inchToken, StringComparison.Ordinal));
    }

    public static (double X0, double Y0, double Z0, double X1, double Y1, double Z1) Bounds(TopoDS_Shape shape)
    {
        var box = new Bnd_Box();
        BRepBndLib.Add(shape, box);
        box.Get(out double x0, out double y0, out double z0, out double x1, out double y1, out double z1);
        return (x0, y0, z0, x1, y1, z1);
    }

    public static double Volume(TopoDS_Shape shape)
    {
        var props = new GProp_GProps();
        BRepGProp.VolumeProperties(shape, out props, true);
        return props.Mass;
    }

    private static TopoDS_Shape Translate(TopoDS_Shape shape, double dx)
    {
        var trsf = new gp_Trsf();
        trsf.SetTranslation(new gp_Vec(dx, 0, 0));
        return new BRepBuilderAPI_Transform(shape, trsf, true).Shape;
    }
}
