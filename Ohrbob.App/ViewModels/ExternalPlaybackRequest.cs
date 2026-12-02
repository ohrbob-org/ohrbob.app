namespace Ohrbob.App.ViewModels;

/// <summary>The stream and metadata for a station selected by an external media browser.</summary>
internal sealed record ExternalPlaybackRequest(
    string StreamUri,
    string Title,
    string? Artist,
    string? CoverUrl,
    int PositionSeconds);
