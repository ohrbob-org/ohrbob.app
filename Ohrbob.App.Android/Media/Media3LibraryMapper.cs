using AndroidX.Media3.Common;
using Ohrbob.App.Models;
using Ohrbob.App.ViewModels;

namespace Ohrbob.App.Android.Media;

internal static class Media3LibraryMapper
{
    public const string RootId = "ohrbob_root";
    public const string SetupRequiredId = "setup_required";
    public const string LoadingId = "loading";

    public static MediaItem BuildRoot() => BuildItem(RootId, "Ohrbob", null, browsable: true, playable: false);

    public static MediaItem BuildSetupRequired() =>
        BuildItem(SetupRequiredId, "Set up Ohrbob on your phone", null, browsable: false, playable: false);

    public static MediaItem BuildLoading() =>
        BuildItem(LoadingId, "Loading…", null, browsable: false, playable: false);

    public static MediaItem BuildStation(StationWithFeedsDto station)
    {
        var model = station.Station;
        return BuildItem(
            model?.Id ?? RootId,
            model?.Name ?? "Unknown Station",
            model?.DisplayCoverUrl,
            browsable: false,
            playable: true);
    }

    public static MediaItem BuildStream(ExternalPlaybackRequest request)
    {
        var metadata = new MediaMetadata.Builder()
            .SetTitle(new Java.Lang.String(request.Title))
            .SetArtist(new Java.Lang.String(request.Artist ?? "Ohrbob"));

        if (!string.IsNullOrEmpty(request.CoverUrl))
            metadata.SetArtworkUri(global::Android.Net.Uri.Parse(request.CoverUrl));

        metadata.SetIsPlayable(Java.Lang.Boolean.ValueOf(true)).SetIsBrowsable(Java.Lang.Boolean.ValueOf(false));

        return new MediaItem.Builder()
            .SetMediaId(request.StreamUri)
            .SetUri(request.StreamUri)
            .SetMediaMetadata(metadata.Build())
            .Build()!;
    }

    private static MediaItem BuildItem(
        string mediaId,
        string title,
        string? artworkUrl,
        bool browsable,
        bool playable)
    {
        var metadata = new MediaMetadata.Builder()
            .SetTitle(new Java.Lang.String(title))
            .SetIsBrowsable(Java.Lang.Boolean.ValueOf(browsable))
            .SetIsPlayable(Java.Lang.Boolean.ValueOf(playable));

        if (!string.IsNullOrEmpty(artworkUrl))
            metadata.SetArtworkUri(global::Android.Net.Uri.Parse(artworkUrl));

        return new MediaItem.Builder()
            .SetMediaId(mediaId)
            .SetMediaMetadata(metadata.Build())
            .Build()!;
    }
}
