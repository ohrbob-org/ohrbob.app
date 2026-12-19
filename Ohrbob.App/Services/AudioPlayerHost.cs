namespace Ohrbob.App.Services;

/// <summary>
/// Lets each platform supply its own <see cref="IAudioPlayer"/> before the app
/// creates the main view model. Android uses ExoPlayer, iOS uses AVPlayer and
/// desktop falls back to SoundFlow.
/// </summary>
public static class AudioPlayerHost
{
    public static System.Func<IAudioPlayer>? Factory { get; set; }
}
