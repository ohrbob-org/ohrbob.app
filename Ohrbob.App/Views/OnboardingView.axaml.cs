using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;

namespace Ohrbob.App.Views;

public partial class OnboardingView : UserControl
{
    private IInsetsManager? _insets;
    private TopLevel? _topLevel;

    public OnboardingView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ApplyResponsiveLayout();
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
        Loaded += (_, _) =>
        {
            ApplySafeArea();
            ApplyResponsiveLayout();
        };
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _topLevel = TopLevel.GetTopLevel(this);

        if (_topLevel is not null)
            _topLevel.ScalingChanged += OnScalingChanged;

        if (_topLevel?.InsetsManager is { } insets && !ReferenceEquals(insets, _insets))
        {
            if (_insets is not null)
                _insets.SafeAreaChanged -= OnSafeAreaChanged;

            _insets = insets;
            _insets.SafeAreaChanged += OnSafeAreaChanged;
        }

        ApplySafeArea();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.ScalingChanged -= OnScalingChanged;
            _topLevel = null;
        }

        if (_insets is null) return;

        _insets.SafeAreaChanged -= OnSafeAreaChanged;
        _insets = null;
    }

    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e) => ApplySafeArea();

    private void OnScalingChanged(object? sender, EventArgs e) => ApplySafeArea();

    /// <summary>
    /// The gradient paints edge to edge behind the status bar and home
    /// indicator; only the header, connect panel and footer move inside the
    /// physical safe area.
    /// </summary>
    private void ApplySafeArea()
    {
        var safe = _insets?.SafeAreaPadding ?? default;
        OnboardingContent.Margin = new Thickness(safe.Left, safe.Top, safe.Right, safe.Bottom);
    }

    private void ApplyResponsiveLayout()
    {
        if (Bounds.Width <= 1) return;

        var narrow = Bounds.Width <= 880;
        OnboardingHero.IsVisible = !narrow;
        OnboardingBody.ColumnDefinitions = narrow
            ? new ColumnDefinitions("*")
            : new ColumnDefinitions("*,470");

        Grid.SetColumn(ConnectPanel, narrow ? 0 : 1);
    }
}
