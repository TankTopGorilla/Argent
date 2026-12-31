using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using Argent.Application;
using Argent.Desktop.Localization;
using Argent.Desktop.Mvvm;
using Argent.Domain;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.ViewModels;

/// <summary>One placed body, ready to draw: stock-local floats and nothing else.</summary>
public sealed record PreviewBodyView(
    string InstanceId,
    string PartId,
    int ColourKey,
    double StartMm,
    double LengthMm,
    float[] Positions,
    int[] Indices,
    bool IsTailPiece = false,
    double RollDegrees = 0,
    bool IsInterlocked = false)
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
    bool IsPartFrame = false,
    double RightClampDeadzoneMm = 0,
    double IntermediateGapStartMm = 0,
    double IntermediateGapMm = 0,
    bool IntermediateGapIsRemnant = false,
    double? RemnantMmOverride = null)
{
    public int BodyCount => Bodies.Length;

    /// <summary>True when this bar has a clamp-recovered tail piece sitting flush at the right end.</summary>
    public bool HasTailPiece => Bodies.Any(b => b.IsTailPiece);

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

    /// <summary>What is left at the right-hand end — prefers plan accounting when matched to a result.</summary>
    public double RemnantMm => RemnantMmOverride ?? Math.Max(0, LengthMm - UsedMm);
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
    public Brush Swatch { get; } = FrozenSwatch(Argb);

    internal static Brush FrozenSwatch(int argb)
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

/// <summary>One placed body on the current stock, ready for clickable focus navigation.</summary>
public sealed record PreviewPlacedBodyItem(
    int Index,
    string InstanceId,
    string PartId,
    double StartMm,
    double LengthMm,
    string Label,
    int Argb)
{
    /// <summary>The swatch matching the body's current palette colour.</summary>
    public Brush Swatch { get; } = PreviewLegendItem.FrozenSwatch(Argb);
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

    public static PreviewSceneView Build(
        PreviewStockMesh stock,
        IReadOnlyList<double>? sharedCutsXmm,
        IReadOnlySet<string>? tailInstanceIds = null,
        double rightClampDeadzoneMm = 0,
        double intermediateGapStartMm = 0,
        double intermediateGapMm = 0,
        bool intermediateGapIsRemnant = false,
        double? remnantMmOverride = null,
        IReadOnlyDictionary<string, double>? rollByInstanceId = null,
        IReadOnlySet<string>? interlockedInstanceIds = null)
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

            string instanceId = body.InstanceId ?? string.Empty;
            bool isTail = tailInstanceIds is not null && tailInstanceIds.Contains(instanceId);
            double rollDegrees = rollByInstanceId is not null && rollByInstanceId.TryGetValue(instanceId, out double roll)
                ? roll
                : 0;
            bool isInterlocked = interlockedInstanceIds is not null && interlockedInstanceIds.Contains(instanceId);

            bodies.Add(new PreviewBodyView(
                instanceId,
                body.PartId ?? string.Empty,
                body.ColourKey,
                body.StartMm,
                body.LengthMm,
                positions,
                indices,
                isTail,
                rollDegrees,
                isInterlocked));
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
            cuts,
            IsPartFrame: false,
            RightClampDeadzoneMm: Math.Max(0, rightClampDeadzoneMm),
            IntermediateGapStartMm: Math.Max(0, intermediateGapStartMm),
            IntermediateGapMm: Math.Max(0, intermediateGapMm),
            IntermediateGapIsRemnant: intermediateGapIsRemnant,
            RemnantMmOverride: remnantMmOverride is double r && double.IsFinite(r) ? Math.Max(0, r) : null);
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
    private readonly Func<CancellationToken, Task>? _generatePreview;
    private PreviewMeshFile? _file;
    private PreviewSceneView? _scene;
    private ImmutableArray<PreviewStockOption> _stocks = ImmutableArray<PreviewStockOption>.Empty;
    private ImmutableArray<PreviewLegendItem> _legend = ImmutableArray<PreviewLegendItem>.Empty;
    private ImmutableArray<PreviewPlacedBodyItem> _bodies = ImmutableArray<PreviewPlacedBodyItem>.Empty;
    private PreviewStockOption? _selectedStock;
    private PreviewPlacedBodyItem? _selectedBody;
    private PreviewLegendItem? _selectedLegendItem;
    private bool _colorByPart;
    private bool _isGeneratingPreview;
    private string _unavailableMessage = PreviewMeshLoad.UnavailableMessage;
    private string _stats = string.Empty;
    private string _tailOperatorNotice = string.Empty;
    private double _loadMilliseconds;
    private bool _refreshOnSelect;

    public PreviewViewModel(
        Func<PreviewMeshLoad> load,
        Func<PrototypeResult?>? result = null,
        Func<CancellationToken, Task>? generatePreview = null)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _result = result;
        _generatePreview = generatePreview;

        ReloadCommand = new RelayCommand(Refresh);
        ResetViewCommand = new RelayCommand(() => ResetViewRequested?.Invoke(this, EventArgs.Empty));
        ZoomToPartsCommand = new RelayCommand(() => ZoomToPartsRequested?.Invoke(this, EventArgs.Empty));
        GeneratePreviewCommand = new AsyncRelayCommand(
            () => GeneratePreviewAsync(CancellationToken.None),
            () => CanGeneratePreview);
        NextPartCommand = new RelayCommand(SelectNextPart, () => _bodies.Length > 0);
        PreviousPartCommand = new RelayCommand(SelectPreviousPart, () => _bodies.Length > 0);

        PropertyChangedEventManager.AddHandler(Loc.Current, OnLanguageChanged, nameof(Loc.Language));
    }

    /// <summary>Raised when the operator asks for the camera to frame the whole bar again.</summary>
    public event EventHandler? ResetViewRequested;

    /// <summary>
    /// Raised when the operator asks to see the parts, not the bar. At 6000 mm long and 40 mm wide the
    /// whole-bar view is 150:1; this is the button that makes a cope legible.
    /// </summary>
    public event EventHandler? ZoomToPartsRequested;

    /// <summary>Raised when the operator focuses a specific part interval along the bar.</summary>
    public event EventHandler<(double StartMm, double LengthMm)>? FocusIntervalRequested;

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

    /// <summary>True while an on-demand 3D mesh export is running.</summary>
    public bool IsGeneratingPreview
    {
        get => _isGeneratingPreview;
        private set
        {
            if (SetProperty(ref _isGeneratingPreview, value))
            {
                OnPropertyChanged(nameof(CanGeneratePreview));
                GeneratePreviewCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>True when an on-demand preview delegate is wired and a completed run has stocks.</summary>
    public bool CanGeneratePreview =>
        !IsGeneratingPreview &&
        _generatePreview is not null &&
        (_result?.Invoke()?.TotalStocks ?? 0) > 0;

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

    /// <summary>Every placed body on the current stock, in bar order.</summary>
    public ImmutableArray<PreviewPlacedBodyItem> Bodies => _bodies;

    /// <summary>The currently focused placed body, if any.</summary>
    public PreviewPlacedBodyItem? SelectedBody
    {
        get => _selectedBody;
        set
        {
            if (!SetProperty(ref _selectedBody, value)) return;

            if (value is not null && _selectedLegendItem is not null)
            {
                _selectedLegendItem = null;
                OnPropertyChanged(nameof(SelectedLegendItem));
            }

            OnPropertyChanged(nameof(SelectedInstanceId));
            OnPropertyChanged(nameof(SelectedPartId));

            if (value is not null)
            {
                FocusIntervalRequested?.Invoke(this, (value.StartMm, value.LengthMm));
            }
        }
    }

    /// <summary>The currently focused part type in the legend, if any.</summary>
    public PreviewLegendItem? SelectedLegendItem
    {
        get => _selectedLegendItem;
        set
        {
            if (!SetProperty(ref _selectedLegendItem, value)) return;

            if (value is not null && _selectedBody is not null)
            {
                _selectedBody = null;
                OnPropertyChanged(nameof(SelectedBody));
            }

            OnPropertyChanged(nameof(SelectedInstanceId));
            OnPropertyChanged(nameof(SelectedPartId));

            if (value is not null)
            {
                PreviewPlacedBodyItem? first = _bodies.FirstOrDefault(
                    b => string.Equals(b.PartId, value.PartId, StringComparison.Ordinal));
                if (first is not null)
                {
                    FocusIntervalRequested?.Invoke(this, (first.StartMm, first.LengthMm));
                }
            }
        }
    }

    /// <summary>Instance id forwarded to <c>NestViewport.SelectedInstanceId</c>.</summary>
    public string? SelectedInstanceId => _selectedBody?.InstanceId;

    /// <summary>Part id forwarded to <c>NestViewport.SelectedPartId</c> when a legend row is selected.</summary>
    public string? SelectedPartId => _selectedBody is null ? _selectedLegendItem?.PartId : null;

    /// <summary>When true, each distinct part id draws in a distinct colour from <see cref="PreviewPalette.DistinctArgbAt"/>.</summary>
    public bool ColorByPart
    {
        get => _colorByPart;
        set
        {
            if (!SetProperty(ref _colorByPart, value)) return;
            RebuildPartLists(preserveSelection: true);
        }
    }

    public string Headline => Loc.Current.Language == Loc.Turkish
        ? (Scene is null
            ? "Bu dışa aktarım için henüz 3B görünüm yok."
            : FormattableString.Invariant(
                $"Stok {Scene.Index} · {Scene.JobId} · {Scene.LengthMm:0.#} mm boy"))
        : (Scene is null
            ? "No 3D view for this export yet."
            : FormattableString.Invariant(
                $"Stock {Scene.Index} · {Scene.JobId} · {Scene.LengthMm:0.#} mm bar"));

    public string Detail
    {
        get
        {
            bool tr = Loc.Current.Language == Loc.Turkish;
            if (Scene is null)
            {
                return tr
                    ? "Aşağıdan 3B önizleme oluşturun veya 3B önizleme seçeneği açık olarak dışa aktarın."
                    : "Generate a 3D preview below, or export with the 3D preview option on.";
            }

            string baseText = tr
                ? (Scene.HasTailPiece
                    ? FormattableString.Invariant(
                        $"{Scene.BodyCount} parça · {Scene.TotalTriangles} üçgen · {Scene.IntermediateGapMm:0.#} mm ara boşluk · kuyruk parçası aynada SAĞLAM kalır")
                    : FormattableString.Invariant(
                        $"{Scene.BodyCount} parça · {Scene.TotalTriangles} üçgen · boy sonunda {Scene.RemnantMm:0.#} mm kalan"))
                : (Scene.HasTailPiece
                    ? FormattableString.Invariant(
                        $"{Scene.BodyCount} parts · {Scene.TotalTriangles} triangles · {Scene.IntermediateGapMm:0.#} mm intermediate gap · tail piece stays GOOD in chuck")
                    : FormattableString.Invariant(
                        $"{Scene.BodyCount} parts · {Scene.TotalTriangles} triangles · {Scene.RemnantMm:0.#} mm left on the bar"));

            int totalPlanStocks = _result?.Invoke()?.TotalStocks ?? 0;
            if (_file is not null && totalPlanStocks > _file.Stocks.Length)
            {
                string subsetNote = tr
                    ? FormattableString.Invariant($" · Dışa aktarılan {totalPlanStocks} stoktan {_file.Stocks.Length} tanesi gösteriliyor")
                    : FormattableString.Invariant($" · Showing {_file.Stocks.Length} of {totalPlanStocks} exported stocks");
                return baseText + subsetNote;
            }

            return baseText;
        }
    }

    public string TailOperatorNotice
    {
        get => _tailOperatorNotice;
        private set
        {
            if (SetProperty(ref _tailOperatorNotice, value))
            {
                OnPropertyChanged(nameof(HasTailOperatorNotice));
            }
        }
    }

    public bool HasTailOperatorNotice => !string.IsNullOrEmpty(_tailOperatorNotice);

    public RelayCommand ReloadCommand { get; }

    public RelayCommand ResetViewCommand { get; }

    public RelayCommand ZoomToPartsCommand { get; }

    public AsyncRelayCommand GeneratePreviewCommand { get; }

    public RelayCommand NextPartCommand { get; }

    public RelayCommand PreviousPartCommand { get; }

    /// <summary>Selects a specific stock by job id and 1-based stock index if present.</summary>
    public bool SelectStock(string jobId, int stockIndex)
    {
        PreviewStockOption? match = _stocks.FirstOrDefault(
            s => s.Index == stockIndex &&
                 string.Equals(s.JobId, jobId, StringComparison.Ordinal));
        if (match is null)
        {
            return false;
        }

        SelectedStock = match;
        return true;
    }

    /// <summary>Generates the 3D mesh on demand via the wired delegate, then refreshes the scene.</summary>
    public async Task GeneratePreviewAsync(CancellationToken cancellationToken = default)
    {
        if (_generatePreview is null || IsGeneratingPreview)
        {
            return;
        }

        IsGeneratingPreview = true;
        try
        {
            await _generatePreview(cancellationToken).ConfigureAwait(true);
            Refresh();
        }
        catch (OperationCanceledException)
        {
            ClearScene("3D preview generation was cancelled.", 0);
        }
        catch (Exception ex)
        {
            ClearScene("Could not generate 3D preview: " + ex.Message, 0);
        }
        finally
        {
            IsGeneratingPreview = false;
        }
    }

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
            ClearScene(load.Message, stopwatch.Elapsed.TotalMilliseconds);
            return;
        }

        // Stale guard: a payload written by an earlier run must not be drawn as this one's nest.
        // Only checked when this session still holds the run — with no result there is nothing to
        // compare against, and the file under the chosen export folder is the only truth there is.
        PrototypeResult? current = _result?.Invoke();
        if (current is not null && !Matches(current, _file))
        {
            ClearScene(
                PreviewMeshLoad.Unavailable("the mesh in this folder was written for a different run").Message,
                stopwatch.Elapsed.TotalMilliseconds);
            return;
        }

        UnavailableMessage = string.Empty;
        (string JobId, int Index)? priorSelection = _selectedStock is null
            ? null
            : (_selectedStock.JobId, _selectedStock.Index);

        _refreshOnSelect = false;
        _stocks = BuildStockOptions(_file);
        OnPropertyChanged(nameof(Stocks));

        _selectedStock = priorSelection is { } prev
            ? _stocks.FirstOrDefault(s => s.Index == prev.Index && string.Equals(s.JobId, prev.JobId, StringComparison.Ordinal))
              ?? (_stocks.Length > 0 ? _stocks[0] : null)
            : (_stocks.Length > 0 ? _stocks[0] : null);
        OnPropertyChanged(nameof(SelectedStock));

        _refreshOnSelect = true;
        RebuildScene();
        LoadMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
        RefreshStats();
        RaiseHeadline();
        RefreshCommandStates();
    }

    private static ImmutableArray<PreviewStockOption> BuildStockOptions(PreviewMeshFile file)
    {
        bool tr = Loc.Current.Language == Loc.Turkish;
        string stockWord = tr ? "Stok" : "Stock";
        return file.Stocks
            .Select(stock =>
            {
                int count = stock.Bodies?.Length ?? 0;
                string partWord = tr ? "parça" : (count == 1 ? "part" : "parts");
                return new PreviewStockOption(
                    stock.Index,
                    stock.JobId ?? string.Empty,
                    $"{stockWord} {stock.Index} · {stock.JobId}",
                    FormattableString.Invariant($"{stock.LengthMm:0.#} mm · {count} {partWord}"));
            })
            .ToImmutableArray();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_file is not null && Scene is not null)
        {
            (string JobId, int Index)? prior = _selectedStock is null
                ? null
                : (_selectedStock.JobId, _selectedStock.Index);

            _refreshOnSelect = false;
            _stocks = BuildStockOptions(_file);
            OnPropertyChanged(nameof(Stocks));
            _selectedStock = prior is { } prev
                ? _stocks.FirstOrDefault(s => s.Index == prev.Index && string.Equals(s.JobId, prev.JobId, StringComparison.Ordinal))
                : null;
            OnPropertyChanged(nameof(SelectedStock));
            _refreshOnSelect = true;

            PreviewStockMesh? meshStock = _selectedStock is null
                ? null
                : _file.Stocks.FirstOrDefault(
                    s => s.Index == _selectedStock.Index &&
                         string.Equals(s.JobId, _selectedStock.JobId, StringComparison.Ordinal));
            StockRow? matchedStock = meshStock is null ? null : FindStockRow(meshStock, out _);
            TailOperatorNotice = matchedStock is { HasTailPiece: true }
                ? ResultsViewModel.FormatTailOperatorNotice(matchedStock)
                : string.Empty;

            RebuildPartLists(preserveSelection: true, raiseCanExecute: false);
            RefreshStats();
        }

        RaiseHeadline();
    }

    private void ClearScene(string message, double elapsedMs)
    {
        _refreshOnSelect = false;
        _stocks = ImmutableArray<PreviewStockOption>.Empty;
        _legend = ImmutableArray<PreviewLegendItem>.Empty;
        _bodies = ImmutableArray<PreviewPlacedBodyItem>.Empty;
        _selectedStock = null;
        _selectedBody = null;
        _selectedLegendItem = null;
        OnPropertyChanged(nameof(Stocks));
        OnPropertyChanged(nameof(SelectedStock));
        OnPropertyChanged(nameof(Legend));
        OnPropertyChanged(nameof(Bodies));
        OnPropertyChanged(nameof(SelectedBody));
        OnPropertyChanged(nameof(SelectedLegendItem));
        OnPropertyChanged(nameof(SelectedInstanceId));
        OnPropertyChanged(nameof(SelectedPartId));
        Scene = null;
        Stats = string.Empty;
        TailOperatorNotice = string.Empty;
        UnavailableMessage = message;
        LoadMilliseconds = elapsedMs;
        RaiseHeadline();
        RefreshCommandStates();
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
            TailOperatorNotice = string.Empty;
            RebuildPartLists(preserveSelection: false);
            return;
        }

        PreviewStockMesh? stock = _file.Stocks.FirstOrDefault(
            s => s.Index == _selectedStock.Index &&
                 string.Equals(s.JobId, _selectedStock.JobId, StringComparison.Ordinal));
        if (stock is null)
        {
            Scene = null;
            TailOperatorNotice = string.Empty;
            RebuildPartLists(preserveSelection: false);
            return;
        }

        StockRow? matchedStock = FindStockRow(stock, out PrototypeResult? currentResult);
        HashSet<string>? tailIds = null;
        Dictionary<string, double>? rollById = null;
        HashSet<string>? interlockedIds = null;
        if (matchedStock is not null)
        {
            if (matchedStock.HasTailPiece)
            {
                tailIds = new HashSet<string>(
                    matchedStock.Placements.Where(p => p.IsTailPiece).Select(p => p.InstanceId),
                    StringComparer.Ordinal);
            }

            PlacedRow[] ordered = matchedStock.Placements.OrderBy(p => p.StartMm).ToArray();
            for (int i = 0; i < ordered.Length; i++)
            {
                PlacedRow placement = ordered[i];
                if (Math.Abs(placement.RollDegrees) > 1e-6)
                {
                    rollById ??= new Dictionary<string, double>(StringComparer.Ordinal);
                    rollById[placement.InstanceId] = placement.RollDegrees;
                }

                if (i > 0 && placement.CommonCutPartnerId is null
                    && double.IsFinite(placement.ProfileAdvanceMm)
                    && placement.ProfileAdvanceMm < -1e-6)
                {
                    interlockedIds ??= new HashSet<string>(StringComparer.Ordinal);
                    interlockedIds.Add(placement.InstanceId);
                }
            }
        }

        double rightClampMm = currentResult?.Settings.RightClampDeadzoneMm ?? 0;
        double gapStartMm = matchedStock?.IntermediateGapStartMm ?? 0;
        double gapMm = matchedStock?.IntermediateGapMm ?? 0;
        bool gapIsRemnant = matchedStock is { HasTailPiece: true, RemnantMm: > 0 };
        double? remnantOverride = matchedStock?.WasteMm;

        Scene = PreviewSceneBuilder.Build(
            stock,
            SharedCutsFor(stock),
            tailIds,
            rightClampMm,
            gapStartMm,
            gapMm,
            gapIsRemnant,
            remnantOverride,
            rollById,
            interlockedIds);
        TailOperatorNotice = matchedStock is { HasTailPiece: true }
            ? ResultsViewModel.FormatTailOperatorNotice(matchedStock)
            : string.Empty;
        RebuildPartLists(preserveSelection: false);
        RefreshStats();
        RaiseHeadline();
    }

    private void RebuildPartLists(bool preserveSelection, bool raiseCanExecute = true)
    {
        string? priorInstance = preserveSelection ? _selectedBody?.InstanceId : null;
        string? priorPart = preserveSelection ? _selectedLegendItem?.PartId : null;

        if (Scene is null)
        {
            _legend = ImmutableArray<PreviewLegendItem>.Empty;
            _bodies = ImmutableArray<PreviewPlacedBodyItem>.Empty;
            _selectedBody = null;
            _selectedLegendItem = null;
        }
        else
        {
            Dictionary<string, int> partIndexById = BuildPartIndexMap(Scene);
            _legend = BuildLegend(Scene, partIndexById, _colorByPart);
            _bodies = BuildBodies(Scene, partIndexById, _colorByPart);

            _selectedBody = priorInstance is null
                ? null
                : _bodies.FirstOrDefault(b => string.Equals(b.InstanceId, priorInstance, StringComparison.Ordinal));
            _selectedLegendItem = _selectedBody is null && priorPart is not null
                ? _legend.FirstOrDefault(l => string.Equals(l.PartId, priorPart, StringComparison.Ordinal))
                : null;
        }

        OnPropertyChanged(nameof(Legend));
        OnPropertyChanged(nameof(Bodies));
        OnPropertyChanged(nameof(SelectedBody));
        OnPropertyChanged(nameof(SelectedLegendItem));
        OnPropertyChanged(nameof(SelectedInstanceId));
        OnPropertyChanged(nameof(SelectedPartId));
        if (raiseCanExecute)
        {
            NextPartCommand.RaiseCanExecuteChanged();
            PreviousPartCommand.RaiseCanExecuteChanged();
        }
    }

    private void SelectNextPart()
    {
        if (_bodies.Length == 0) return;

        int currentIndex = _selectedBody is null ? -1 : _bodies.IndexOf(_selectedBody);
        int nextIndex = (currentIndex + 1) % _bodies.Length;
        SelectedBody = _bodies[nextIndex];
    }

    private void SelectPreviousPart()
    {
        if (_bodies.Length == 0) return;

        int currentIndex = _selectedBody is null ? 0 : _bodies.IndexOf(_selectedBody);
        int previousIndex = (currentIndex - 1 + _bodies.Length) % _bodies.Length;
        SelectedBody = _bodies[previousIndex];
    }

    private void RefreshCommandStates()
    {
        OnPropertyChanged(nameof(CanGeneratePreview));
        GeneratePreviewCommand.RaiseCanExecuteChanged();
        NextPartCommand.RaiseCanExecuteChanged();
        PreviousPartCommand.RaiseCanExecuteChanged();
    }

    private StockRow? FindStockRow(PreviewStockMesh stock, out PrototypeResult? result)
    {
        result = _result?.Invoke();
        if (result is null) return null;

        foreach (JobReport job in result.Jobs)
        {
            if (!string.Equals(job.JobId, stock.JobId, StringComparison.Ordinal)) continue;

            foreach (StockRow row in job.Stocks)
            {
                if (row.Index == stock.Index)
                {
                    return row;
                }
            }
        }

        return null;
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
        if (Scene is null)
        {
            Stats = string.Empty;
            return;
        }

        bool tr = Loc.Current.Language == Loc.Turkish;
        Stats = tr
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{Scene.BodyCount} gövde · {Scene.TotalTriangles} üçgen · {LoadMilliseconds:0} ms sürede yüklendi")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{Plural(Scene.BodyCount, "body", "bodies")} · {Plural(Scene.TotalTriangles, "triangle", "triangles")} · loaded in {LoadMilliseconds:0} ms");
    }

    /// <summary>
    /// True when the payload's stocks and placed bodies match a verified non-empty subset (or full
    /// set) of <paramref name="result"/>: 1..TotalStocks unique <c>(JobId, Index)</c> entries, same
    /// placement count per stock, and every placed body's <c>InstanceId</c> and <c>StartMm</c>
    /// within 0.5 mm. Supports partial stock exports while still rejecting stale runs.
    /// </summary>
    internal static bool Matches(PrototypeResult result, PreviewMeshFile file)
    {
        if (file.Stocks.Length == 0 || file.Stocks.Length > result.TotalStocks)
        {
            return false;
        }

        var seen = new HashSet<(string JobId, int Index)>();
        foreach (PreviewStockMesh stock in file.Stocks)
        {
            string stockJobId = stock.JobId ?? string.Empty;
            if (!seen.Add((stockJobId, stock.Index)))
            {
                return false;
            }

            StockRow? match = null;
            foreach (JobReport job in result.Jobs)
            {
                if (!string.Equals(job.JobId, stockJobId, StringComparison.Ordinal)) continue;

                foreach (StockRow row in job.Stocks)
                {
                    if (row.Index == stock.Index)
                    {
                        match = row;
                        break;
                    }
                }

                if (match is not null) break;
            }

            if (match is null) return false;

            PreviewBodyMesh[] bodies = stock.Bodies ?? Array.Empty<PreviewBodyMesh>();
            if (bodies.Length != match.Placements.Length)
            {
                return false;
            }

            for (int i = 0; i < bodies.Length; i++)
            {
                PreviewBodyMesh body = bodies[i];
                PlacedRow placement = match.Placements[i];
                if (!string.Equals(body.InstanceId, placement.InstanceId, StringComparison.Ordinal))
                {
                    return false;
                }

                if (Math.Abs(body.StartMm - placement.StartMm) > 0.5)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static Dictionary<string, int> BuildPartIndexMap(PreviewSceneView scene)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (PreviewBodyView body in scene.Bodies)
        {
            if (!map.ContainsKey(body.PartId))
            {
                map[body.PartId] = map.Count;
            }
        }

        return map;
    }

    private static ImmutableArray<PreviewPlacedBodyItem> BuildBodies(
        PreviewSceneView scene,
        Dictionary<string, int> partIndexById,
        bool colorByPart)
    {
        var builder = ImmutableArray.CreateBuilder<PreviewPlacedBodyItem>(scene.Bodies.Length);
        for (int i = 0; i < scene.Bodies.Length; i++)
        {
            PreviewBodyView body = scene.Bodies[i];
            int argb = colorByPart
                ? PreviewPalette.DistinctArgbAt(partIndexById[body.PartId])
                : body.IsTailPiece
                    ? PreviewPalette.TailPieceArgb
                    : PreviewPalette.ArgbAt(0);
            int displayIndex = i + 1;
            bool tr = Loc.Current.Language == Loc.Turkish;
            string rollTag = Math.Abs(body.RollDegrees) > 1e-6
                ? FormattableString.Invariant($" · ⟲ {body.RollDegrees:0.#}°")
                : string.Empty;
            string interlockTag = body.IsInterlocked
                ? (tr ? " · [GEÇME]" : " · [INTERLOCK]")
                : string.Empty;
            string tailTag = tr ? " · [AYNADA SAĞLAM]" : " · [KEEP IN CHUCK]";
            string label = FormattableString.Invariant(
                $"#{displayIndex} {body.InstanceId} · {body.LengthMm:0.#} mm @ {body.StartMm:0.#} mm") +
                rollTag +
                interlockTag +
                (body.IsTailPiece ? tailTag : string.Empty);

            builder.Add(new PreviewPlacedBodyItem(
                displayIndex,
                body.InstanceId,
                body.PartId,
                body.StartMm,
                body.LengthMm,
                label,
                argb));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<PreviewLegendItem> BuildLegend(
        PreviewSceneView scene,
        Dictionary<string, int> partIndexById,
        bool colorByPart)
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
                colorByPart
                    ? PreviewPalette.DistinctArgbAt(partIndexById[partId])
                    : PreviewPalette.ArgbAt(0),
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
