using System;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Ohrbob.App.Services.Media;
using Serilog;

namespace Ohrbob.App.Desktop.Media;

/// <summary>
/// Publishes the current episode to macOS Now Playing (Control Center, the lock
/// screen and media keys) through MediaPlayer.framework.
///
/// A net10.0 desktop build has no MediaPlayer .NET bindings, so this talks to
/// Objective-C directly: MPNowPlayingInfoCenter carries the metadata, and a
/// small runtime-created target object receives the MPRemoteCommandCenter
/// transport commands.
/// </summary>
public sealed class MacMediaSession : IMediaSessionService
{
    private const string MediaPlayerFramework =
        "/System/Library/Frameworks/MediaPlayer.framework/MediaPlayer";
    private const string AppKitFramework = "/System/Library/Frameworks/AppKit.framework/AppKit";

    private const string TargetClassName = "OhrbobRemoteCommandTarget";
    private const int RtldNow = 2;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    // The remote command target is a singleton ObjC object. Its selectors are
    // static callbacks, so the live session is reached through this field.
    private static MacMediaSession? s_current;
    private static IntPtr s_targetClass;
    private static IntPtr s_mediaHandle;
    private static bool s_initialized;

    // ObjC method IMPs must stay alive for the lifetime of the class.
    private static readonly RemoteCommandHandler PlayHandler = HandlePlay;
    private static readonly RemoteCommandHandler PauseHandler = HandlePause;
    private static readonly RemoteCommandHandler TogglePlayPauseHandler = HandleTogglePlayPause;
    private static readonly RemoteCommandHandler NextHandler = HandleNext;
    private static readonly RemoteCommandHandler PreviousHandler = HandlePrevious;
    private static readonly RemoteCommandHandler ChangePositionHandler = HandleChangePosition;
    private static readonly RemoteCommandHandler SkipForwardHandler = HandleSkipForward;
    private static readonly RemoteCommandHandler SkipBackwardHandler = HandleSkipBackward;

    private IntPtr _infoCenter;
    private IntPtr _commandCenter;
    private IntPtr _target;
    private IntPtr _playCommand;
    private IntPtr _pauseCommand;
    private IntPtr _toggleCommand;
    private IntPtr _nextCommand;
    private IntPtr _previousCommand;
    private IntPtr _changePositionCommand;
    private IntPtr _skipForwardCommand;
    private IntPtr _skipBackwardCommand;

    private IntPtr _artwork;
    private string? _artworkUrl;
    private CancellationTokenSource? _artworkCancellation;
    private MediaSessionInfo? _lastInfo;
    private string? _loggedTitle;
    private bool _disposed;

    private MacMediaSession()
    {
        EnsureInitialized();

        _infoCenter = Send(Class("MPNowPlayingInfoCenter"), Selector("defaultCenter"));
        _commandCenter = Send(Class("MPRemoteCommandCenter"), Selector("sharedCommandCenter"));
        _target = Send(Send(s_targetClass, Selector("alloc")), Selector("init"));

        _playCommand = InstallCommand("playCommand", "handlePlay:");
        _pauseCommand = InstallCommand("pauseCommand", "handlePause:");
        _toggleCommand = InstallCommand("togglePlayPauseCommand", "handleTogglePlayPause:");
        _nextCommand = InstallCommand("nextTrackCommand", "handleNext:");
        _previousCommand = InstallCommand("previousTrackCommand", "handlePrevious:");
        _changePositionCommand = InstallCommand("changePlaybackPositionCommand", "handleChangePosition:");
        _skipForwardCommand = InstallCommand("skipForwardCommand", "handleSkipForward:");
        _skipBackwardCommand = InstallCommand("skipBackwardCommand", "handleSkipBackward:");

        SetPreferredIntervals(_skipForwardCommand, 30);
        SetPreferredIntervals(_skipBackwardCommand, 15);

        Volatile.Write(ref s_current, this);
        Log.Debug("macOS Now Playing session installed");
    }

    public static MacMediaSession Create()
    {
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("macOS Now Playing is only available on macOS.");

        return new MacMediaSession();
    }

    public event EventHandler? PlayRequested;
    public event EventHandler? PauseRequested;
    public event EventHandler? TogglePlayPauseRequested;
    public event EventHandler? NextRequested;
    public event EventHandler? PreviousRequested;
    public event EventHandler<int>? SeekToRequested;
    public event EventHandler<int>? SeekByRequested;
    public event EventHandler<string?>? PlayFromMediaIdRequested;

    public void Update(MediaSessionInfo info)
    {
        if (_disposed)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Update(info));
            return;
        }

        _lastInfo = info;
        Apply(info);

        if (!string.Equals(info.Title, _loggedTitle, StringComparison.Ordinal))
        {
            _loggedTitle = info.Title;
            Log.Debug("macOS Now Playing: {Title} / {Artist} (playing={Playing})",
                info.Title, info.Artist, info.IsPlaying);
        }
    }

    private void Apply(MediaSessionInfo info)
    {
        if (_disposed)
            return;

        UpdateArtwork(info.CoverUrl);

        using var pool = new AutoreleasePool();

        var dictionary = Send(Class("NSMutableDictionary"), Selector("dictionary"));
        Set(dictionary, Property("MPMediaItemPropertyTitle"), NSString(info.Title));
        Set(dictionary, Property("MPMediaItemPropertyArtist"), NSString(info.Artist));

        if (info.DurationSeconds > 0)
        {
            Set(dictionary, Property("MPMediaItemPropertyPlaybackDuration"),
                Number(info.DurationSeconds));
        }

        Set(dictionary, Property("MPNowPlayingInfoPropertyElapsedPlaybackTime"),
            Number(Math.Max(0, info.PositionSeconds)));
        Set(dictionary, Property("MPNowPlayingInfoPropertyPlaybackRate"),
            Number(info.IsPlaying && !info.IsBuffering ? 1.0 : 0.0));

        if (_artwork != IntPtr.Zero)
            Set(dictionary, Property("MPMediaItemPropertyArtwork"), _artwork);

        SendVoid(_infoCenter, Selector("setNowPlayingInfo:"), dictionary);

        // On macOS Control Center only surfaces clients that declare a
        // playback state; the info dictionary alone is not enough.
        var playbackState = info.IsBuffering ? 2L : info.IsPlaying ? 1L : 2L;
        SendVoidLong(_infoCenter, Selector("setPlaybackState:"), playbackState);
    }

    private void UpdateArtwork(string? url)
    {
        if (string.Equals(url, _artworkUrl, StringComparison.Ordinal))
            return;

        _artworkUrl = url;
        _artworkCancellation?.Cancel();
        _artworkCancellation?.Dispose();
        _artworkCancellation = null;
        ReleaseArtwork();

        if (string.IsNullOrWhiteSpace(url))
            return;

        var cancellation = new CancellationTokenSource();
        _artworkCancellation = cancellation;
        _ = LoadArtworkAsync(url, cancellation.Token);
    }

    private async Task LoadArtworkAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(url, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_disposed || cancellationToken.IsCancellationRequested ||
                    !string.Equals(url, _artworkUrl, StringComparison.Ordinal))
                {
                    return;
                }

                var artwork = CreateArtwork(bytes);
                if (artwork == IntPtr.Zero)
                    return;

                ReleaseArtwork();
                _artwork = artwork;

                // Rebuild the dictionary so the artwork key is present now that
                // the image has arrived.
                if (_lastInfo is { } info)
                    Apply(info);
            });
        }
        catch (OperationCanceledException)
        {
            // A newer episode replaced this artwork request.
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not load macOS now-playing artwork");
        }
    }

    private static IntPtr CreateArtwork(byte[] bytes)
    {
        using var pool = new AutoreleasePool();

        var data = SendData(Class("NSData"), Selector("dataWithBytes:length:"),
            bytes, (nuint)bytes.Length);
        if (data == IntPtr.Zero)
            return IntPtr.Zero;

        var image = Send(Send(Class("NSImage"), Selector("alloc")),
            Selector("initWithData:"), data);
        if (image == IntPtr.Zero)
            return IntPtr.Zero;

        var artwork = Send(Send(Class("MPMediaItemArtwork"), Selector("alloc")),
            Selector("initWithImage:"), image);
        Release(image);
        return artwork;
    }

    private static void SetPreferredIntervals(IntPtr command, double seconds)
    {
        if (command == IntPtr.Zero)
            return;

        using var pool = new AutoreleasePool();
        var array = Send(Class("NSArray"), Selector("arrayWithObject:"), Number(seconds));
        SendVoid(command, Selector("setPreferredIntervals:"), array);
    }

    private IntPtr InstallCommand(string commandSelector, string actionSelector)
    {
        var command = Send(_commandCenter, Selector(commandSelector));
        if (command == IntPtr.Zero)
            return IntPtr.Zero;

        SendVoidBool(command, Selector("setEnabled:"), 1);
        SendVoid2(command, Selector("addTarget:action:"), _target, Selector(actionSelector));
        return command;
    }

    private void RemoveCommand(IntPtr command, string actionSelector)
    {
        if (command == IntPtr.Zero)
            return;

        SendVoid2(command, Selector("removeTarget:action:"), _target, Selector(actionSelector));
        SendVoidBool(command, Selector("setEnabled:"), 0);
    }

    private void ReleaseArtwork()
    {
        if (_artwork == IntPtr.Zero)
            return;

        Release(_artwork);
        _artwork = IntPtr.Zero;
    }

    private static void RaisePlay(MacMediaSession session) =>
        session.PlayRequested?.Invoke(session, EventArgs.Empty);

    private static void RaisePause(MacMediaSession session) =>
        session.PauseRequested?.Invoke(session, EventArgs.Empty);

    private static void RaiseToggle(MacMediaSession session) =>
        session.TogglePlayPauseRequested?.Invoke(session, EventArgs.Empty);

    private static void RaiseNext(MacMediaSession session) =>
        session.NextRequested?.Invoke(session, EventArgs.Empty);

    private static void RaisePrevious(MacMediaSession session) =>
        session.PreviousRequested?.Invoke(session, EventArgs.Empty);

    private static void RaiseSeekTo(MacMediaSession session, int seconds) =>
        session.SeekToRequested?.Invoke(session, seconds);

    private static void RaiseSeekBy(MacMediaSession session, int seconds) =>
        session.SeekByRequested?.Invoke(session, seconds);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint RemoteCommandHandler(nint self, nint command, nint commandEvent);

    private static nint HandlePlay(nint self, nint command, nint commandEvent)
    {
        if (Volatile.Read(ref s_current) is { } session)
            RaisePlay(session);

        return 0;
    }

    private static nint HandlePause(nint self, nint command, nint commandEvent)
    {
        if (Volatile.Read(ref s_current) is { } session)
            RaisePause(session);

        return 0;
    }

    private static nint HandleTogglePlayPause(nint self, nint command, nint commandEvent)
    {
        if (Volatile.Read(ref s_current) is { } session)
            RaiseToggle(session);

        return 0;
    }

    private static nint HandleNext(nint self, nint command, nint commandEvent)
    {
        if (Volatile.Read(ref s_current) is { } session)
            RaiseNext(session);

        return 0;
    }

    private static nint HandlePrevious(nint self, nint command, nint commandEvent)
    {
        if (Volatile.Read(ref s_current) is { } session)
            RaisePrevious(session);

        return 0;
    }

    private static nint HandleSkipForward(nint self, nint command, nint commandEvent)
    {
        if (Volatile.Read(ref s_current) is not { } session || commandEvent == IntPtr.Zero)
            return 0;

        var interval = SendReturnDouble(commandEvent, Selector("interval"));
        RaiseSeekBy(session, (int)Math.Round(interval));
        return 0;
    }

    private static nint HandleSkipBackward(nint self, nint command, nint commandEvent)
    {
        if (Volatile.Read(ref s_current) is not { } session || commandEvent == IntPtr.Zero)
            return 0;

        var interval = SendReturnDouble(commandEvent, Selector("interval"));
        RaiseSeekBy(session, -(int)Math.Round(interval));
        return 0;
    }

    private static nint HandleChangePosition(nint self, nint command, nint commandEvent)
    {
        if (Volatile.Read(ref s_current) is not { } session || commandEvent == IntPtr.Zero)
            return 0;

        var seconds = SendReturnDouble(commandEvent, Selector("positionTime"));
        RaiseSeekTo(session, (int)Math.Round(seconds));
        return 0;
    }

    public void Dispose()
    {
        if (Dispatcher.UIThread.CheckAccess())
            DisposeCore();
        else
            Dispatcher.UIThread.Post(DisposeCore);
    }

    private void DisposeCore()
    {
        if (_disposed)
            return;

        _disposed = true;
        Volatile.Write(ref s_current, null);

        _artworkCancellation?.Cancel();
        _artworkCancellation?.Dispose();
        _artworkCancellation = null;

        RemoveCommand(_playCommand, "handlePlay:");
        RemoveCommand(_pauseCommand, "handlePause:");
        RemoveCommand(_toggleCommand, "handleTogglePlayPause:");
        RemoveCommand(_nextCommand, "handleNext:");
        RemoveCommand(_previousCommand, "handlePrevious:");
        RemoveCommand(_changePositionCommand, "handleChangePosition:");
        RemoveCommand(_skipForwardCommand, "handleSkipForward:");
        RemoveCommand(_skipBackwardCommand, "handleSkipBackward:");

        SendVoid(_infoCenter, Selector("setNowPlayingInfo:"), IntPtr.Zero);

        ReleaseArtwork();

        if (_target != IntPtr.Zero)
        {
            Release(_target);
            _target = IntPtr.Zero;
        }
    }

    private static void EnsureInitialized()
    {
        if (s_initialized)
            return;

        s_mediaHandle = dlopen(MediaPlayerFramework, RtldNow);
        if (s_mediaHandle == IntPtr.Zero)
            throw new InvalidOperationException("Could not load MediaPlayer.framework");

        if (dlopen(AppKitFramework, RtldNow) == IntPtr.Zero)
            throw new InvalidOperationException("Could not load AppKit.framework");

        s_targetClass = objc_getClass(TargetClassName);
        if (s_targetClass == IntPtr.Zero)
            s_targetClass = CreateTargetClass();

        // Touch the symbols once so a missing MediaPlayer version fails at
        // startup (and the app falls back to no media session) rather than
        // halfway through playback.
        _ = Property("MPMediaItemPropertyTitle");
        _ = Property("MPNowPlayingInfoPropertyElapsedPlaybackTime");

        s_initialized = true;
    }

    private static IntPtr CreateTargetClass()
    {
        var cls = objc_allocateClassPair(Class("NSObject"), TargetClassName, 0);
        if (cls == IntPtr.Zero)
            throw new InvalidOperationException("Could not create the remote command target class");

        AddMethod(cls, "handlePlay:", PlayHandler);
        AddMethod(cls, "handlePause:", PauseHandler);
        AddMethod(cls, "handleTogglePlayPause:", TogglePlayPauseHandler);
        AddMethod(cls, "handleNext:", NextHandler);
        AddMethod(cls, "handlePrevious:", PreviousHandler);
        AddMethod(cls, "handleChangePosition:", ChangePositionHandler);
        AddMethod(cls, "handleSkipForward:", SkipForwardHandler);
        AddMethod(cls, "handleSkipBackward:", SkipBackwardHandler);

        objc_registerClassPair(cls);
        return cls;
    }

    private static void AddMethod(IntPtr cls, string selector, RemoteCommandHandler handler)
    {
        var added = class_addMethod(cls, Selector(selector),
            Marshal.GetFunctionPointerForDelegate(handler), "q@:@");
        if (added == 0)
            throw new InvalidOperationException($"Could not add {selector} to the remote command target");
    }

    private static IntPtr Class(string name) => objc_getClass(name);

    private static IntPtr Selector(string name) => sel_registerName(name);

    private static IntPtr Property(string name)
    {
        var symbol = dlsym(s_mediaHandle, name);
        if (symbol == IntPtr.Zero)
            throw new InvalidOperationException($"MediaPlayer property {name} is unavailable");

        return Marshal.ReadIntPtr(symbol);
    }

    private static IntPtr NSString(string value)
    {
        var text = Marshal.StringToCoTaskMemUTF8(value);
        try
        {
            return Send(Class("NSString"), Selector("stringWithUTF8String:"), text);
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    private static IntPtr Number(double value) =>
        SendDouble(Class("NSNumber"), Selector("numberWithDouble:"), value);

    private static void Set(IntPtr dictionary, IntPtr key, IntPtr value) =>
        SendVoid2(dictionary, Selector("setObject:forKey:"), value, key);

    private static void Release(IntPtr obj)
    {
        if (obj != IntPtr.Zero)
            objc_release(obj);
    }

    private readonly struct AutoreleasePool : IDisposable
    {
        private readonly IntPtr _pool;

        public AutoreleasePool()
        {
            _pool = Send(Class("NSAutoreleasePool"), Selector("new"));
        }

        public void Dispose()
        {
            if (_pool != IntPtr.Zero)
                SendVoid(_pool, Selector("drain"));
        }
    }

    private const string ObjC = "libobjc.dylib";
    private const string LibSystem = "libSystem.B.dylib";

    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC)] private static extern IntPtr objc_allocateClassPair(
        IntPtr superclass, string name, nuint extraBytes);
    [DllImport(ObjC)] private static extern void objc_registerClassPair(IntPtr cls);
    [DllImport(ObjC)] private static extern byte class_addMethod(
        IntPtr cls, IntPtr selector, IntPtr implementation, string types);
    [DllImport(ObjC)] private static extern void objc_release(IntPtr obj);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendDouble(IntPtr receiver, IntPtr selector, double argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendData(
        IntPtr receiver, IntPtr selector, byte[] bytes, nuint length);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(IntPtr receiver, IntPtr selector, IntPtr argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid2(
        IntPtr receiver, IntPtr selector, IntPtr first, IntPtr second);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidBool(IntPtr receiver, IntPtr selector, byte argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidLong(IntPtr receiver, IntPtr selector, long argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern double SendReturnDouble(IntPtr receiver, IntPtr selector);

    [DllImport(LibSystem)] private static extern IntPtr dlopen(string path, int mode);
    [DllImport(LibSystem)] private static extern IntPtr dlsym(IntPtr handle, string symbol);
}
