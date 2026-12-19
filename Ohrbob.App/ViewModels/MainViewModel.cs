using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Ohrbob.App.Services;
using Ohrbob.App.Models;
using Serilog;

namespace Ohrbob.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    public sealed record BufferOption(int Minutes, string Label);

    /// <summary>The hosted ohrbob.org page that starts the connect flow.</summary>
    public const string AppConnectPath = "/connect/app";

    private readonly ConfigService _configService;
    private readonly OhrbobClient _client;
    private readonly IAudioPlayer _player;
    private readonly IUriLauncher _uriLauncher;
    private readonly IQrScanner? _qrScanner;
    private readonly Action<Action> _dispatch;
    private readonly EpisodeDownloadService _downloads;
    private readonly OfflineStateService _offlineState;
    private readonly INetworkMonitor _networkMonitor;
    private bool _watchingNetwork;
    private readonly SemaphoreSlim _downloadSyncGate = new(1, 1);
    private readonly object _downloadSyncLock = new();
    private OfflineSnapshot? _snapshot;
    private string? _lastSavedSnapshotSignature;
    private bool _isRestoringSnapshot;
    private StationWithFeedsDto? _previousSelectedStation;
    private Task? _downloadSyncTask;
    private string? _lastDownloadSignature;
    private int _playlistGeneration;
    private int _stationGeneration;
    private int _openStationGeneration;
    private Task _stationSwitchTask = Task.CompletedTask;
    private string? _playlistStationId;
    private bool _playlistHostPaceEnabled;
    private bool _playlistIsAging;
    private string? _pendingServerUrl;
    private string? _pendingStreamToken;
    private string? _loadedStreamUri;
    private string? _loadingStreamUri;
    private int _lastSyncedPosition;
    private DispatcherTimer? _syncTimer;
    private DispatcherTimer? _statusTimer;
    private bool _isPollingStatus;
    private int _statusPollFailures;
    private DispatcherTimer? _reconnectTimer;
    private int _reconnectAttempts;
    private bool _isReconnecting;
    private DateTime _lastNavigationReconnectAt = DateTime.MinValue;
    private static readonly TimeSpan NavigationReconnectCooldown = TimeSpan.FromSeconds(5);
    private DispatcherTimer? _refreshIndicatorTimer;
    private bool _isSyncingProgress;
    private DateTime _lastRefreshAt = DateTime.MinValue;
    private static readonly TimeSpan RefreshCooldown = TimeSpan.FromSeconds(10);
    private bool _isUpdatingPositionFromPlayer;
    private bool _isScrubbing;
    private bool _isUpdatingStateFromPlayer;
    private double? _currentStartMarkerSeconds;
    private double? _currentEndMarkerOffsetSeconds;
    private bool _endMarkerReached;
    private bool _isAdvancing;

    /// <summary>Seconds to skip at the start of the current feed's episodes.</summary>
    internal double? CurrentStartMarkerSeconds => _currentStartMarkerSeconds;

    /// <summary>Seconds to cut from the end of the current feed's episodes.</summary>
    internal double? CurrentEndMarkerOffsetSeconds => _currentEndMarkerOffsetSeconds;

    private string? _externalPlaybackStationId;
    private bool _isSkipping;
    private bool _suppressBufferSave;
    private bool _suppressPrefetchSave;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanControlPlayback))]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isOffline;

    [ObservableProperty]
    private string? _offlineMessage;

    [ObservableProperty]
    private bool _isAdvancedMode;

    [ObservableProperty]
    private bool _isReplaceConfirmationVisible;

#if DEBUG
    [ObservableProperty]
    private string _serverUrlInput = "http://10.0.2.2:5002";

    [ObservableProperty]
    private string _tokenInput = "00ef0bbf-8177-4f5d-b308-b2843ab09d0c";
#else
    [ObservableProperty]
    private string _serverUrlInput = "https://player.ohrbob.org";

    [ObservableProperty]
    private string _tokenInput = "";
#endif

    [ObservableProperty]
    private string _deepLinkInput = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnectionError))]
    [NotifyPropertyChangedFor(nameof(ShowStationsEmptyState))]
    [NotifyPropertyChangedFor(nameof(StationsEmptyTitle))]
    [NotifyPropertyChangedFor(nameof(StationsEmptyHint))]
    private string? _connectionErrorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStations))]
    [NotifyPropertyChangedFor(nameof(ShowStationsEmptyState))]
    private ObservableCollection<StationWithFeedsDto> _stations = new();

    public bool HasStations => Stations.Count > 0;

    public bool HasConnectionError => !string.IsNullOrWhiteSpace(ConnectionErrorMessage);

    public bool HasProfile => !string.IsNullOrWhiteSpace(ProfileName);

    /// <summary>Show the empty grid only when there is no error to explain it.</summary>
    public bool ShowStationsEmptyState => !HasStations && !HasConnectionError;

    public string StationsEmptyTitle => HasProfile
        ? "no stations in this profile"
        : "no stations yet";

    public string StationsEmptyHint => HasProfile
        ? $"Add stations to {ProfileName} in the Ohrbob web app, then refresh."
        : "Create a station in the Ohrbob web app, then refresh.";

    [ObservableProperty]
    private bool _isReconnectSuggested;

    /// <summary>The running build's version, stamped in at compile time.</summary>
    public string AppVersionLabel => AppInfo.DisplayVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanControlPlayback))]
    private StationWithFeedsDto? _selectedStation;

    /// <summary>
    /// True when there is an active station whose playback the transport
    /// controls can act on. The macOS Playback menu uses this to grey out its
    /// items on the station grid, where no episode is loaded yet.
    /// </summary>
    public bool CanControlPlayback =>
        IsConnected && SelectedStation?.Station?.Id is not null;

    /// <summary>The Metro shell starts on the station grid and zooms into the player.</summary>
    [ObservableProperty]
    private bool _isNowPlayingOpen;

    /// <summary>True while a newly selected station's player data is still loading.</summary>
    [ObservableProperty]
    private bool _isStationLoading;

    /// <summary>
    /// How long a station switch may take before the player opens with a loader.
    /// Keep this short: the player already has a loading veil, so waiting on the
    /// grid only makes the tap feel unresponsive.
    /// </summary>
    internal TimeSpan StationOpenDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>The pending station switch/open sequence, exposed for tests.</summary>
    internal Task StationOpenTask { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Completes once the new station's playback-critical status has been applied,
    /// before the slower playlist refresh. Exposed for tests.
    /// </summary>
    internal Task StationPlaybackReadyTask { get; private set; } = Task.CompletedTask;

    /// <summary>On narrow screens, true slides the playlist panorama into view.</summary>
    [ObservableProperty]
    private bool _isPlaylistOpen;

    /// <summary>The station whose settings modal is open. Long-press does not switch playback.</summary>
    [ObservableProperty]
    private StationWithFeedsDto? _settingsStation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedEpisodeActionLabel))]
    private PlaylistItem? _selectedEpisodeForActions;

    [ObservableProperty]
    private bool _isEpisodeActionsOpen;

    public string SelectedEpisodeActionLabel =>
        SelectedEpisodeForActions?.IsCompleted == true ? "Mark as uncompleted" : "Mark as completed";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentEpisodePublishedAtLabel))]
    private string _currentEpisodeId = "";

    [ObservableProperty]
    private string _currentEpisodeTitle = "No Track Selected";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileInitial))]
    [NotifyPropertyChangedFor(nameof(ProfileColorHex))]
    [NotifyPropertyChangedFor(nameof(HasProfile))]
    [NotifyPropertyChangedFor(nameof(StationsEmptyTitle))]
    [NotifyPropertyChangedFor(nameof(StationsEmptyHint))]
    private string _profileName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileColorHex))]
    private string _profileColor = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfilePortrait))]
    private string _profilePortraitUrl = "";

    public bool HasProfilePortrait => !string.IsNullOrWhiteSpace(ProfilePortraitUrl);

    public string ProfileInitial => ProfileColors.Initial(ProfileName);

    public string ProfileColorHex => ProfileColors.Resolve(ProfileColor, ProfileName);

    [ObservableProperty]
    private string _currentEpisodeDescription = "Please choose a station to start listening.";

    [ObservableProperty]
    private string? _currentEpisodeCoverUrl;

    [ObservableProperty]
    private string? _currentEpisodeStreamUri;

    [ObservableProperty]
    private string? _nextEpisodeTitle;

    /// <summary>The publish date of the episode playing now, formatted for display.</summary>
    public string? CurrentEpisodePublishedAtLabel =>
        PlaylistItems.FirstOrDefault(item => item.EpisodeId == CurrentEpisodeId)?.PublishedAtLabel;

    private static readonly IReadOnlyList<BufferOption> AllBufferOptions = new[]
    {
        new BufferOption(0, "Off"),
        new BufferOption(10, "10 min"),
        new BufferOption(15, "15 min"),
        new BufferOption(30, "30 min"),
        new BufferOption(60, "60 min"),
        new BufferOption(120, "120 min"),
    };

    public IReadOnlyList<BufferOption> BufferOptions => AllBufferOptions;

    [ObservableProperty]
    private BufferOption _selectedBufferOption = AllBufferOptions[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentEpisodePublishedAtLabel))]
    private ObservableCollection<PlaylistItem> _playlistItems = new();

    [ObservableProperty]
    private string? _downloadBlockedReason;

    [ObservableProperty]
    private string? _downloadStatusMessage;

    [ObservableProperty]
    private bool _isDownloadEnabled;

    [ObservableProperty]
    private bool _prefetchNextEnabled = true;

    [ObservableProperty]
    private bool _isBufferSelectionEnabled;

    [ObservableProperty]
    private bool _isPlaylistUnavailable;

    [ObservableProperty]
    private bool _isPlaylistLoading;

    [ObservableProperty]
    private bool _isPlaylistEmpty;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private bool _isUpNextOpen;

    [ObservableProperty]
    private bool _isRefreshIndicatorVisible;

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private bool _isBuffering;

    [ObservableProperty]
    private int _positionSeconds;

    // 0..100 for the slider; the player expects 0..1.
    [ObservableProperty]
    private int _volume = 100;

    partial void OnVolumeChanged(int value) => _player.Volume = Math.Clamp(value, 0, 100) / 100f;

    partial void OnIsUpNextOpenChanged(bool value)
    {
        TryRecoverOnUserAction();

        if (!value || !IsConnected || IsOffline) return;

        // Let the panel start sliding in, then fetch the newest queue. Only the
        // playlist is refreshed: the panel is about to show it and stations/status
        // are already kept current by their own timers.
        _dispatch(() => _ = RefreshPlaylistAsync());
    }

    [ObservableProperty]
    private int _durationSeconds;

    // The slider's upper bound. It may exceed DurationSeconds while the player
    // reports a position past a stale/unknown duration; clamping there would
    // write the clamped value back into PositionSeconds and seek in a loop.
    [ObservableProperty]
    private int _seekMaximum;

    [ObservableProperty]
    private string _positionText = "00:00";

    [ObservableProperty]
    private string _durationText = "00:00";

    [ObservableProperty]
    private bool _isPortrait;

    [ObservableProperty]
    private bool _isSidebarOpen = true;

    [ObservableProperty]
    private bool _canScanQrCode;

    [RelayCommand]
    private async Task ScanQrCodeAsync()
    {
        if (_qrScanner is not { IsAvailable: true } scanner) return;

        try
        {
            var text = await scanner.ScanAsync();
            if (string.IsNullOrWhiteSpace(text)) return;

            if (!TryParseConnectDeepLink(text, out _, out _))
            {
                ConnectionErrorMessage = "That QR code is not an Ohrbob connection code.";
                return;
            }

            ApplyDeepLink(text);
        }
        catch (OperationCanceledException)
        {
            // The user closed the scanner.
        }
        catch (Exception ex)
        {
            ConnectionErrorMessage = $"Could not scan the QR code: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenStation(StationWithFeedsDto? station)
    {
        if (station?.Station?.Id is not { } stationId) return;

        TryRecoverOnUserAction();

        // Request the new station first; the zoom waits for its player and
        // playlist data so the old station's content never flashes.
        SelectedStation = station;
        IsSettingsOpen = false;
        SettingsStation = null;
        IsEpisodeActionsOpen = false;
        IsUpNextOpen = false;
        IsPlaylistOpen = false;

        StationOpenTask = OpenStationWhenReadyAsync(stationId);
    }

    internal async Task<ExternalPlaybackRequest?> OpenStationForExternalPlaybackAsync(string stationId)
    {
        var station = Stations.FirstOrDefault(s => s.Station?.Id == stationId);
        if (station is null)
            return null;

        _externalPlaybackStationId = stationId;
        try
        {
            OpenStation(station);
            await StationPlaybackReadyTask;

            if (SelectedStation?.Station?.Id != stationId ||
                string.IsNullOrEmpty(CurrentEpisodeStreamUri))
                return null;

            IsPlaying = true;
            var startPosition = EpisodeMarkerPolicy.ResolveStartPosition(
                _currentStartMarkerSeconds, PositionSeconds, DurationSeconds);
            return new ExternalPlaybackRequest(
                CurrentEpisodeStreamUri,
                CurrentEpisodeTitle,
                SelectedStation?.Station?.Name,
                CurrentEpisodeCoverUrl,
                startPosition);
        }
        finally
        {
            _externalPlaybackStationId = null;
        }
    }

    private async Task OpenStationWhenReadyAsync(string stationId)
    {
        var generation = ++_openStationGeneration;
        IsStationLoading = false;

        var switchTask = _stationSwitchTask;
        var slow = !switchTask.IsCompleted &&
                   await Task.WhenAny(switchTask, Task.Delay(StationOpenDelay)) != switchTask;
        if (slow && switchTask.IsCompleted)
            slow = false;

        if (generation != _openStationGeneration ||
            SelectedStation?.Station?.Id != stationId)
            return;

        if (slow)
            IsStationLoading = true;

        IsNowPlayingOpen = true;

        if (!slow) return;

        try
        {
            await switchTask;
        }
        catch
        {
            // SwitchStationAsync handles its own failures.
        }

        if (generation != _openStationGeneration) return;
        IsStationLoading = false;
    }

    [RelayCommand]
    private void ShowStations()
    {
        TryRecoverOnUserAction();

        // Backing out while a station is still loading must not zoom in later.
        _openStationGeneration++;
        IsStationLoading = false;
        IsNowPlayingOpen = false;
        IsPlaylistOpen = false;
        IsSettingsOpen = false;
        SettingsStation = null;
        IsEpisodeActionsOpen = false;
        SelectedEpisodeForActions = null;
        IsUpNextOpen = false;
    }

    [RelayCommand]
    private void ShowPlaylist()
    {
        TryRecoverOnUserAction();
        IsPlaylistOpen = true;
    }

    /// <summary>
    /// Reopens the full player for the active station without switching stations
    /// or restarting playback. Used by the mini player on the station grid.
    /// </summary>
    [RelayCommand]
    private void OpenNowPlaying()
    {
        if (!CanControlPlayback) return;

        TryRecoverOnUserAction();
        IsSettingsOpen = false;
        SettingsStation = null;
        IsEpisodeActionsOpen = false;
        IsUpNextOpen = false;
        IsPlaylistOpen = false;
        IsNowPlayingOpen = true;
    }

    [RelayCommand]
    private void HidePlaylist() => IsPlaylistOpen = false;

    [RelayCommand]
    private void OpenSettings()
    {
        TryRecoverOnUserAction();
        SettingsStation = SelectedStation;
        if (SelectedStation?.Station?.Id is { } stationId)
            RestoreStationOptions(stationId);
        IsUpNextOpen = false;
        IsEpisodeActionsOpen = false;
        IsSettingsOpen = true;
    }

    /// <summary>Long-press a station tile to inspect settings without making it active.</summary>
    [RelayCommand]
    private void OpenStationSettingsFor(StationWithFeedsDto? station)
    {
        if (station?.Station?.Id is not { } stationId) return;

        TryRecoverOnUserAction();
        SettingsStation = station;
        RestoreStationOptions(stationId);
        IsEpisodeActionsOpen = false;
        IsUpNextOpen = false;
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void CloseSettings()
    {
        IsSettingsOpen = false;
        SettingsStation = null;
    }

    [RelayCommand]
    private void OpenEpisodeActions(PlaylistItem? item)
    {
        if (item is null) return;

        TryRecoverOnUserAction();
        SelectedEpisodeForActions = item;
        IsSettingsOpen = false;
        IsEpisodeActionsOpen = true;
    }

    [RelayCommand]
    private void CloseEpisodeActions()
    {
        IsEpisodeActionsOpen = false;
        SelectedEpisodeForActions = null;
    }

    [RelayCommand]
    private async Task ToggleEpisodeCompletionAsync()
    {
        if (SelectedEpisodeForActions is not { } item) return;

        item.IsCompleted = !item.IsCompleted;
        OnPropertyChanged(nameof(SelectedEpisodeActionLabel));
        SaveOfflineSnapshot();

        if (!IsConnected || IsOffline) return;

        try
        {
            await _client.SetEpisodeCompletedAsync(item.EpisodeId, item.IsCompleted);
        }
        catch
        {
            // Keep the local state: older servers do not expose completion writes.
        }
    }

    [RelayCommand]
    private void ToggleUpNext()
    {
        IsUpNextOpen = !IsUpNextOpen;
        if (IsUpNextOpen)
        {
            IsSettingsOpen = false;
            IsEpisodeActionsOpen = false;
        }
    }

    [RelayCommand]
    private void CloseUpNext() => IsUpNextOpen = false;

    [RelayCommand]
    private void ToggleSidebar()
    {
        IsSidebarOpen = !IsSidebarOpen;
    }

    public MainViewModel() : this(new ConfigService(), null)
    {
    }

    public MainViewModel(ConfigService configService, OhrbobClient? client)
        : this(configService, client, null)
    {
    }

    public MainViewModel(ConfigService configService, OhrbobClient? client, IUriLauncher? uriLauncher = null, IAudioPlayer? player = null, Action<Action>? dispatch = null,
        EpisodeDownloadService? downloads = null, OfflineStateService? offlineState = null, IQrScanner? qrScanner = null,
        INetworkMonitor? networkMonitor = null)
    {
        _configService = configService;
        _uriLauncher = uriLauncher ?? new AppUriLauncher();
        _qrScanner = qrScanner ?? QrScannerProvider.Current;
        CanScanQrCode = _qrScanner?.IsAvailable == true;
        _dispatch = dispatch ?? (action => Dispatcher.UIThread.Post(action));
        _downloads = downloads ?? new EpisodeDownloadService();
        _offlineState = offlineState ?? new OfflineStateService();
        _networkMonitor = networkMonitor ?? NetworkMonitorProvider.Current ?? new ManagedNetworkMonitor();
        var handler = new HttpClientHandler();

        // Only bypass if running locally or in a specific dev environment
        bool isDevelopment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Development";

        #if DEBUG
        
        handler.ServerCertificateCustomValidationCallback = (message, cert, chain, errors) => true;
        #endif

        
        _client = client ?? new OhrbobClient(_configService, handler);

        Stations.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasStations));
            OnPropertyChanged(nameof(ShowStationsEmptyState));
        };

        _player = player ?? AudioPlayerHost.Factory?.Invoke() ?? new SoundFlowAudioPlayer();
        _player.PositionChanged += OnPlayerOnPositionChanged;
        _player.DurationChanged += OnPlayerOnDurationChanged;
        _player.PlaybackStateChanged += OnPlayerOnPlaybackStateChanged;
        _player.PlaybackEnded += OnPlayerPlaybackEnded;

        // Platform heads publish incoming ohrbob:// links here; marshal onto the
        // UI thread because they arrive from non-UI sources (argv, intents).
        DeepLinkRouter.Subscribe(uri => Dispatcher.UIThread.Post(() => ApplyDeepLink(uri)));

        if (Avalonia.Controls.Design.IsDesignMode)
            return;

        SetupTimers();

        if (!string.IsNullOrEmpty(_configService.ServerUrl) && !string.IsNullOrEmpty(_configService.StreamToken))
        {
            ServerUrlInput = _configService.ServerUrl;
            TokenInput = _configService.StreamToken;
            IsConnected = true;

            // Restore the cached player before the network call so an unreachable
            // server still shows the last station instead of an empty player.
            try
            {
                _snapshot = _offlineState.Load();
                if (_snapshot != null) ApplySnapshot(_snapshot);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to restore the offline snapshot");
            }

            _ = InitializeAppAsync(keepConnectedOnFailure: true);
        }
    }

    private void OnPlayerOnPositionChanged(object? s, int pos)
    {
        _dispatch(() =>
        {
            // The user is dragging the progress slider: the timer's position must
            // not pull the thumb away from the scrub target.
            if (_isScrubbing)
                return;

            _isUpdatingPositionFromPlayer = true;
            try
            {
                PositionSeconds = pos;
            }
            finally
            {
                _isUpdatingPositionFromPlayer = false;
            }

            TryAdvancePastEndMarker();
        });
    }

    /// <summary>
    /// Pauses player-position updates while the progress slider is dragged so the
    /// UI does not seek on every pointer tick.
    /// </summary>
    public void BeginScrub() => _isScrubbing = true;

    /// <summary>
    /// Commits a single seek at the slider's final position after a drag.
    /// </summary>
    public void EndScrub()
    {
        if (!_isScrubbing)
            return;

        _isScrubbing = false;
        ApplyUserSeek(PositionSeconds);
    }

    private void ApplyUserSeek(int value)
    {
        try
        {
            if (Math.Abs(_player.PositionSeconds - value) > 2)
            {
                _player.Seek(value);
            }
        }
        catch
        {
            // Ignore player exceptions
        }

        SaveOfflineSnapshotIfChanged();
        if (!IsPlaying)
            _ = SyncProgressAsync(allowPaused: true);
    }

    private void OnPlayerOnDurationChanged(object? s, int dur)
    {
        _dispatch(() =>
        {
            DurationSeconds = dur;
            TryAdvancePastEndMarker();
        });
    }

    /// <summary>
    /// Moves to the next episode once playback reaches the start of the outro.
    /// The end offset is measured backwards from the recording's end.
    /// </summary>
    private void TryAdvancePastEndMarker()
    {
        if (_endMarkerReached || !IsPlaying || _isSkipping || _isAdvancing)
            return;

        if (!EpisodeMarkerPolicy.HasReachedEnd(
                _currentEndMarkerOffsetSeconds,
                PositionSeconds,
                DurationSeconds,
                _currentStartMarkerSeconds))
            return;

        _endMarkerReached = true;
        Log.Information(
            "Reached outro marker at {PositionSeconds}s of {DurationSeconds}s; advancing",
            PositionSeconds,
            DurationSeconds);
        _ = ContinueAfterEndAsync();
    }

    private void OnPlayerOnPlaybackStateChanged(object? s, bool state)
    {
        _dispatch(() =>
        {
            if (IsBuffering && !state) return; // Ignore internal stops during load

            _isUpdatingStateFromPlayer = true;
            try
            {
                IsPlaying = state;
            }
            finally
            {
                _isUpdatingStateFromPlayer = false;
            }
        });
    }

    private void OnPlayerPlaybackEnded(object? s, EventArgs e)
    {
        _dispatch(() => _ = ContinueAfterEndAsync());
    }

    private async Task ContinueAfterEndAsync()
    {
        if (_isAdvancing)
            return;

        _isAdvancing = true;
        try
        {
            var previousUri = CurrentEpisodeStreamUri;

            if (IsOffline)
            {
                if (AdvanceOffline()) return;
            }
            else if (await SkipAsync(_client.NextAsync))
            {
                // If the server moved us on to another stream, start it. Otherwise stop
                // here: the old stream has ended and there is nothing left to play.
                IsPlaying = !string.IsNullOrEmpty(CurrentEpisodeStreamUri) && CurrentEpisodeStreamUri != previousUri;
                return;
            }
            else if (AdvanceOffline())
            {
                return;
            }

            IsPlaying = false;
        }
        finally
        {
            _isAdvancing = false;
        }
    }

    private void SetupTimers()
    {
        // Android Auto can construct the view model on a thread-pool thread before
        // the UI exists (AutoMediaBrowserService). DispatcherTimer defaults to the
        // dispatcher of that thread, which has no loop, so these timers would never
        // tick. Bind them to the UI dispatcher explicitly.
        _syncTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.UIThread)
        {
            Interval = TimeSpan.FromSeconds(10)
        };
        _syncTimer.Tick += async (s, e) =>
        {
            // Keep the local resume point current even when the server is gone.
            SaveOfflineSnapshotIfChanged();

            await SyncProgressAsync();
        };

        // Pull the server's status regularly so changes made elsewhere (web UI or
        // another device) show up without a manual refresh.
        _statusTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.UIThread)
        {
            Interval = TimeSpan.FromSeconds(15)
        };
        _statusTimer.Tick += async (s, e) => await PollStatusAsync();

        _refreshIndicatorTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.UIThread)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _refreshIndicatorTimer.Tick += (s, e) =>
        {
            IsRefreshIndicatorVisible = false;
            _refreshIndicatorTimer.Stop();
        };

        _reconnectTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.UIThread)
        {
            Interval = TimeSpan.FromSeconds(15)
        };
        _reconnectTimer.Tick += async (s, e) => await TryReconnectNowAsync();

        ApplyStatusInterval();
    }

    /// <summary>Exposed so tests can verify the timer is bound to the UI dispatcher.</summary>
    internal Dispatcher? SyncTimerDispatcher => _syncTimer?.Dispatcher;

    internal bool IsSyncTimerEnabled => _syncTimer?.IsEnabled == true;

    internal bool IsStatusTimerEnabled => _statusTimer?.IsEnabled == true;

    internal bool IsWatchingNetwork => _watchingNetwork;

    internal bool IsReconnectTimerEnabled => _reconnectTimer?.IsEnabled == true;

    internal TimeSpan ReconnectInterval => _reconnectTimer?.Interval ?? TimeSpan.Zero;

    /// <summary>
    /// Pushes the local playhead to the server. The periodic timer and an explicit
    /// pause/stop both call this; only one request may run at a time.
    /// </summary>
    internal async Task SyncProgressAsync(bool allowPaused = false)
    {
        if (_isSyncingProgress) return;

        var stationId = SelectedStation?.Station?.Id;
        var episodeId = CurrentEpisodeId;
        if (!IsConnected || (!IsPlaying && !allowPaused) ||
            string.IsNullOrEmpty(stationId) || string.IsNullOrEmpty(episodeId) ||
            string.IsNullOrEmpty(CurrentEpisodeStreamUri))
        {
            return;
        }

        _isSyncingProgress = true;
        try
        {
            await _client.SyncStatusAsync(episodeId, stationId, PositionSeconds);
        }
        catch
        {
            // Transient sync errors are retried on the next tick.
        }
        finally
        {
            _isSyncingProgress = false;
        }
    }

    partial void OnPositionSecondsChanged(int value)
    {
        PositionText = FormatTime(value);
        SeekMaximum = Math.Max(DurationSeconds, value);

        if (!_isUpdatingPositionFromPlayer && !_isScrubbing)
            ApplyUserSeek(value);

        _lastSyncedPosition = value;
    }

    private async Task LoadAudioUrlAsync(string url)
    {
        if (string.IsNullOrEmpty(url) || _loadingStreamUri == url) return;

        _loadingStreamUri = url;
        try
        {
            IsBuffering = true;
            _player.Stop();

            var downloadsBlocked = DownloadsBlocked;
            var localPath = ActiveStationId is { } stationId && !downloadsBlocked && !string.IsNullOrEmpty(CurrentEpisodeId)
                ? _downloads.GetDownloadedPath(stationId, CurrentEpisodeId)
                : null;

            await _player.Load(localPath ?? url);
            _loadedStreamUri = url;

            var startPosition = EpisodeMarkerPolicy.ResolveStartPosition(
                _currentStartMarkerSeconds, PositionSeconds, DurationSeconds);
            if (startPosition > 0)
            {
                Log.Information("Seeking player to start position: {PositionSeconds}", startPosition);
                _player.Seek(startPosition);
            }
            
            if (IsPlaying)
            {
                _player.Play();
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to load audio stream: {ex.Message}");
            if (_loadingStreamUri == url) IsPlaying = false;
        }
        finally
        {
            if (_loadingStreamUri == url) _loadingStreamUri = null;
            IsBuffering = false;
        }
    }

    partial void OnIsPlayingChanged(bool value)
    {
        UpdatePlaybackTimers(value);

        if (!value)
        {
            // Store the exact position where the user stopped, rather than
            // waiting for the next periodic tick (the process may be killed
            // as soon as Android Auto disconnects).
            SaveOfflineSnapshotIfChanged();
            _ = SyncProgressAsync(allowPaused: true);
        }

        if (_isUpdatingStateFromPlayer) return;

        if (value && !IsOffline)
            TryRecoverOnUserAction();

        if (_externalPlaybackStationId is { } externalStationId &&
            externalStationId == SelectedStation?.Station?.Id)
            return;

        try
        {
            if (value)
            {
                if (!string.IsNullOrEmpty(CurrentEpisodeStreamUri))
                {
                    if (_loadedStreamUri != CurrentEpisodeStreamUri || _player.CurrentUrl is null)
                    {
                        _ = LoadAudioUrlAsync(CurrentEpisodeStreamUri);
                    }
                    else
                    {
                        _player.Play();
                    }
                }
            }
            else
            {
                _player.Pause();
            }
        }
        catch
        {
            // Safe fallback
        }
    }

    private void UpdatePlaybackTimers(bool playing)
    {
        if (playing)
        {
            if (IsConnected)
                _syncTimer?.Start();
        }
        else
        {
            _syncTimer?.Stop();
        }

        ApplyStatusInterval();
    }

    internal TimeSpan StatusInterval => _statusTimer?.Interval ?? TimeSpan.Zero;

    internal int StatusPollFailures => _statusPollFailures;

    private void ApplyStatusInterval()
    {
        if (_statusTimer is null)
            return;

        var baseSeconds = IsPlaying ? 15 : 60;
        var exponent = Math.Min(_statusPollFailures, 4);
        var seconds = exponent >= 4 ? 300 : baseSeconds * (1 << exponent);
        _statusTimer.Interval = TimeSpan.FromSeconds(seconds);
    }

    private void WatchForNetwork()
    {
        if (_watchingNetwork)
            return;

        _watchingNetwork = true;
        _networkMonitor.NetworkBecameAvailable += OnNetworkBecameAvailable;
        _networkMonitor.StartWatching();
    }

    private void StopWatchingForNetwork()
    {
        if (!_watchingNetwork)
            return;

        _watchingNetwork = false;
        _networkMonitor.NetworkBecameAvailable -= OnNetworkBecameAvailable;
        _networkMonitor.StopWatching();
    }

    private void OnNetworkBecameAvailable(object? sender, EventArgs e)
    {
        _dispatch(() =>
        {
            if (!_watchingNetwork)
                return;

            StopWatchingForNetwork();
            _ = TryReconnectNowAsync();
        });
    }

    internal async Task TryReconnectNowAsync()
    {
        if (_isReconnecting)
            return;

        if (string.IsNullOrEmpty(_configService.ServerUrl) || string.IsNullOrEmpty(_configService.StreamToken))
            return;

        _isReconnecting = true;
        _reconnectTimer?.Stop();
        try
        {
            await RetryConnectionAsync();
        }
        finally
        {
            _isReconnecting = false;
        }
    }

    private void ScheduleReconnect()
    {
        if (_reconnectTimer is null)
            return;

        if (string.IsNullOrEmpty(_configService.ServerUrl) || string.IsNullOrEmpty(_configService.StreamToken))
            return;

        if (!_networkMonitor.IsOnline)
        {
            _reconnectTimer.Stop();
            WatchForNetwork();
            return;
        }

        _reconnectAttempts = Math.Min(_reconnectAttempts + 1, 5);
        var seconds = _reconnectAttempts switch
        {
            1 => 15,
            2 => 30,
            3 => 60,
            4 => 120,
            _ => 300
        };

        _reconnectTimer.Interval = TimeSpan.FromSeconds(seconds);
        _reconnectTimer.Start();
    }

    private void StopReconnectTimer()
    {
        _reconnectTimer?.Stop();
        _reconnectAttempts = 0;
    }

    /// <summary>Retries promptly when the user acts in the app, not just on a timer.</summary>
    private void TryRecoverOnUserAction()
    {
        if (!HasConnectionError && !IsOffline)
            return;

        if (!_networkMonitor.IsOnline)
        {
            WatchForNetwork();
            return;
        }

        if (_isReconnecting)
            return;

        if (DateTime.UtcNow - _lastNavigationReconnectAt < NavigationReconnectCooldown)
            return;

        _lastNavigationReconnectAt = DateTime.UtcNow;
        _ = TryReconnectNowAsync();
    }

    partial void OnCurrentEpisodeIdChanged(string value)
    {
        _endMarkerReached = false;
        _currentStartMarkerSeconds = null;
        _currentEndMarkerOffsetSeconds = null;
    }

    partial void OnCurrentEpisodeStreamUriChanged(string? value)
    {
        try
        {
            _endMarkerReached = false;
            _player.Stop();
            _loadedStreamUri = null;
            DurationSeconds = 0; // Clear duration to prevent stale time display

            if (!string.IsNullOrEmpty(value))
            {
                if (_externalPlaybackStationId is { } externalStationId &&
                    externalStationId == SelectedStation?.Station?.Id)
                {
                    // Media3 owns the item for this selection; do not load it a
                    // second time from the ViewModel.
                    _loadedStreamUri = value;
                    return;
                }

                // We keep the global IsPlaying state. Load the audio.
                // It will auto-play if IsPlaying is true.
                _ = LoadAudioUrlAsync(value);
            }
        }
        catch
        {
            // Safe fallback
        }
    }

    partial void OnDurationSecondsChanged(int value)
    {
        DurationText = FormatTime(value);
        SeekMaximum = Math.Max(value, PositionSeconds);
    }

    private string FormatTime(int seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";
    }

    /// <summary>
    /// Parses a fixed-shape connect deep link:
    /// <c>ohrbob://connect?server=&lt;base-url&gt;&amp;token=&lt;token&gt;</c>.
    /// Any other scheme/host or a missing part is rejected.
    /// </summary>
    public static bool TryParseConnectDeepLink(string uri, out string server, out string token)
    {
        server = "";
        token = "";

        if (string.IsNullOrWhiteSpace(uri))
        {
            return false;
        }

        if (!Uri.TryCreate(uri.Trim(), UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!parsed.Scheme.Equals("ohrbob", StringComparison.OrdinalIgnoreCase) ||
            !parsed.Host.Equals("connect", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var query = System.Web.HttpUtility.ParseQueryString(parsed.Query);
        var qServer = query["server"];
        var qToken = query["token"];

        if (string.IsNullOrEmpty(qServer) || string.IsNullOrEmpty(qToken))
        {
            return false;
        }

        server = qServer;
        token = qToken;
        return true;
    }

    /// <summary>
    /// Deterministic entry point for an incoming <c>ohrbob://</c> link. Applies
    /// the connection silently when disconnected; when already connected it
    /// parks the link and asks for confirmation before replacing (see
    /// <see cref="ConfirmReplaceCommand"/> / <see cref="CancelReplaceCommand"/>).
    /// </summary>
    public void ApplyDeepLink(string uri)
    {
        if (!TryParseConnectDeepLink(uri, out var server, out var token))
        {
            return;
        }

        if (IsConnected)
        {
            _pendingServerUrl = server;
            _pendingStreamToken = token;
            IsReplaceConfirmationVisible = true;
            return;
        }

        ApplyConnection(server, token);
    }

    private void ApplyConnection(string server, string token)
    {
        ConnectionErrorMessage = null;

        try
        {
            _configService.Save(server, token);
            ServerUrlInput = server;
            TokenInput = token;
            IsConnected = true;
            _ = InitializeAppAsync(keepConnectedOnFailure: true);
        }
        catch (Exception ex)
        {
            IsConnected = false;
            ConnectionErrorMessage = $"Failed to connect to the server: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task OpenLink(Uri? uri)
    {
        if (uri is null) return;
        if (uri.Scheme is not ("http" or "https" or "mailto")) return;
        await _uriLauncher.LaunchAsync(uri);
    }

    [RelayCommand]
    private Task OpenLearnMore() =>
        _uriLauncher.LaunchAsync(new Uri("https://ohrbob.org"));

    [RelayCommand]
    private async Task OpenHostedConnectPage()
    {
        var hostName = Environment.MachineName;
        var uriBuilder = new UriBuilder(new Uri("https://ohrbob.org"));
        uriBuilder.Path = AppConnectPath;
        uriBuilder.Query = $"name={Uri.EscapeDataString(hostName)}";
        await _uriLauncher.LaunchAsync(uriBuilder.Uri);
    }

    [RelayCommand]
    private void ToggleAdvancedMode()
    {
        IsAdvancedMode = !IsAdvancedMode;
    }

    [RelayCommand]
    private void ConfirmReplace()
    {
        IsReplaceConfirmationVisible = false;

        if (_pendingServerUrl is null || _pendingStreamToken is null)
        {
            return;
        }

        var server = _pendingServerUrl;
        var token = _pendingStreamToken;
        _pendingServerUrl = null;
        _pendingStreamToken = null;

        ApplyConnection(server, token);
    }

    [RelayCommand]
    private void CancelReplace()
    {
        _pendingServerUrl = null;
        _pendingStreamToken = null;
        IsReplaceConfirmationVisible = false;
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        ConnectionErrorMessage = null;

        var server = ServerUrlInput?.Trim();
        var token = TokenInput?.Trim();

        // Advanced mode allows pasting a deep link instead of entering fields.
        if (!string.IsNullOrWhiteSpace(DeepLinkInput))
        {
            if (TryParseConnectDeepLink(DeepLinkInput, out var linkServer, out var linkToken))
            {
                server = linkServer;
                token = linkToken;
            }
            else
            {
                ConnectionErrorMessage = "Invalid connect link. Expected ohrbob://connect?server=…&token=…";
                return;
            }
        }

        if (string.IsNullOrEmpty(server) || string.IsNullOrEmpty(token))
        {
            ConnectionErrorMessage = "Please provide both a server URL and an API StreamToken.";
            return;
        }

        try
        {
            _configService.Save(server, token);
            ServerUrlInput = server;
            TokenInput = token;
            IsConnected = true;
            await InitializeAppAsync();
        }
        catch (Exception ex)
        {
            IsConnected = false;
            ConnectionErrorMessage = $"Failed to connect to the server: {ex.Message}";
        }
    }

    [RelayCommand]
    private void Disconnect()
    {
        IsPlaying = false;
        IsConnected = false;
        _syncTimer?.Stop();
        _statusTimer?.Stop();
        StopWatchingForNetwork();
        StopReconnectTimer();
        _downloads.Cancel();
        _configService.Save("", "");
        Stations.Clear();
        SelectedStation = null;
        CurrentEpisodeId = "";
        ProfileName = "";
        ProfileColor = "";
        ProfilePortraitUrl = "";
        CurrentEpisodeTitle = "No Track Selected";
        CurrentEpisodeDescription = "Please choose a station to start listening.";
        CurrentEpisodeCoverUrl = null;
        CurrentEpisodeStreamUri = null;
        NextEpisodeTitle = null;
        PlaylistItems.Clear();
        IsPlaylistUnavailable = false;
        IsNowPlayingOpen = false;
        IsPlaylistOpen = false;
        IsSettingsOpen = false;
        IsEpisodeActionsOpen = false;
        SettingsStation = null;
        SelectedEpisodeForActions = null;

        try
        {
            _player.Stop();
            _loadedStreamUri = null;
        }
        catch
        {
            // Safe fallback
        }
    }

    private async Task InitializeAppAsync(bool keepConnectedOnFailure = false)
    {
        try
        {
            Log.Debug("Initializing app...");

            // If we were playing offline, push the local episode and position back to
            // the server before the refresh overwrites them with stale server state.
            if (IsOffline && SelectedStation?.Station?.Id is { } offlineStationId && !string.IsNullOrEmpty(CurrentEpisodeId))
            {
                try
                {
                    await _client.SyncStatusAsync(CurrentEpisodeId, offlineStationId, PositionSeconds);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Failed to push offline playback state before reconnect");
                }
            }

            // Fetch the pieces independently: an older server may lack one
            // endpoint or return a shape we cannot read, but the rest of the app
            // must still work and keep the last known data on screen.
            Exception? firstError = null;

            try
            {
                var stationsList = await _client.GetStationsAsync();
                var activeStationId = SelectedStation?.Station?.Id;
                Stations.Clear();
                foreach (var station in stationsList)
                {
                    Stations.Add(station);
                }

                RefreshStationOfflineBadges();

                // A snapshot may have restored an object that is no longer in the list;
                // point at the server's fresh copy instead (without a PlayStation call).
                if (activeStationId is not null)
                {
                    _isRestoringSnapshot = true;
                    try
                    {
                        SelectedStation = Stations.FirstOrDefault(s => s.Station?.Id == activeStationId);
                    }
                    finally
                    {
                        _isRestoringSnapshot = false;
                    }
                }
            }
            catch (Exception ex)
            {
                firstError = ex;
                Log.Error(ex, "Failed to load stations");
            }

            var statusError = await RefreshStatusAsync();
            firstError ??= statusError;

            // Only refresh the playlist when the server is reachable. A failed
            // status means we are offline and the restored playlist must survive.
            if (statusError is null)
                await RefreshPlaylistAsync();

            if (IsPlaying)
                _syncTimer?.Start();
            _statusTimer?.Start();

            if (firstError is null)
            {
                ConnectionErrorMessage = null;
                IsReconnectSuggested = false;
                IsOffline = false;
                OfflineMessage = null;

                // Never overwrite a good offline snapshot with the partial state
                // of a failed refresh.
                SaveOfflineSnapshot();
                _statusPollFailures = 0;
                ApplyStatusInterval();
                StopWatchingForNetwork();
                StopReconnectTimer();
            }
            else
            {
                SetConnectionError(firstError);
                if (!keepConnectedOnFailure) IsConnected = false;

                // With a snapshot the player stays usable from disk instead of going blank.
                if (_snapshot is { StationStates.Count: > 0 })
                {
                    IsOffline = true;
                    OfflineMessage = "Server unavailable. Playing downloaded episodes.";
                }

                if (!_networkMonitor.IsOnline)
                {
                    _statusTimer?.Stop();
                    StopReconnectTimer();
                    WatchForNetwork();
                }
                else
                {
                    ScheduleReconnect();
                }
            }
        }
        catch (Exception ex)
        {
            SetConnectionError(ex);
            Log.Error($"Initialization error: {ex.Message}");
            Log.Fatal(ex, "App initialization failed");

            // A transient failure (network not up yet, server briefly unavailable)
            // must not discard the saved connection: the user would have to connect
            // again on every start. Only an explicit Disconnect clears the config.
            if (!keepConnectedOnFailure) IsConnected = false;

            // With a snapshot the player stays usable from disk instead of going blank.
            if (_snapshot is { StationStates.Count: > 0 })
            {
                IsOffline = true;
                OfflineMessage = "Server unavailable. Playing downloaded episodes.";
            }

            _statusTimer?.Stop();

            // A never-connected app has nothing to sync. A transiently offline one
            // keeps the progress timer running so playback still reaches the server
            // once the network comes back (e.g. while Android Auto is driving).
            if (!IsConnected) _syncTimer?.Stop();
        }
    }

    private void SetConnectionError(Exception ex)
    {
        ConnectionErrorMessage = DescribeConnectionError(ex);
        IsReconnectSuggested = ex is HttpRequestException
        {
            StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
        };
    }

    /// <summary>Turns transport/HTTP failures into something a listener can act on.</summary>
    private static string DescribeConnectionError(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } =>
            "Your connection has expired. Reconnect to Ohrbob.",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } =>
            "This connection is no longer allowed. Reconnect to Ohrbob.",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } =>
            "This server does not support the required API. Update the Ohrbob player.",
        HttpRequestException { StatusCode: HttpStatusCode.InternalServerError } =>
            "The player returned an error (HTTP 500). Retry in a moment.",
        HttpRequestException { StatusCode: { } status } =>
            $"The player returned HTTP {(int)status}. Retry in a moment.",
        HttpRequestException =>
            "Cannot reach the player. Check your connection and retry.",
        TaskCanceledException =>
            "The player did not respond in time. Retry.",
        _ => $"Could not load your stations: {ex.Message}"
    };

    /// <summary>
    /// Retries the initial sync without leaving the player. Used when Android Auto
    /// starts the app before the network is up and later asks for content again.
    /// </summary>
    public Task RetryConnectionAsync() => InitializeAppAsync(keepConnectedOnFailure: true);

    [RelayCommand]
    private Task RetryInitialization() => RetryConnectionAsync();

    /// <summary>Reloads stations and the current playback state from the server.</summary>
    [RelayCommand]
    public async Task RefreshAllAsync()
    {
        if (DateTime.UtcNow - _lastRefreshAt < RefreshCooldown) return;
        _lastRefreshAt = DateTime.UtcNow;

        await InitializeAppAsync(keepConnectedOnFailure: true);

        if (string.IsNullOrEmpty(ConnectionErrorMessage))
        {
            IsRefreshIndicatorVisible = true;
            _refreshIndicatorTimer?.Stop();
            _refreshIndicatorTimer?.Start();
        }
    }

    /// <summary>
    /// Refreshes the status without disturbing local playback. The playhead is
    /// only taken from the server when it switched to a different episode;
    /// otherwise the server's last synced position would drag playback backwards.
    /// </summary>
    internal async Task PollStatusAsync()
    {
        // Do not poll while a station switch is in flight: a response for the
        // previous station would arrive after the switch and undo it.
        if (_isPollingStatus || !IsConnected || IsOffline || !_stationSwitchTask.IsCompleted) return;

        if (!_networkMonitor.IsOnline)
        {
            _statusTimer?.Stop();
            WatchForNetwork();
            return;
        }

        _isPollingStatus = true;
        try
        {
            var error = await RefreshStatusAsync(periodic: true);
            if (error is null)
                _statusPollFailures = 0;
            else
                _statusPollFailures = Math.Min(_statusPollFailures + 1, 4);

            ApplyStatusInterval();
        }
        finally
        {
            _isPollingStatus = false;
        }
    }

    /// <summary>
    /// Refreshes the status and returns the failure so the caller can decide
    /// whether it belongs in the startup error state. Periodic polling ignores it.
    /// </summary>
    private async Task<Exception?> RefreshStatusAsync(bool periodic = false)
    {
        var previousEpisodeId = CurrentEpisodeId;
        var statusGeneration = _stationGeneration;
        try
        {
            var status = await _client.GetStatusAsync();
            if (statusGeneration != _stationGeneration) return null;

            if (status.ValueKind == JsonValueKind.Object)
            {
                if (TryGetJsonProperty(status, "profileName", out var profileNameProp))
                    ProfileName = profileNameProp.GetString() ?? "";

                if (TryGetJsonProperty(status, "profileColor", out var profileColorProp))
                    ProfileColor = profileColorProp.GetString() ?? "";

                ProfilePortraitUrl = TryGetJsonProperty(status, "profilePortraitUrl", out var portraitProp) &&
                                     portraitProp.ValueKind == JsonValueKind.String
                    ? portraitProp.GetString() ?? ""
                    : "";

                if (TryGetJsonProperty(status, "stationId", out var stationIdProp))
                {
                    var stationId = stationIdProp.GetString();
                    if (!string.IsNullOrEmpty(stationId) && (SelectedStation == null || SelectedStation.Station?.Id != stationId))
                    {
                        SelectedStation = Stations.FirstOrDefault(s => s.Station?.Id == stationId);
                    }
                }

                if (TryGetJsonProperty(status, "current", out var currentProp) && currentProp.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetJsonProperty(currentProp, "episodeId", out var idProp))
                        CurrentEpisodeId = idProp.GetString() ?? "";

                    if (TryGetJsonProperty(currentProp, "title", out var titleProp))
                        CurrentEpisodeTitle = HtmlText.ToPlainText(titleProp.GetString()) is { Length: > 0 } title
                            ? title
                            : "Unknown Title";

                    if (TryGetJsonProperty(currentProp, "description", out var descProp))
                        CurrentEpisodeDescription = HtmlText.ToPlainText(descProp.GetString());

                    if (TryGetJsonProperty(currentProp, "coverUrl", out var coverProp))
                        CurrentEpisodeCoverUrl = coverProp.GetString();

                    // Markers and the playhead must be in place before the stream
                    // URI changes, because that immediately starts the load whose
                    // seek uses them.
                    _currentStartMarkerSeconds = ReadNullableDouble(currentProp, "startMarkerSeconds");
                    _currentEndMarkerOffsetSeconds = ReadNullableDouble(currentProp, "endMarkerOffsetSeconds");

                    if (TryGetJsonProperty(currentProp, "playheadPositionSeconds", out var posProp) && posProp.TryGetInt32(out var pos) &&
                        (!periodic || !string.Equals(previousEpisodeId, CurrentEpisodeId, StringComparison.Ordinal)))
                        PositionSeconds = pos;

                    if (TryGetJsonProperty(currentProp, "streamUri", out var uriProp))
                        CurrentEpisodeStreamUri = uriProp.GetString();
                }
                else
                {
                    CurrentEpisodeTitle = "No Active Episode";
                    CurrentEpisodeDescription = "No episodes currently in this station's queue.";
                    CurrentEpisodeCoverUrl = null;
                    _currentStartMarkerSeconds = null;
                    _currentEndMarkerOffsetSeconds = null;
                    CurrentEpisodeStreamUri = null;
                    if (!periodic) PositionSeconds = 0;
                }

                if (TryGetJsonProperty(status, "next", out var nextProp) && nextProp.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetJsonProperty(nextProp, "title", out var nextTitleProp))
                        NextEpisodeTitle = HtmlText.ToPlainText(nextTitleProp.GetString());
                }
                else
                {
                    NextEpisodeTitle = null;
                }
            }

            if (!periodic) SaveOfflineSnapshot();
            return null;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Status refresh failed; keeping the current status");
            return ex;
        }
    }

    /// <summary>
    /// JSON property lookup that ignores casing, so an older player that used
    /// PascalCase (or a newer one with extra fields) still works.
    /// </summary>
    private static bool TryGetJsonProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    /// <summary>Reads a nullable JSON number, treating null/absent/non-numeric as null.</summary>
    private static double? ReadNullableDouble(JsonElement element, string name)
    {
        if (!TryGetJsonProperty(element, name, out var value))
            return null;

        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            ? number
            : null;
    }

    partial void OnSelectedBufferOptionChanged(BufferOption value)
    {
        if (_suppressBufferSave) return;
        _ = ApplySelectedBufferAsync();
    }

    partial void OnPrefetchNextEnabledChanged(bool value)
    {
        if (_suppressPrefetchSave) return;
        _ = ApplyPrefetchNextAsync();
    }

    /// <summary>Persists the station's pre-fetch choice and re-syncs its cache.</summary>
    public async Task ApplyPrefetchNextAsync()
    {
        var stationId = SettingsStation?.Station?.Id ?? SelectedStation?.Station?.Id;
        if (stationId is null) return;
        _configService.SetPrefetchNext(stationId, PrefetchNextEnabled);

        // A setting for a station that is not playing must not disturb the
        // active station's queue.
        if (stationId != SelectedStation?.Station?.Id) return;

        TriggerDownloadSync();
        await WaitForDownloadsAsync();
    }

    /// <summary>Persists the station's buffer and refreshes its playlist.</summary>
    public async Task ApplySelectedBufferAsync()
    {
        var stationId = SettingsStation?.Station?.Id ?? SelectedStation?.Station?.Id;
        if (stationId is null) return;
        _configService.SetBufferMinutes(stationId, SelectedBufferOption.Minutes);

        // Buffer settings for a station that is not playing must not disturb the
        // active station's queue.
        if (stationId != SelectedStation?.Station?.Id) return;

        try
        {
            await RefreshPlaylistAsync();
        }
        finally
        {
            // Pruning must run even if the playlist refresh failed (e.g. the user
            // lowered the buffer to Off while the server is unreachable).
            TriggerDownloadSync();
        }
    }

    /// <summary>
    /// Brings the active station's cache in line with its buffer. Serialized so two
    /// refreshes cannot run two queues at once; a newer sync cancels the previous one.
    /// </summary>
    public async Task SyncDownloadsAsync()
    {
        if (!IsConnected || ActiveStationId is not { } stationId) return;

        await _downloadSyncGate.WaitAsync();
        try
        {
            // A queued sync may have outlived its station after a switch.
            if (!IsConnected || ActiveStationId != stationId) return;

            // An unknown playlist (older server / failed fetch) must not prune the cache.
            // An empty but available playlist still syncs, so a blocked station is pruned.
            if (IsPlaylistUnavailable) return;

            var blocked = DownloadsBlocked;
            var minutes = _configService.GetBufferMinutes(stationId);
            var prefetchNext = !blocked && _configService.GetPrefetchNext(stationId);
            // The full Metro playlist includes listening history. Do not fill the
            // download buffer with episodes that are already completed; keep the
            // currently-playing file protected while it is still on screen.
            var downloadable = PlaylistItems
                .Where(item => !item.IsCompleted || item.EpisodeId == CurrentEpisodeId)
                .ToList();

            // Host-paced/aging files must never survive, so the current episode is
            // protected only while its station still allows downloads.
            await _downloads.SyncAsync(stationId, downloadable, minutes, !blocked,
                PositionSeconds, CancellationToken.None, blocked ? null : CurrentEpisodeId, prefetchNext);
            SaveOfflineSnapshot();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Episode download sync failed");
        }
        finally
        {
            try
            {
                // A concurrent playlist refresh may have replaced PlaylistItems
                // while the sync updated the old items. Reconcile the visible list.
                if (ActiveStationId == stationId)
                    RefreshDownloadStates(stationId);

                // The badge reflects disk state, so update it once the sync is done.
                if (SelectedStation?.Station?.Id == stationId)
                    SelectedStation.Station.IsAvailableOffline = PlaylistItems.Any(i => i.DownloadState == DownloadState.Downloaded);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Episode download state refresh failed");
            }
            finally
            {
                _downloadSyncGate.Release();
            }
        }
    }

    private void RefreshDownloadStates(string stationId)
    {
        foreach (var item in PlaylistItems)
        {
            var path = _downloads.GetDownloadedPath(stationId, item.EpisodeId);
            // Keep a failed attempt visible until the next sync retries it.
            if (path is null && item.DownloadState == DownloadState.Failed)
                continue;

            item.DownloadState = path is null ? DownloadState.NotDownloaded : DownloadState.Downloaded;
        }
    }

    private void RefreshStationOfflineBadges()
    {
        _snapshot ??= _offlineState.Load();
        if (_snapshot is null) return;

        foreach (var wrapper in Stations)
        {
            if (wrapper.Station?.Id is not { } stationId) continue;
            wrapper.Station.IsAvailableOffline = HasDownloadedContent(stationId, _snapshot);
        }
    }

    /// <summary>Fire-and-forget kickoff; never awaited by navigation or refresh.</summary>
    public void TriggerDownloadSync()
    {
        // Triggers arrive from UI, navigation and thread-pool continuations. The
        // lock keeps the signature check and task swap atomic so two triggers
        // cannot both decide to restart (and cancel) the same running sync.
        lock (_downloadSyncLock)
        {
            // The initial load and the fire-and-forget station switch both refresh
            // the same playlist. Do not cancel and restart a sync that is already
            // running for identical content; otherwise the episode is fetched twice.
            var signature = DownloadSignature();
            if (signature == _lastDownloadSignature && _downloadSyncTask is { IsCompleted: false })
                return;

            _lastDownloadSignature = signature;
            _downloads.Cancel();
            _downloadSyncTask = SyncDownloadsAsync();
        }
    }

    public async Task WaitForDownloadsAsync()
    {
        // A refresh that finishes after the caller started waiting replaces the
        // task; keep waiting until the task we observed is still the newest.
        while (true)
        {
            Task task;
            lock (_downloadSyncLock)
                task = _downloadSyncTask ?? Task.CompletedTask;

            await task;

            lock (_downloadSyncLock)
                if (ReferenceEquals(task, _downloadSyncTask)) return;
        }
    }

    private string? DownloadSignature()
    {
        if (ActiveStationId is not { } stationId) return null;

        var minutes = _configService.GetBufferMinutes(stationId);
        var prefetchNext = _configService.GetPrefetchNext(stationId);
        var episodes = string.Join("\n", PlaylistItems.Select(p => $"{p.EpisodeId}:{p.StreamUri}:{p.IsCurrent}"));
        return $"{stationId}|{minutes}|{prefetchNext}|{episodes}";
    }

    /// <summary>
    /// The station whose playlist is on screen. Usually the selected station; the
    /// playlist is the only source when the server status omits its station id.
    /// </summary>
    private string? ActiveStationId => SelectedStation?.Station?.Id ?? _playlistStationId;

    private bool DownloadsBlocked => SelectedStation?.Station is { } station
        ? station.HostPaceEnabled || station.IsAging
        : _playlistHostPaceEnabled || _playlistIsAging;

    private void RestoreStationOptions(string stationId)
    {
        var minutes = _configService.GetBufferMinutes(stationId);
        var prefetch = _configService.GetPrefetchNext(stationId);
        _suppressBufferSave = true;
        _suppressPrefetchSave = true;
        try
        {
            SelectedBufferOption = BufferOptions.FirstOrDefault(o => o.Minutes == minutes) ?? BufferOptions[0];
            PrefetchNextEnabled = prefetch;
        }
        finally
        {
            _suppressBufferSave = false;
            _suppressPrefetchSave = false;
        }
    }

    private string? DownloadedPath(string stationId, string? episodeId) =>
        string.IsNullOrEmpty(episodeId) ? null : _downloads.GetDownloadedPath(stationId, episodeId);

    private bool HasDownloadedContent(string? stationId, OfflineSnapshot snapshot) =>
        stationId is not null &&
        snapshot.StationStates.TryGetValue(stationId, out var state) &&
        HasDownloadedContent(stationId, state);

    private bool HasDownloadedContent(string stationId, StationOfflineState state)
    {
        // Host-paced/aging files must never play, so they do not count as offline content.
        if (state.HostPaceEnabled || state.IsAging) return false;

        return state.Playlist.Any(episode => DownloadedPath(stationId, episode.EpisodeId) is not null);
    }

    private void ApplySnapshot(OfflineSnapshot snapshot)
    {
        _isRestoringSnapshot = true;
        try
        {
            Stations.Clear();
            foreach (var station in snapshot.Stations)
            {
                if (station.Station is { } model)
                {
                    model.Name = HtmlText.ToPlainText(model.Name);
                    model.IsAvailableOffline = HasDownloadedContent(model.Id, snapshot);
                }
                Stations.Add(station);
            }

            ProfileName = snapshot.ProfileName ?? "";
            ProfileColor = snapshot.ProfileColor ?? "";
            ProfilePortraitUrl = snapshot.ProfilePortraitUrl ?? "";
            SelectedStation = Stations.FirstOrDefault(s => s.Station?.Id == snapshot.ActiveStationId)
                ?? Stations.FirstOrDefault();

            if (snapshot.ActiveStationId is { } stationId &&
                snapshot.StationStates.TryGetValue(stationId, out var state))
            {
                RestoreStationOptions(stationId);
                ApplyOfflineState(stationId, state);
            }
        }
        finally
        {
            _isRestoringSnapshot = false;
        }
    }

    /// <summary>Shows a station from its snapshot, preferring the downloaded file.</summary>
    private void ApplyOfflineState(string stationId, StationOfflineState state)
    {
        PlaylistItems = new ObservableCollection<PlaylistItem>(
            state.Playlist.Select(episode => new PlaylistItem
            {
                EpisodeId = episode.EpisodeId ?? "",
                Title = HtmlText.ToPlainText(episode.Title),
                Description = HtmlText.ToPlainText(episode.Description),
                Artist = HtmlText.ToPlainText(episode.Artist),
                CoverUrl = episode.CoverUrl,
                StreamUri = episode.StreamUri,
                PublishedAt = episode.PublishedAt,
                StartMarkerSeconds = episode.StartMarkerSeconds,
                EndMarkerOffsetSeconds = episode.EndMarkerOffsetSeconds,
                IsCurrent = episode.IsCurrent,
                IsCompleted = episode.IsCompleted,
                DownloadState = DownloadedPath(stationId, episode.EpisodeId) is null
                    ? DownloadState.NotDownloaded
                    : DownloadState.Downloaded,
            }));

        var current = state.Playlist.FirstOrDefault(e => e.EpisodeId == state.CurrentEpisodeId);
        var position = (int)state.PositionSeconds;
        if (current is null || DownloadedPath(stationId, current.EpisodeId) is null)
        {
            // The saved episode is gone from disk; resume at the first one still there.
            var downloaded = state.Playlist.FirstOrDefault(e => DownloadedPath(stationId, e.EpisodeId) is not null);
            if (downloaded is not null)
            {
                current = downloaded;
                position = 0;
            }
        }

        // The saved current episode may have been pruned; keep the UI marker on
        // whatever is actually playing.
        foreach (var item in PlaylistItems)
            item.IsCurrent = current is not null && item.EpisodeId == current.EpisodeId;

        if (current is not null)
        {
            CurrentEpisodeId = current.EpisodeId ?? "";
            CurrentEpisodeTitle = current.Title ?? "";
            CurrentEpisodeDescription = current.Description ?? "";
            CurrentEpisodeCoverUrl = current.CoverUrl;
            NextEpisodeTitle = null;
        }
        else
        {
            CurrentEpisodeId = state.CurrentEpisodeId ?? "";
            CurrentEpisodeStreamUri = null;
        }

        _currentStartMarkerSeconds = current?.StartMarkerSeconds;
        _currentEndMarkerOffsetSeconds = current?.EndMarkerOffsetSeconds;

        PositionSeconds = position;
        if (current?.StreamUri is { } uri)
            CurrentEpisodeStreamUri = uri;
    }

    internal void SaveOfflineSnapshotIfChanged()
    {
        if (!IsConnected || SelectedStation?.Station?.Id is null)
            return;

        var signature = BuildOfflineSnapshotSignature();
        if (string.Equals(signature, _lastSavedSnapshotSignature, StringComparison.Ordinal))
            return;

        SaveOfflineSnapshot();
    }

    internal string BuildOfflineSnapshotSignature()
    {
        if (SelectedStation?.Station?.Id is not { } stationId)
            return string.Empty;

        var builder = new StringBuilder(512);
        builder.Append(stationId).Append('\n');
        builder.Append(ProfileName).Append('\n').Append(ProfileColor).Append('\n');

        foreach (var wrapper in Stations)
        {
            var station = wrapper.Station;
            if (station is null) continue;

            builder.Append("st:").Append(station.Id).Append('|')
                .Append(station.Name).Append('|')
                .Append(station.DisplayCoverUrl).Append('|')
                .Append(station.HostPaceEnabled).Append('|')
                .Append(station.IsAging).Append('\n');
        }

        if (_snapshot is not null)
        {
            foreach (var pair in _snapshot.StationStates)
            {
                var state = pair.Value;
                builder.Append("ss:").Append(pair.Key).Append('|')
                    .Append(state.HostPaceEnabled).Append('|')
                    .Append(state.IsAging).Append('|')
                    .Append(state.CurrentEpisodeId).Append('|')
                    .Append(state.PositionSeconds).Append('\n');

                foreach (var episode in state.Playlist)
                {
                    builder.Append("sp:").Append(episode.EpisodeId).Append('|')
                        .Append(episode.Title).Append('|')
                        .Append(episode.Description).Append('|')
                        .Append(episode.Artist).Append('|')
                        .Append(episode.CoverUrl).Append('|')
                        .Append(episode.StreamUri).Append('|')
                        .Append(episode.PublishedAt?.Ticks).Append('|')
                        .Append(episode.IsCurrent).Append('|')
                        .Append(episode.StartMarkerSeconds).Append('|')
                        .Append(episode.EndMarkerOffsetSeconds).Append('\n');
                }
            }
        }

        builder.Append("cur:").Append(CurrentEpisodeId).Append('|')
            .Append(PositionSeconds).Append('\n');

        foreach (var item in PlaylistItems)
        {
            // The persisted snapshot strips query/fragment from StreamUri, so
            // compare the same shape to avoid rewriting on token-only changes.
            builder.Append("pl:").Append(item.EpisodeId).Append('|')
                .Append(item.Title).Append('|')
                .Append(item.Description).Append('|')
                .Append(item.Artist).Append('|')
                .Append(item.CoverUrl).Append('|')
                .Append(item.StreamUri?.Split('?', '#')[0]).Append('|')
                .Append(item.PublishedAt?.Ticks).Append('|')
                .Append(item.IsCurrent).Append('|')
                .Append(item.IsCompleted).Append('|')
                .Append(item.StartMarkerSeconds).Append('|')
                .Append(item.EndMarkerOffsetSeconds).Append('\n');
        }

        return builder.ToString();
    }

    internal void SaveOfflineSnapshot()
    {
        if (!IsConnected || SelectedStation?.Station?.Id is not { } stationId) return;

        var snapshot = _snapshot ?? new OfflineSnapshot();
        snapshot.SavedAt = DateTimeOffset.UtcNow;
        snapshot.ActiveStationId = stationId;
        snapshot.ProfileName = ProfileName;
        snapshot.ProfileColor = ProfileColor;
        snapshot.ProfilePortraitUrl = ProfilePortraitUrl;

        // Preserve stations that still have downloaded content even when the server
        // temporarily returns an empty list, so offline selection stays usable.
        var mergedStations = Stations.ToList();
        if (_snapshot != null)
        {
            foreach (var cached in _snapshot.Stations)
            {
                if (cached.Station?.Id is not { } cachedId) continue;
                if (mergedStations.Any(s => s.Station?.Id == cachedId)) continue;
                if (_snapshot.StationStates.TryGetValue(cachedId, out var state) && HasDownloadedContent(cachedId, state))
                    mergedStations.Add(cached);
            }
        }
        snapshot.Stations = mergedStations;

        snapshot.StationStates[stationId] = new StationOfflineState
        {
            StationId = stationId,
            HostPaceEnabled = SelectedStation.Station.HostPaceEnabled,
            IsAging = SelectedStation.Station.IsAging,
            CurrentEpisodeId = CurrentEpisodeId,
            PositionSeconds = PositionSeconds,
            Playlist = PlaylistItems.Select(item => new PlaylistEpisodeDto
            {
                EpisodeId = item.EpisodeId,
                Title = item.Title,
                Description = item.Description,
                Artist = item.Artist,
                CoverUrl = item.CoverUrl,
                StreamUri = item.StreamUri,
                PublishedAt = item.PublishedAt,
                IsCurrent = item.IsCurrent,
                IsCompleted = item.IsCompleted,
                StartMarkerSeconds = item.StartMarkerSeconds,
                EndMarkerOffsetSeconds = item.EndMarkerOffsetSeconds,
            }).ToList(),
        };
        _snapshot = snapshot;

        try
        {
            _offlineState.Save(snapshot);
            _lastSavedSnapshotSignature = BuildOfflineSnapshotSignature();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Failed to save the offline snapshot");
        }
    }

    private bool TrySwitchOffline(string stationId)
    {
        _snapshot ??= _offlineState.Load();
        if (_snapshot is null ||
            !_snapshot.StationStates.TryGetValue(stationId, out var state) ||
            !HasDownloadedContent(stationId, state))
            return false;

        // Clear first so the new station's file is loaded even when the stream URI
        // is the same as the previous station's.
        CurrentEpisodeStreamUri = null;
        ApplyOfflineState(stationId, state);
        SaveOfflineSnapshot();
        IsPlaying = true;
        return true;
    }

    private bool AdvanceOffline()
    {
        if (DownloadsBlocked || ActiveStationId is not { } stationId) return false;

        var start = 0;
        for (var i = 0; i < PlaylistItems.Count; i++)
        {
            if (PlaylistItems[i].EpisodeId == CurrentEpisodeId)
            {
                start = i + 1;
                break;
            }
        }

        for (var i = start; i < PlaylistItems.Count; i++)
        {
            var item = PlaylistItems[i];
            if (DownloadedPath(stationId, item.EpisodeId) is null) continue;

            foreach (var playlistItem in PlaylistItems)
                playlistItem.IsCurrent = false;
            item.IsCurrent = true;

            PositionSeconds = 0;
            CurrentEpisodeId = item.EpisodeId;
            CurrentEpisodeTitle = item.Title;
            CurrentEpisodeDescription = item.Description;
            CurrentEpisodeCoverUrl = item.CoverUrl;
            _currentStartMarkerSeconds = item.StartMarkerSeconds;
            _currentEndMarkerOffsetSeconds = item.EndMarkerOffsetSeconds;
            CurrentEpisodeStreamUri = item.StreamUri;
            SaveOfflineSnapshot();
            IsPlaying = true;
            return true;
        }

        return false;
    }

    private async Task RefreshPlaylistAsync()
    {
        if (!IsConnected) return;

        // Playlist refreshes may overlap (initial load and the station switch).
        // Only the latest one may apply its result and start downloads.
        var generation = ++_playlistGeneration;

        IsPlaylistLoading = true;
        try
        {
            var playlist = await _client.GetPlaylistAsync(includeCompleted: true);
            if (generation != _playlistGeneration) return;

            if (playlist == null)
            {
                IsPlaylistUnavailable = true;
                PlaylistItems.Clear();
                _playlistStationId = null;
            }
            else
            {
                IsPlaylistUnavailable = false;
                _playlistStationId = playlist.StationId;
                _playlistHostPaceEnabled = playlist.HostPaceEnabled;
                _playlistIsAging = playlist.IsAging;
                var existingItems = PlaylistItems
                    .GroupBy(p => p.EpisodeId)
                    .ToDictionary(g => g.Key, g => g.First());

                var refreshed = playlist.Episodes.Select(e =>
                {
                    existingItems.TryGetValue(e.EpisodeId ?? "", out var existing);
                    return new PlaylistItem
                    {
                        EpisodeId = e.EpisodeId ?? "",
                        Title = HtmlText.ToPlainText(e.Title),
                        Description = HtmlText.ToPlainText(e.Description),
                        Artist = HtmlText.ToPlainText(e.Artist),
                        CoverUrl = e.CoverUrl,
                        StreamUri = e.StreamUri,
                        PublishedAt = e.PublishedAt,
                        StartMarkerSeconds = e.StartMarkerSeconds,
                        EndMarkerOffsetSeconds = e.EndMarkerOffsetSeconds,
                        IsCurrent = e.IsCurrent,
                        // New servers return the whole playlist and are authoritative
                        // about completion. Older servers omit completed episodes, so
                        // keep any local completion state we already have.
                        IsCompleted = playlist.IncludesCompleted
                            ? e.IsCompleted
                            : existing?.IsCompleted ?? e.IsCompleted,
                        DownloadState = existing?.DownloadState ?? DownloadState.NotDownloaded,
                    };
                }).ToList();

                // Against an older stream endpoint, completed rows disappear from the
                // response. Keep them visible so they can still be marked uncompleted.
                if (!playlist.IncludesCompleted)
                {
                    foreach (var completed in existingItems.Values.Where(i => i.IsCompleted))
                    {
                        if (refreshed.All(i => i.EpisodeId != completed.EpisodeId))
                            refreshed.Add(completed);
                    }
                }

                PlaylistItems = new ObservableCollection<PlaylistItem>(refreshed);

                var currentItem = refreshed.FirstOrDefault(i => i.EpisodeId == CurrentEpisodeId);
                if (currentItem is not null)
                {
                    _currentStartMarkerSeconds = currentItem.StartMarkerSeconds;
                    _currentEndMarkerOffsetSeconds = currentItem.EndMarkerOffsetSeconds;
                }
            }

            UpdateDownloadState(playlist);

            if (playlist != null)
            {
                // A failed/absent playlist must not replace the cached one.
                SaveOfflineSnapshot();
                TriggerDownloadSync();
            }
        }
        catch
        {
            if (generation != _playlistGeneration) return;

            IsPlaylistUnavailable = true;
            PlaylistItems.Clear();
            _playlistStationId = null;
            UpdateDownloadState(null);
        }
        finally
        {
            if (generation == _playlistGeneration)
            {
                IsPlaylistLoading = false;
                IsPlaylistEmpty = PlaylistItems.Count == 0 && !IsPlaylistUnavailable;
            }
        }
    }

    private void UpdateDownloadState(PlaylistDto? playlist)
    {
        var station = SelectedStation?.Station;
        if (station?.HostPaceEnabled == true || playlist?.HostPaceEnabled == true)
            DownloadBlockedReason = "Downloads are off: episodes unlock when the host has listened to them.";
        else if (station?.IsAging == true || playlist?.IsAging == true)
            DownloadBlockedReason = "Downloads are off: this station only rotates the newest episode of each feed.";
        else
            DownloadBlockedReason = null;

        var minutes = station?.Id is { } stationId ? _configService.GetBufferMinutes(stationId) : 0;
        var prefetchNext = station?.Id is { } prefetchStationId && _configService.GetPrefetchNext(prefetchStationId);
        DownloadStatusMessage = DownloadBlockedReason
            ?? (minutes == 0 && !prefetchNext ? "Set a buffer in Settings to download episodes." : null);
        IsDownloadEnabled = DownloadBlockedReason == null && (minutes > 0 || prefetchNext);
        IsBufferSelectionEnabled = DownloadBlockedReason == null;

        foreach (var item in PlaylistItems)
            item.ShowDownloadStateLabel = IsDownloadEnabled;
    }

    partial void OnSelectedStationChanging(StationWithFeedsDto? value) =>
        _previousSelectedStation = SelectedStation;

    partial void OnSelectedStationChanged(StationWithFeedsDto? value)
    {
        // Restoring a snapshot must not hit the server or the offline guard.
        if (_isRestoringSnapshot) return;

        // A newer selection owns the next zoom, even if this one was not
        // started through the station grid.
        _openStationGeneration++;

        // Leaving a station drops its queue (files stay). Bumping the generation
        // also prevents an in-flight refresh for the old station from applying.
        _downloads.Cancel();
        _playlistGeneration++;
        _stationGeneration++;
        _lastDownloadSignature = null;
        _stationSwitchTask = Task.CompletedTask;

        if (value?.Station?.Id is not { } stationId)
        {
            StationPlaybackReadyTask = Task.CompletedTask;
            IsStationLoading = false;
            return;
        }

        var playbackReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        StationPlaybackReadyTask = playbackReady.Task;

        if (IsOffline)
        {
            if (!TrySwitchOffline(stationId))
            {
                _isRestoringSnapshot = true;
                try
                {
                    SelectedStation = _previousSelectedStation;
                }
                finally
                {
                    _isRestoringSnapshot = false;
                }

                ConnectionErrorMessage = "This station is not available offline.";
                playbackReady.TrySetResult();
                return;
            }

            ConnectionErrorMessage = null;
            playbackReady.TrySetResult();
        }
        else
        {
            _stationSwitchTask = SwitchStationAsync(stationId, _stationGeneration, playbackReady);
        }

        RestoreStationOptions(stationId);
        if (IsPortrait) IsSidebarOpen = false;
    }

    private async Task SwitchStationAsync(string stationId, int generation, TaskCompletionSource playbackReady)
    {
        try
        {
            await _client.PlayStationAsync(stationId);
            if (generation != _stationGeneration) return;

            // The playlist is not needed to start audio. Request it alongside
            // status and let status unblock playback as soon as it lands.
            var playlistTask = RefreshPlaylistAsync();
            await RefreshStatusAsync();
            playbackReady.TrySetResult();
            await playlistTask;
        }
        catch
        {
            // Handle error switching station
        }
        finally
        {
            // Never leave the media controls waiting on a failed switch.
            playbackReady.TrySetResult();
        }
    }

    [RelayCommand]
    private async Task OpenStationSettingsAsync()
    {
        var station = SettingsStation ?? SelectedStation;
        if (station?.Station?.Id == null) return;
        var webUri = await _client.GetWebUriAsync();
        if (!string.IsNullOrEmpty(webUri))
        {
            var url = $"{webUri.TrimEnd('/')}/Stations/Edit/{station.Station.Id}";
            await _uriLauncher.LaunchAsync(new Uri(url));
        }
    }

    [RelayCommand]
    private async Task OpenProfileSettingsAsync()
    {
        var webUri = await _client.GetWebUriAsync();
        if (!string.IsNullOrEmpty(webUri))
        {
            var url = $"{webUri.TrimEnd('/')}/Profiles";
            await _uriLauncher.LaunchAsync(new Uri(url));
        }
    }

    [RelayCommand]
    private void TogglePlay()
    {
        TryRecoverOnUserAction();
        if (string.IsNullOrEmpty(CurrentEpisodeStreamUri)) return;
        IsPlaying = !IsPlaying;
        _configService.Save(_configService.ServerUrl ?? "", _configService.StreamToken ?? "", doNotAutoPlay: !IsPlaying);
    }

    [RelayCommand]
    private void SeekBack()
    {
        TryRecoverOnUserAction();
        PositionSeconds = Math.Max(0, PositionSeconds - 15);
    }

    [RelayCommand]
    private void SeekForward()
    {
        TryRecoverOnUserAction();
        // Duration is 0 until the stream has been probed; don't clamp a forward
        // seek to the start in that window.
        PositionSeconds = DurationSeconds > 0
            ? Math.Min(DurationSeconds, PositionSeconds + 30)
            : PositionSeconds + 30;
    }

    [RelayCommand]
    private Task SkipToNextAsync() => SkipAsync(_client.NextAsync);

    [RelayCommand]
    private Task SkipToPreviousAsync() => SkipAsync(_client.PreviousAsync);

    private async Task<bool> SkipAsync(Func<Task> navigate)
    {
        TryRecoverOnUserAction();

        // Playback-end, buttons and media controls can all ask for a skip; only
        // one request at a time may run, otherwise a failed skip can pile up
        // overlapping network calls and audio loads.
        if (_isSkipping) return false;
        _isSkipping = true;

        try
        {
            await navigate();
            await RefreshStatusAsync();
            await RefreshPlaylistAsync();
            return true;
        }
        catch
        {
            // Handle network skip error; the caller may fall back to local playback.
            return false;
        }
        finally
        {
            _isSkipping = false;
        }
    }
}
