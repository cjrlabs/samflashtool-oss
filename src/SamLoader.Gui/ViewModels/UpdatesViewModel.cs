using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SamLoader.Gui.Resources;
using SamLoader.Gui.Services;
using SamLoader.Gui.Updates;
using Velopack;

namespace SamLoader.Gui.ViewModels;

public enum UpdateState
{
    /// <summary>Running from a build folder (dev, portable copy) or without a signing key.</summary>
    Unavailable,
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    ReadyToRestart,
    Failed,
}

/// <summary>
/// Updates from the GitHub releases of the public repo via Velopack. Checks once at start (quietly); the user
/// decides when to download and restart. Only signed feeds are accepted (see <see cref="SignedWebSource"/>).
/// One channel only: betas are published as GitHub pre-releases, which "latest" never points at.
/// </summary>
public sealed partial class UpdatesViewModel : ObservableObject
{
    /// <summary>
    /// The newest non-pre-release GitHub release (a plain download, no API and no rate limit);
    /// SAMFLASHTOOL_UPDATE_FEED points a test install at a local server. Harmless to leave in release
    /// builds: a feed is only accepted with our signature. build/release.ps1 has the same URL.
    /// </summary>
    public static readonly Uri FeedUri = Environment.GetEnvironmentVariable("SAMFLASHTOOL_UPDATE_FEED") is { Length: > 0 } feed
        ? new Uri(feed.EndsWith('/') ? feed : feed + "/")
        : AppLinks.LatestReleaseDownload;

    private static readonly CompositeFormat AvailableFormat = CompositeFormat.Parse(Strings.UpdateAvailableFormat);
    private static readonly CompositeFormat DownloadingFormat = CompositeFormat.Parse(Strings.UpdateDownloadingFormat);
    private static readonly CompositeFormat VersionFormat = CompositeFormat.Parse(Strings.UpdateCurrentVersionFormat);
    private static readonly HttpClient Http = CreateHttpClient();

    /// <summary>The only channel; also used by installs from an old beta Setup.</summary>
    private const string Channel = "stable";

    private readonly Action<string> _log;
    private UpdateManager? _manager;
    private UpdateInfo? _update;

    public UpdatesViewModel(Action<string> log)
    {
        _log = log;
        CreateManager();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsAvailable), nameof(IsDownloading), nameof(IsReadyToRestart),
        nameof(CanCheck), nameof(IsUnavailable), nameof(HasUpdate))]
    private UpdateState _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private int _progress;

    /// <summary>Version on offer, e.g. "0.2.0".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _availableVersion;

    public string CurrentVersionText => string.Format(CultureInfo.CurrentCulture, VersionFormat,
        typeof(UpdatesViewModel).Assembly.GetName().Version?.ToString(3));

    public bool IsUnavailable => State == UpdateState.Unavailable;
    public bool IsAvailable => State == UpdateState.Available;
    public bool IsDownloading => State == UpdateState.Downloading;
    public bool IsReadyToRestart => State == UpdateState.ReadyToRestart;

    /// <summary>For the banner: something the user can act on.</summary>
    public bool HasUpdate => State is UpdateState.Available or UpdateState.Downloading or UpdateState.ReadyToRestart;

    public bool CanCheck => State is UpdateState.Idle or UpdateState.UpToDate or UpdateState.Failed or UpdateState.Available;

    public string StatusText => State switch
    {
        UpdateState.Unavailable => Strings.UpdateUnavailable,
        UpdateState.Checking => Strings.UpdateChecking,
        UpdateState.UpToDate => Strings.UpdateUpToDate,
        UpdateState.Available => string.Format(CultureInfo.CurrentCulture, AvailableFormat, AvailableVersion),
        UpdateState.Downloading => string.Format(CultureInfo.CurrentCulture, DownloadingFormat, AvailableVersion, Progress),
        UpdateState.ReadyToRestart => Strings.UpdateReady,
        UpdateState.Failed => Strings.UpdateFailedShort,
        _ => string.Empty,
    };

    /// <summary>Quiet check at start: failures only show in the log and on the tools page.</summary>
    public Task CheckOnStartAsync() => State == UpdateState.Unavailable ? Task.CompletedTask : CheckAsync();

    [RelayCommand]
    private async Task CheckAsync()
    {
        if (_manager is null || State is UpdateState.Checking or UpdateState.Downloading)
            return;

        State = UpdateState.Checking;
        try
        {
            _update = await _manager.CheckForUpdatesAsync();
            AvailableVersion = _update?.TargetFullRelease.Version.ToString();
            State = _update is null ? UpdateState.UpToDate : UpdateState.Available;
            if (_update is not null)
                _log(StatusText);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(Strings.UpdateCheckFailed, ex);
        }
    }

    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (_manager is null || _update is null || State != UpdateState.Available)
            return;

        State = UpdateState.Downloading;
        Progress = 0;
        try
        {
            await _manager.DownloadUpdatesAsync(_update, p => Dispatcher.UIThread.Post(() => Progress = p));
            State = UpdateState.ReadyToRestart;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(Strings.UpdateDownloadFailed, ex);
        }
    }

    [RelayCommand]
    private void Restart()
    {
        if (_manager is null || _update is null || State != UpdateState.ReadyToRestart)
            return;

        _manager.ApplyUpdatesAndRestart(_update.TargetFullRelease);
    }

    private void CreateManager()
    {
        try
        {
            var options = new UpdateOptions { ExplicitChannel = Channel };
            var manager = new UpdateManager(new SignedWebSource(FeedUri, Http), options);
            _manager = manager.IsInstalled && UpdateSignature.HasPublicKey ? manager : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException)
        {
            _log($"Update manager could not be created: {ex.Message}");
            _manager = null;
        }

        State = _manager is null ? UpdateState.Unavailable : UpdateState.Idle;
    }

    private void Fail(string message, Exception error)
    {
        var text = error is UpdateSignatureException ? Strings.UpdateSignatureFailed : message;
        _log($"{text} ({error.GetType().Name}: {error.Message})");
        State = UpdateState.Failed;
    }

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SamFlashTool/" + (typeof(UpdatesViewModel).Assembly.GetName().Version?.ToString(3) ?? "0"));
        return http;
    }
}
