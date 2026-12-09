using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Ohrbob.App.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
