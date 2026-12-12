using System;
using System.Diagnostics;
using System.Windows;
using Argent.Desktop.Localization;
using Argent.Desktop.Mvvm;

namespace Argent.Desktop.ViewModels;

/// <summary>
/// View model for the About dialog: application identity, author contact links, and open-source
/// license summary. External link launch and clipboard actions are injected so every command stays
/// unit-testable without opening a browser or touching the host clipboard.
/// </summary>
public sealed class AboutViewModel : ObservableObject
{
    public const string DefaultAppName = "Argent";
    public const string DefaultAuthorName = "Berke Altay";
    public const string DefaultLinkedInDisplay = "linkedin.com/in/berke-altay";
    public const string DefaultLinkedInUrl = "https://www.linkedin.com/in/berke-altay/";
    public const string DefaultEmailAddress = "alltayberke@gmail.com";
    public const string DefaultEmailUri = "mailto:" + DefaultEmailAddress;
    public const string DefaultGitHubDisplay = "github.com/TankTopGorilla/Argent";
    public const string DefaultGitHubUrl = "https://github.com/TankTopGorilla/Argent";
    public const string DefaultCopyrightLine = "MIT License · Copyright (c) 2026 Berke Altay";

    private readonly Action<string> _openUri;
    private readonly Action<string> _copyText;
    private string _statusMessage = string.Empty;

    public AboutViewModel(
        string? version = null,
        Action<string>? openUri = null,
        Action<string>? copyText = null)
    {
        Version = string.IsNullOrWhiteSpace(version) ? ShellViewModel.ResolveVersion() : version.Trim();
        _openUri = openUri ?? OpenWithShell;
        _copyText = copyText ?? CopyToClipboard;

        OpenLinkedInCommand = new RelayCommand(() => TryOpenUri(LinkedInUrl));
        OpenEmailCommand = new RelayCommand(() => TryOpenUri(EmailUri));
        CopyEmailCommand = new RelayCommand(CopyEmail);
        OpenGitHubCommand = new RelayCommand(() => TryOpenUri(GitHubUrl));
    }

    public string AppName => DefaultAppName;

    public string Version { get; }

    public string AuthorName => DefaultAuthorName;

    public string LinkedInDisplay => DefaultLinkedInDisplay;

    public string LinkedInUrl => DefaultLinkedInUrl;

    public string EmailAddress => DefaultEmailAddress;

    public string EmailUri => DefaultEmailUri;

    public string GitHubDisplay => DefaultGitHubDisplay;

    public string GitHubUrl => DefaultGitHubUrl;

    public string CopyrightLine => DefaultCopyrightLine;

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatusMessage));
            }
        }
    }

    public bool HasStatusMessage => !string.IsNullOrEmpty(_statusMessage);

    public RelayCommand OpenLinkedInCommand { get; }

    public RelayCommand OpenEmailCommand { get; }

    public RelayCommand CopyEmailCommand { get; }

    public RelayCommand OpenGitHubCommand { get; }

    private void TryOpenUri(string uri)
    {
        try
        {
            _openUri(uri);
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            StatusMessage = $"{Loc.Current["About.OpenFailed"]} {ex.Message}";
        }
    }

    private void CopyEmail()
    {
        try
        {
            _copyText(EmailAddress);
            StatusMessage = Loc.Current["About.EmailCopied"];
        }
        catch (Exception ex)
        {
            StatusMessage = $"{Loc.Current["About.OpenFailed"]} {ex.Message}";
        }
    }

    private static void OpenWithShell(string uri)
    {
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
    }

    private static void CopyToClipboard(string text)
    {
        Clipboard.SetText(text);
    }
}
