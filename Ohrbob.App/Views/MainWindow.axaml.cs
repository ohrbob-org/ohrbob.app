using System;
using Avalonia.Controls;

namespace Ohrbob.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // macOS draws the window chrome itself. Extending the client area into
        // it makes the titlebar transparent, so the app paints its own
        // background behind the traffic lights instead of showing a separate
        // grey band (the native titlebar still handles dragging and
        // double-click zoom). Avalonia 12 no longer has
        // ExtendClientAreaChromeHints: keeping the default
        // WindowDecorations.Full is what leaves the traffic lights in place.
        //
        // WindowDecorationMargin then reports the ~28pt titlebar, and the
        // screens keep everything interactive below it.
        if (OperatingSystem.IsMacOS())
        {
            ExtendClientAreaToDecorationsHint = true;
        }
    }
}
