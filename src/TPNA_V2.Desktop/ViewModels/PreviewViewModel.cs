using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Mvvm;
using TPNA_V2.Domain;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>One placed body, ready to draw: stock-local floats and nothing else.</summary>
public sealed record PreviewBodyView(
    string InstanceId,
    string PartId,
    int ColourKey,
    double StartMm,
    double LengthMm,
    float[] Positions,
    int[] Indices)
{
    /// <summary>Triangles in this body.</summary>
    public int TriangleCount => Indices.Length / 3;
}

/// <summary>
/// One stock as the viewport draws it: the bodies, the section envelope their vertices imply, and
/// the stations where two parts share a cut.
/// </summary>
public sealed record PreviewSceneView(
    string JobId,
    int Index,
    string FileName,
    double LengthMm,
    float HalfYMm,
    float HalfZMm,
    ImmutableArray<PreviewBodyView> Bodies,
    ImmutableArray<double> SharedCutsXmm,
    bool IsPartFrame = false)
{
    public int BodyCount => Bodies.Length;

    public int TotalTriangles
    {
        get
        {
            int total = 0;
            foreach (PreviewBodyView body in Bodies) total += body.TriangleCount;
            return total;
        }
    }

    /// <summary>Placed length on the bar, i.e. the sum of the bodies' planned lengths.</summary>
    public double UsedMm => Bodies.Sum(b => b.LengthMm);

    /// <summary>What is left at the right-hand end — the number the translucent envelope makes visible.</summary>
    public double RemnantMm => Math.Max(0, LengthMm - UsedMm);
}

/// <summary>One row of the stock selector.</summary>
public sealed record PreviewStockOption(int Index, string JobId, string Title, string Meta)
{
    public override string ToString() => Title;
}

/// <summary>One row of the legend: a part id, the colour it draws in, and how many are on the bar.</summary>
public sealed record PreviewLegendItem(string PartId, int Argb, int InstanceCount, string Detail)
{
    /// <summary>The swatch, resolved from the same palette entry the 3D body uses.</summary>
    public Brush Swatch { get; } = Frozen(Argb);

    private static Brush Frozen(int argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb(
            (byte)((argb >> 24) & 0xFF),
            (byte)((argb >> 16) & 0xFF),
            (byte)((argb >> 8) & 0xFF),
            (byte)(argb & 0xFF)));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Maps the worker's payload onto drawable data. Pure arithmetic on floats — no WPF type appears
/// here, so the rule "one colour per part, one envelope per stock, cuts where the 2D bar draws them"
/// is testable without a dispatcher.
/// </summary>
public static class PreviewSceneBuilder
{
    /// <summary>Smallest half-extent the envelope is allowed to have, so a flat mesh still shows a bar.</summary>
    public const float MinimumHalfExtentMm = 1f;

    public static PreviewSceneView Build(PreviewStockMesh stock, IReadOnlyList<double>? sharedCutsXmm)
    {
        ArgumentNullException.ThrowIfNull(stock);

        PreviewBodyMesh[] source = stock.Bodies ?? Array.Empty<PreviewBodyMesh>();
        var bodies = ImmutableArray.CreateBuilder<PreviewBodyView>(source.Length);
        float halfY = 0;
        float halfZ = 0;

        foreach (PreviewBodyMesh body in source)
        {
            double[] vertices = body.Vertices ?? Array.Empty<double>();
            var positions = new float[vertices.Length];
            for (int v = 0; v < vertices.Length; v++)
            {
                positions[v] = (float)vertices[v];
                switch (v % 3)
                {
                    case 1:
                        halfY = Math.Max(halfY, Math.Abs(positions[v]));
                        break;
                    case 2:
                        halfZ = Math.Max(halfZ, Math.Abs(positions[v]));
                        break;
                }
            }

            var indices = new int[body.Indices?.Length ?? 0];
            Array.Copy(body.Indices ?? Array.Empty<int>(), indices, indices.Length);

            bodies.Add(new PreviewBodyView(
                body.InstanceId ?? string.Empty,
                body.PartId ?? string.Empty,
                body.ColourKey,
                body.StartMm,
                body.LengthMm,
                positions,
                indices));
        }

        // A cut outside the bar is not a cut on this bar: the payload and the result are two
        // documents, and only the stations both agree on can be marked.
        ImmutableArray<double> cuts = (sharedCutsXmm ?? Array.Empty<double>())
            .Where(x => double.IsFinite(x) && x > 0 && x < stock.LengthMm)
            .Distinct()
            .OrderBy(x => x)
            .ToImmutableArray();

        return new PreviewSceneView(
            stock.JobId ?? string.Empty,
            stock.Index,
            stock.File ?? string.Empty,
            stock.LengthMm,
            Math.Max(MinimumHalfExtentMm, halfY),
            Math.Max(MinimumHalfExtentMm, halfZ),
            bodies.ToImmutable(),
            cuts);
    }

    /// <summary>
    /// Builds a single un-placed part scene from a <c>--preview</c> payload (origin-centred on
    /// <c>[-LengthMm/2, +LengthMm/2]</c>, no stock envelope or shared cuts).
    /// </summary>
    public static PreviewSceneView BuildPart(PreviewMeshFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Stocks.Length == 0)
        {
            throw new ArgumentException("preview mesh file carries no part geometry.", nameof(file));
        }

        return Build(file.Stocks[0], sharedCutsXmm: null) with { IsPartFrame = true };
    }
}

/// <summary>
/// The 3D preview screen: one stock at a time, its real part geometry, the remnant, and the shared
/// cuts the 2D bars mark. Everything it draws comes from the worker's display mesh through
/// <see cref="PreviewMeshJson"/>; when that payload is missing, stale or unreadable the screen says
/// so instead of showing an empty viewport.
///
/// <para><b>The seam.</b> <c>_load</c> is the only way a mesh enters this screen, and
/// <see cref="Refresh"/> is the only place it is called. A test loads real bytes from a real file
/// through this delegate, so emptying the assignment below cannot leave the suite green.</para>
/// </summary>
public sealed class PreviewViewModel : ObservableObject
{
    private readonly Func<PreviewMeshLoad> _load;
    private readonly Func<PrototypeResult?>? _result;
    private PreviewMeshFile? _file;
    private PreviewSceneView? _scene;
    private ImmutableArray<PreviewStockOption> _stocks = ImmutableArray<PreviewStockOption>.Empty;
    private ImmutableArray<PreviewLegendItem> _legend = ImmutableArray<PreviewLegendItem>.Empty;
    private PreviewStockOption? _selectedStock;
    private string _unavailableMessage = PreviewMeshLoad.UnavailableMessage;
    private string _stats = string.Empty;
    private double _loadMilliseconds;
    private bool _refreshOnSelect;

    public PreviewViewModel(Func<PreviewMeshLoad> load, Func<PrototypeResult?>? result = null)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _result = result;

        ReloadCommand = new RelayCommand(Refresh);
        ResetViewCommand = new RelayCommand(() => ResetViewRequested?.Invoke(this, EventArgs.Empty));
        ZoomToPartsCommand = new RelayCommand(() => ZoomToPartsRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>Raised when the operator asks for the camera to frame the whole bar again.</summary>
    public event EventHandler? ResetViewRequested;

    /// <summary>
    /// Raised when the operator asks to see the parts, not the bar. At 6000 mm long and 40 mm wide the
    /// whole-bar view is 150:1; this is the button that makes a cope legible.
    /// </summary>
    public event EventHandler? ZoomToPartsRequested;

    /// <summary>The stock on screen, or null while the payload is unavailable.</summary>
    public PreviewSceneView? Scene
    {
        get => _scene;
        private set
        {
            if (SetProperty(ref _scene, value))
            {
                OnPropertyChanged(nameof(HasScene));
            }
        }
    }

    public bool HasScene => Scene is not null;

    /// <summary>Empty when a scene is on screen; otherwise the sentence the view shows instead.</summary>
    public string UnavailableMessage
    {
        get => _unavailableMessage;
        private set
        {
            if (SetProperty(ref _unavailableMessage, value))
            {
                OnPropertyChanged(nameof(HasUnavailableMessage));
            }
        }
    }

    public bool HasUnavailableMessage => !string.IsNullOrEmpty(UnavailableMessage);

    /// <summary>"N bodies · M triangles · loaded in K ms" — the measured size of what is on screen.</summary>
    public string Stats
    {
        get => _stats;
        private set => SetProperty(ref _stats, value);
    }

    /// <summary>Wall time of the last payload load and scene build, in milliseconds.</summary>
    public double LoadMilliseconds
    {
        get => _loadMilliseconds;
        private set => SetProperty(ref _loadMilliseconds, value);
    }

    /// <summary>The stocks the payload carries; one of them is on screen.</summary>
    public ImmutableArray<PreviewStockOption> Stocks => _stocks;

    public PreviewStockOption? SelectedStock
    {
        get => _selectedStock;
        set
        {
            if (!SetProperty(ref _selectedStock, value)) return;
            if (_refreshOnSelect) RebuildScene();
        }
    }

    /// <summary>One row per part id on the current stock, in the order the parts appear.</summary>
    public ImmutableArray<PreviewLegendItem> Legend => _legend;

    public string Headline => Scene is null
        ? "No 3D view for this export yet."
        : FormattableString.Invariant(
            $"Stock {Scene.Index} · {Scene.JobId} · {Scene.LengthMm:0.#} mm bar");

    public string Detail => Scene is null
        ? "Export with the 3D preview option on, then reload."
        : FormattableString.Invariant(
            $"{Scene.BodyCount} parts · {Scene.TotalTriangles} triangles · {Scene.RemnantMm:0.#} mm left on the bar");

    public RelayCommand ReloadCommand { get; }

    public RelayCommand ResetViewCommand { get; }

    public RelayCommand ZoomToPartsCommand { get; }

    /// <summary>
    /// Reads the payload and builds the scene for the current stock. This is the one call that puts
    /// geometry on screen; every navigation and the Reload button go through it.
    /// </summary>
    public void Refresh()
    {
        var stopwatch = Stopwatch.StartNew();

        PreviewMeshLoad load;
        try
        {
            load = _load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            load = PreviewMeshLoad.Unavailable("payload could not be read: " + ex.GetType().Name);
        }

        _file = load.File;
        if (!load.IsAvailable || _file is null)
        {
            _refreshOnSelect = false;
            _stocks = ImmutableArray<PreviewStockOption>.Empty;
            _legend = ImmutableArray<PreviewLegendItem>.Empty;
            OnPropertyChanged(nameof(Stocks));
            OnPropertyChanged(nameof(SelectedStock));
            _selectedStock = null;
            Scene = null;
            Stats = string.Empty;
            UnavailableMessage = load.Message;
            LoadMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
            RaiseHeadline();
            return;
        }

        // Stale guard: a payload written by an earlier run must not be drawn as this one's nest.
        // Only checked when this session still holds the run — with no result there is nothing to
        // compare against, and the file under the chosen export folder is the only truth there is.
        PrototypeResult? current = _result?.Invoke();
        if (current is not null && !Matches(current, _file))
        {
            _refreshOnSelect = false;
            _stocks = ImmutableArray<PreviewStockOption>.Empty;
            _legend = ImmutableArray<PreviewLegendItem>.Empty;
            OnPropertyChanged(nameof(Stocks));
            OnPropertyChanged(nameof(SelectedStock));
            _selectedStock = null;
            Scene = null;
            Stats = string.Empty;
            UnavailableMessage = PreviewMeshLoad.Unavailable(
                "the mesh in this folder was written for a different run").Message;
            LoadMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
            RaiseHeadline();
            return;
        }

        UnavailableMessage = string.Empty;
        _refreshOnSelect = false;
        _stocks = _file.Stocks
            .Select(stock => new PreviewStockOption(
                stock.Index,
                stock.JobId ?? string.Empty,
                $"Stock {stock.Index} · {stock.JobId}",
                FormattableString.Invariant(
                    $"{stock.LengthMm:0.#} mm · {stock.Bodies?.Length ?? 0} {(stock.Bodies?.Length == 1 ? "part" : "parts")}")))
            .ToImmutableArray();
        OnPropertyChanged(nameof(Stocks));

        _selectedStock = _stocks.Length > 0 ? _stocks[0] : null;
        OnPropertyChanged(nameof(SelectedStock));

        _refreshOnSelect = true;
        RebuildScene();
        LoadMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
        RefreshStats();
        RaiseHeadline();
    }

    /// <summary>
    /// Builds <see cref="Scene"/> for the selected stock. Called from <see cref="Refresh"/> and from a
    /// selection change — the only two ways the viewport gets anything to draw.
    /// </summary>
    private void RebuildScene()
    {
        if (_file is null || _selectedStock is null)
        {
            Scene = null;
            _legend = ImmutableArray<PreviewLegendItem>.Empty;
            OnPropertyChanged(nameof(Legend));
            return;
        }

        PreviewStockMesh? stock = _file.Stocks.FirstOrDefault(
            s => s.Index == _selectedStock.Index &&
                 string.Equals(s.JobId, _selectedStock.JobId, StringComparison.Ordinal));
        if (stock is null)
        {
            Scene = null;
            return;
        }

        Scene = PreviewSceneBuilder.Build(stock, SharedCutsFor(stock));
        _legend = BuildLegend(Scene);
        OnPropertyChanged(nameof(Legend));
        RefreshStats();
        RaiseHeadline();
    }

    /// <summary>
    /// The stations this stock shares cuts at, read from the SAME result the 2D bar draws, so the two
    /// screens cannot disagree about where a shared cut is. Nothing here reads the payload's numbers.
    /// </summary>
    private IReadOnlyList<double> SharedCutsFor(PreviewStockMesh stock)
    {
        PrototypeResult? result = _result?.Invoke();
        if (result is null) return Array.Empty<double>();

        var stations = new List<double>();
        foreach (JobReport job in result.Jobs)
        {
            if (!string.Equals(job.JobId, stock.JobId, StringComparison.Ordinal)) continue;

            foreach (StockRow row in job.Stocks)
            {
                if (row.Index != stock.Index) continue;

                foreach (PlacedRow placement in row.Placements)
                {
                    if (placement.CommonCutPartnerId is not null) stations.Add(placement.StartMm);
                }
            }
        }

        return stations;
    }

    /// <summary>"N bodies · M triangles · loaded in K ms" for whatever is on screen right now.</summary>
    private void RefreshStats()
    {
        Stats = Scene is null
            ? string.Empty
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{Plural(Scene.BodyCount, "body", "bodies")} · {Plural(Scene.TotalTriangles, "triangle", "triangles")} · loaded in {LoadMilliseconds:0} ms");
    }

    /// <summary>
    /// True when every stock in the payload is a stock of <paramref name="result"/>. A payload and a
    /// result that share no stock are two different runs, however similar they look.
    /// </summary>
    internal static bool Matches(PrototypeResult result, PreviewMeshFile file)
    {
        foreach (PreviewStockMesh stock in file.Stocks)
        {
            bool found = false;
            foreach (JobReport job in result.Jobs)
            {
                if (!string.Equals(job.JobId, stock.JobId, StringComparison.Ordinal)) continue;

                foreach (StockRow row in job.Stocks)
                {
                    if (row.Index == stock.Index) found = true;
                }
            }

            if (!found) return false;
        }

        return true;
    }

    private static ImmutableArray<PreviewLegendItem> BuildLegend(PreviewSceneView scene)
    {
        var order = new List<string>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var lengths = new Dictionary<string, double>(StringComparer.Ordinal);
        var uniform = new Dictionary<string, bool>(StringComparer.Ordinal);

        foreach (PreviewBodyView body in scene.Bodies)
        {
            if (!counts.ContainsKey(body.PartId))
            {
                order.Add(body.PartId);
                counts[body.PartId] = 0;
                lengths[body.PartId] = body.LengthMm;
                uniform[body.PartId] = true;
            }
            else
            {
                // "2 × 160 mm" only when both are 160; otherwise the row has to say "2 parts".
                uniform[body.PartId] &= Math.Abs(lengths[body.PartId] - body.LengthMm) < 0.5;
            }

            counts[body.PartId]++;
            if (counts[body.PartId] > 1) lengths[body.PartId] = Math.Max(lengths[body.PartId], body.LengthMm);
        }

        return order
            .Select(partId => new PreviewLegendItem(
                partId,
                PreviewPalette.ArgbAt(0),
                counts[partId],
                uniform[partId]
                    ? FormattableString.Invariant($"{counts[partId]} × {lengths[partId]:0.#} mm")
                    : FormattableString.Invariant($"{counts[partId]} parts · {TotalLength(scene, partId):0.#} mm")))
            .ToImmutableArray();
    }

    private static double TotalLength(PreviewSceneView scene, string partId)
    {
        double total = 0;
        foreach (PreviewBodyView body in scene.Bodies)
        {
            if (string.Equals(body.PartId, partId, StringComparison.Ordinal)) total += body.LengthMm;
        }

        return total;
    }

    private void RaiseHeadline()
    {
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(HasUnavailableMessage));
    }

    private static string Plural(int count, string singular, string plural) =>
        $"{count.ToString(CultureInfo.InvariantCulture)} {(count == 1 ? singular : plural)}";
}
