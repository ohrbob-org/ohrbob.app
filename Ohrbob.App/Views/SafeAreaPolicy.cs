namespace Ohrbob.App.Views;

/// <summary>
/// Decides how the root view participates in platform safe-area handling.
/// </summary>
public static class SafeAreaPolicy
{
    /// <summary>
    /// Whether the <see cref="Avalonia.Controls.TopLevel"/> should pad the whole
    /// main view for the status and home areas.
    /// </summary>
    /// <remarks>
    /// The onboarding screen paints a full-bleed gradient and applies the inset
    /// to its own content (so its background reaches the physical screen edges).
    /// All other screens use the top-level padding, which leaves the themed
    /// canvas visible behind the system bars.
    /// </remarks>
    public static bool UseTopLevelAutoPadding(bool isConnected, bool isNowPlayingOpen)
        => isConnected && !isNowPlayingOpen;
}
