using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NUnit.Framework;

namespace Ohrbob.App.Tests.Views;

[TestFixture]
public class PressFeedbackTests
{
    [AvaloniaTest]
    public async Task Buttons_ScaleDownWhilePressed_AndKeepTheBounceTransition()
    {
        var button = new Button { Content = "press", Width = 140, Height = 44 };
        var window = new Window { Width = 320, Height = 200, Content = button };
        window.Show();
        window.Activate();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var center = button.TranslatePoint(
            new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;

        window.MouseDown(center, MouseButton.Left);
        await Task.Delay(300);
        Dispatcher.UIThread.RunJobs();

        Assert.That(button.RenderTransform?.Value.M11, Is.EqualTo(0.97).Within(0.001),
            "every button should visibly depress while pressed");

        var transition = button.Transitions?
            .OfType<TransformOperationsTransition>()
            .SingleOrDefault();
        Assert.That(transition, Is.Not.Null,
            "the press scale needs a transition to animate");
        Assert.That(transition!.Duration, Is.EqualTo(TimeSpan.FromMilliseconds(160)));
        Assert.That(transition.Easing, Is.InstanceOf<BackEaseOut>(),
            "releasing should overshoot slightly and bounce back");

        window.MouseUp(center, MouseButton.Left);
        window.Close();
    }

    [AvaloniaTest]
    public async Task Buttons_ReturnToFullSizeAfterRelease()
    {
        var button = new Button { Content = "press", Width = 140, Height = 44 };
        var window = new Window { Width = 320, Height = 200, Content = button };
        window.Show();
        window.Activate();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var center = button.TranslatePoint(
            new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;

        window.MouseDown(center, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.MouseUp(center, MouseButton.Left);
        await Task.Delay(300);
        Dispatcher.UIThread.RunJobs();

        Assert.That(button.RenderTransform?.Value.M11 ?? 1.0,
            Is.EqualTo(1.0).Within(0.005),
            "the button must spring back to its full size");

        window.Close();
    }

    [AvaloniaTest]
    public async Task TappableListRows_UseTheSamePressFeedback()
    {
        var list = new ListBox
        {
            Width = 240,
            Height = 120,
            ItemsSource = new[] { "one", "two" }
        };
        var window = new Window { Width = 400, Height = 240, Content = list };
        window.Show();
        window.Activate();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var row = list.GetVisualDescendants().OfType<ListBoxItem>().First();
        var center = row.TranslatePoint(
            new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;

        window.MouseDown(center, MouseButton.Left);
        await Task.Delay(300);
        Dispatcher.UIThread.RunJobs();

        Assert.That(row.RenderTransform?.Value.M11, Is.EqualTo(0.98).Within(0.001),
            "tappable list rows should depress too");

        window.MouseUp(center, MouseButton.Left);
        window.Close();
    }
}
