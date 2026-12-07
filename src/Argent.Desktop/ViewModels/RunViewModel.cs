using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Argent.Application;
using Argent.Desktop.Localization;
using Argent.Desktop.Mvvm;

namespace Argent.Desktop.ViewModels;

/// <summary>
/// One prototype run, wrapped for a screen: phase text, elapsed time, cancel and back.
/// The runner is a delegate so tests never touch the isolated recognition worker.
/// </summary>
public delegate Task<PrototypeResult> PrototypeRun(
    PrototypeOptions options,
    CancellationToken cancellationToken,
    IProgress<RunProgress>? progress);

public sealed class RunViewModel : ObservableObject, IDisposable
{
    private readonly PrototypeRun _runner;
    private readonly CancellationTokenSource _cancellation;
    private readonly bool _ownsCancellation;
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _ticker;
    private readonly EventHandler _tickHandler;
    private readonly IProgress<RunProgress> _progress;
    private bool _disposed;

    private string _phaseText = "starting";
    private bool _isRunning;
    private bool _isFinished;
    private bool _hasError;
    private bool _isCancelled;
    private string? _errorMessage;
    private PrototypeResult? _result;

    public RunViewModel(
        PrototypeOptions options,
        PrototypeRun runner,
        CancellationTokenSource? cancellation = null)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _ownsCancellation = cancellation is null;
        _cancellation = cancellation ?? new CancellationTokenSource();
        _progress = new ProgressRelay(this);

        _tickHandler = (_, _) => OnPropertyChanged(nameof(StatusText));
        _ticker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _ticker.Tick += _tickHandler;

        CancelCommand = new RelayCommand(Cancel, () => IsRunning && !_cancellation.IsCancellationRequested);
        BackCommand = new RelayCommand(GoBack, () => IsFinished);
        PropertyChangedEventManager.AddHandler(Loc.Current, OnLanguageChanged, nameof(Loc.Language));
    }

    /// <summary>The run finished successfully with this result.</summary>
    public event EventHandler<PrototypeResult>? Completed;

    /// <summary>The run failed; <see cref="ErrorMessage"/> carries the reason.</summary>
    public event EventHandler? Failed;

    /// <summary>The run was cancelled through <see cref="CancelCommand"/>.</summary>
    public event EventHandler? Cancelled;

    /// <summary>The user asked to leave the run screen.</summary>
    public event EventHandler? BackRequested;

    public PrototypeOptions Options { get; }

    public PrototypeResult? Result
    {
        get => _result;
        private set => SetProperty(ref _result, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public bool IsFinished
    {
        get => _isFinished;
        private set
        {
            if (SetProperty(ref _isFinished, value))
            {
                BackCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasError
    {
        get => _hasError;
        private set => SetProperty(ref _hasError, value);
    }

    public bool IsCancelled
    {
        get => _isCancelled;
        private set => SetProperty(ref _isCancelled, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    /// <summary>Phase detail plus elapsed seconds, e.g. "recognizing: 19 parts · 12s".</summary>
    public string StatusText => $"{LocalizePhase(_phaseText)} · {_clock.Elapsed.TotalSeconds:0}s";

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) =>
        OnPropertyChanged(nameof(StatusText));

    private static string LocalizePhase(string phaseText)
    {
        if (Loc.Current.Language != Loc.Turkish)
        {
            return phaseText;
        }

        return phaseText switch
        {
            "starting" => "başlatılıyor",
            "done" => "tamamlandı",
            "cancelled" => "iptal edildi",
            "failed" => "başarısız",
            "cancelling" => "iptal ediliyor",
            _ => phaseText,
        };
    }

    public RelayCommand CancelCommand { get; }

    public RelayCommand BackCommand { get; }

    public async Task RunAsync()
    {
        if (IsRunning || IsFinished)
        {
            return;
        }

        IsRunning = true;
        _clock.Start();
        _ticker.Start();
        CancelCommand.RaiseCanExecuteChanged();

        try
        {
            Result = await Task.Run(() => _runner(Options, _cancellation.Token, _progress)).ConfigureAwait(true);
            _phaseText = "done";
            IsFinished = true;
            OnPropertyChanged(nameof(StatusText));
            Completed?.Invoke(this, Result);
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
        {
            _phaseText = "cancelled";
            IsCancelled = true;
            IsFinished = true;
            OnPropertyChanged(nameof(StatusText));
            Cancelled?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
            IsFinished = true;
            _phaseText = "failed";
            OnPropertyChanged(nameof(StatusText));
            Failed?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _clock.Stop();
            _ticker.Stop();
            IsRunning = false;
            OnPropertyChanged(nameof(StatusText));
            CancelCommand.RaiseCanExecuteChanged();
        }
    }

    private void Cancel()
    {
        if (_disposed || !IsRunning || _cancellation.IsCancellationRequested)
        {
            return;
        }

        _phaseText = "cancelling";
        OnPropertyChanged(nameof(StatusText));
        _cancellation.Cancel();
        CancelCommand.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        PropertyChangedEventManager.RemoveHandler(Loc.Current, OnLanguageChanged, nameof(Loc.Language));
        _ticker.Stop();
        _ticker.Tick -= _tickHandler;
        _clock.Stop();
        if (_ownsCancellation)
        {
            _cancellation.Dispose();
        }
    }

    private void GoBack() => BackRequested?.Invoke(this, EventArgs.Empty);

    private void ApplyProgress(RunProgress progress)
    {
        System.Windows.Threading.Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action<RunProgress>(ApplyProgress), progress);
            return;
        }

        _phaseText = string.IsNullOrWhiteSpace(progress.Detail)
            ? progress.Phase
            : $"{progress.Phase}: {progress.Detail}";
        OnPropertyChanged(nameof(StatusText));
    }

    private sealed class ProgressRelay : IProgress<RunProgress>
    {
        private readonly RunViewModel _owner;

        public ProgressRelay(RunViewModel owner) => _owner = owner;

        public void Report(RunProgress value) => _owner.ApplyProgress(value);
    }
}
