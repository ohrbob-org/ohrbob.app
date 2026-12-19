using System.IO;
using NUnit.Framework;

namespace Ohrbob.App.Tests;

[TestFixture]
public class PlatformManifestTests
{
    private static string RepoFile(string relative) =>
        Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "../../../../", relative));

    [Test]
    public void Android_CameraFeatures_AreOptional()
    {
        var manifest = File.ReadAllText(RepoFile("Ohrbob.App.Android/Properties/AndroidManifest.xml"));

        Assert.That(manifest, Does.Contain("android.permission.CAMERA"));
        Assert.That(manifest, Does.Contain(
            "<uses-feature android:name=\"android.hardware.camera\" android:required=\"false\" />"));
        Assert.That(manifest, Does.Contain(
            "<uses-feature android:name=\"android.hardware.camera.autofocus\" android:required=\"false\" />"),
            "tablets without autofocus must still be able to install");
    }

    [Test]
    public void Ios_HasCameraUsageDescription()
    {
        var plist = File.ReadAllText(RepoFile("Ohrbob.App.iOS/Info.plist"));

        Assert.That(plist, Does.Contain("NSCameraUsageDescription"));
    }

    [Test]
    public void Ios_LauncherName_IsBranded()
    {
        var plist = File.ReadAllText(RepoFile("Ohrbob.App.iOS/Info.plist"));

        Assert.That(plist, Does.Contain("<key>CFBundleDisplayName</key>\n\t<string>ohrbob</string>"));
        Assert.That(plist, Does.Not.Contain("Ohrbob.App</string>"));
    }

    [Test]
    public void Ios_HasBackgroundAudioMode()
    {
        var plist = File.ReadAllText(RepoFile("Ohrbob.App.iOS/Info.plist"));

        Assert.That(plist, Does.Contain("<key>UIBackgroundModes</key>"));
        Assert.That(plist, Does.Contain("<string>audio</string>"));
    }

    [Test]
    public void Ios_SceneConfiguration_IsUnnamed()
    {
        var plist = File.ReadAllText(RepoFile("Ohrbob.App.iOS/Info.plist"));

        // Xcode 27 requires a scene manifest, but AvaloniaSceneDelegate.WillConnect
        // only creates the window when the scene configuration has no name. A
        // UISceneConfigurationName entry therefore leaves the app on a black screen.
        Assert.That(plist, Does.Contain("UIApplicationSceneManifest"));
        Assert.That(plist, Does.Contain("Avalonia_iOS_AvaloniaSceneDelegate"));
        Assert.That(plist, Does.Not.Contain("UISceneConfigurationName"));
    }

    [Test]
    public void Ios_LaunchScreen_UsesBrandedIconWithoutCopyright()
    {
        var xib = File.ReadAllText(RepoFile("Ohrbob.App.iOS/Resources/LaunchScreen.xib"));

        Assert.That(xib, Does.Contain("image=\"LaunchIcon\""));
        Assert.That(xib, Does.Not.Contain("Copyright"));
        Assert.That(xib, Does.Not.Contain("Ohrbob.App"));
    }

    [Test]
    public void Ios_LaunchIcons_HaveTransparentBackground()
    {
        var dir = RepoFile("Ohrbob.App.iOS/Assets.xcassets/LaunchIcon.imageset");
        var icons = Directory.GetFiles(dir, "LaunchIcon*.png");

        Assert.That(icons, Is.Not.Empty);
        foreach (var icon in icons)
        {
            var png = File.ReadAllBytes(icon);
            // PNG IHDR color type: 6 = RGBA, 4 = grayscale + alpha.
            Assert.That(png[25], Is.AnyOf(4, 6),
                Path.GetFileName(icon) + " must not have an opaque background");
        }
    }

    [Test]
    public void MacOs_HasCameraUsageDescription()
    {
        var plist = File.ReadAllText(RepoFile("Ohrbob.App.Desktop/Info.plist"));

        Assert.That(plist, Does.Contain("NSCameraUsageDescription"));
    }
}
