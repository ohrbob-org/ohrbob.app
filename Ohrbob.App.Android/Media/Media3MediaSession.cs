using System;
using AndroidX.Media3.Session;
using AppMediaSessionService = Ohrbob.App.Services.Media.IMediaSessionService;
using Ohrbob.App.Services.Media;
using MediaLibrarySession = AndroidX.Media3.Session.MediaLibraryService.MediaLibrarySession;

namespace Ohrbob.App.Android.Media;

/// <summary>
/// Adapts the Media3 session to the shared <see cref="AppMediaSessionService"/>.
/// Standard transport commands are handled by ExoPlayer/the bridge; the events
/// remain available for custom controllers.
/// </summary>
internal sealed class Media3MediaSession : AppMediaSessionService
{
    private readonly MediaLibrarySession _session;
    private readonly Action<MediaSessionInfo> _update;

    public Media3MediaSession(MediaLibrarySession session, Action<MediaSessionInfo> update)
    {
        _session = session;
        _update = update;
    }

    public void Update(MediaSessionInfo info) => _update(info);

    public event EventHandler? PlayRequested
    {
        add { }
        remove { }
    }

    public event EventHandler? PauseRequested
    {
        add { }
        remove { }
    }

    public event EventHandler? TogglePlayPauseRequested
    {
        add { }
        remove { }
    }

    public event EventHandler? NextRequested
    {
        add { }
        remove { }
    }

    public event EventHandler? PreviousRequested
    {
        add { }
        remove { }
    }

    public event EventHandler<int>? SeekToRequested
    {
        add { }
        remove { }
    }

    public event EventHandler<int>? SeekByRequested
    {
        add { }
        remove { }
    }

    public event EventHandler<string?>? PlayFromMediaIdRequested
    {
        add { }
        remove { }
    }

    public void Dispose() => _session.Release();
}
