using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Ohrbob.App.Tests;

[TestFixture]
public class MacOsBundleTests
{
    private static string RepoFile(string relative) =>
        Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "../../../../", relative));

    [Test]
    public void MacOs_InfoPlistDeclaresAnIconThatExists()
    {
        var plist = File.ReadAllText(RepoFile("Ohrbob.App.Desktop/Info.plist"));

        var icon = Regex.Match(plist,
            "<key>CFBundleIconFile</key>\\s*<string>([^<]+)</string>");
        Assert.That(icon.Success, Is.True,
            "without CFBundleIconFile Finder and the Dock show the generic app icon");

        var iconFile = Path.Combine(
            RepoFile("Ohrbob.App.Desktop"), icon.Groups[1].Value + ".icns");
        Assert.That(File.Exists(iconFile), Is.True, $"{iconFile} is missing");

        // An ICNS container starts with the "icns" magic number; an empty or
        // misplaced file would make Launch Services fall back as well.
        var header = new byte[4];
        using (var stream = File.OpenRead(iconFile))
            Assert.That(stream.Read(header, 0, header.Length), Is.EqualTo(header.Length));
        Assert.That(System.Text.Encoding.ASCII.GetString(header), Is.EqualTo("icns"));
    }

    [Test]
    public void MacOs_BuildCopiesTheIconIntoTheBundle()
    {
        var script = File.ReadAllText(RepoFile("scripts/build-macos-app.sh"));

        Assert.That(script, Does.Contain(
            "Contents/Resources/AppIcon.icns"),
            "the icon must end up next to Info.plist in the built bundle");
    }
}
