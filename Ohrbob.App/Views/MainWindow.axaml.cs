using System;
using Avalonia.Controls;
using Avalonia.Input;

namespace Ohrbob.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // macOS draws the window chrome itself. Extending the client area into
        // it makes the titlebar transparent, so the app paints its own
        // background behind the traffic lights instead of showing a separate
        // grey band. Avalonia 12 no longer has ExtendClientAreaChromeHints:
        // keeping the default WindowDecorations.Full leaves the native traffic
        // lights in place.
        //
        // Extending the client area also removes the native drag surface, so
        // MacTitleBar (MainWindow.axaml) is marked with the TitleBar role to
        // give the top strip back its move/double-click behaviour.
        //
        // WindowDecorationMargin reports the ~28pt titlebar, and the screens
        // keep everything interactive below it.
        if (OperatingSystem.IsMacOS())
        {
            ExtendClientAreaToDecorationsHint = true;
            MacTitleBar.IsVisible = true;
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (!OperatingSystem.IsMacOS())
            return;

        var titleBarHeight = WindowDecorationMargin.Top;
        if (titleBarHeight > 0)
            MacTitleBar.Height = titleBarHeight;
    }

    private void OnCloseWindowClick(object? sender, EventArgs e) => Close();

    private void OnMinimizeWindowClick(object? sender, EventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnZoomWindowClick(object? sender, EventArgs e) =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    // The Edit menu targets whichever text field has focus; without one the
    // commands are harmless no-ops. Avalonia's TextBox owns the clipboard and
    // undo behaviour, so these delegate to it instead of duplicating it.
    private void OnEditUndoClick(object? sender, EventArgs e) => Edit(box => box.Undo());

    private void OnEditRedoClick(object? sender, EventArgs e) => Edit(box => box.Redo());

    private void OnEditCutClick(object? sender, EventArgs e) => Edit(box => box.Cut());

    private void OnEditCopyClick(object? sender, EventArgs e) => Edit(box => box.Copy());

    private void OnEditPasteClick(object? sender, EventArgs e) => Edit(box => box.Paste());

    private void OnEditSelectAllClick(object? sender, EventArgs e) => Edit(box => box.SelectAll());

    private void Edit(Action<TextBox> action)
    {
        if (FocusManager?.GetFocusedElement() is TextBox textBox)
            action(textBox);
    }
}
