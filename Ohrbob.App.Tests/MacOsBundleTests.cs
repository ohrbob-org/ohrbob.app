using System.Buffers.Binary;
using System.IO;
using System.Text;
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

        // The artwork must reach the edges of the 1024 px canvas. macOS 26
        // treats a large transparent margin as a shaped icon and insets it on
        // a grey tile, so make sure the 1024 px representation is present.
        var has1024 = false;
        using (var stream = File.OpenRead(iconFile))
        using (var reader = new BinaryReader(stream))
        {
            reader.ReadBytes(4);
            BinaryPrimitives.ReadUInt32BigEndian(reader.ReadBytes(4));
            while (stream.Position + 8 <= stream.Length)
            {
                var type = Encoding.ASCII.GetString(reader.ReadBytes(4));
                var length = BinaryPrimitives.ReadUInt32BigEndian(reader.ReadBytes(4));
                if (type == "ic10")
                    has1024 = true;
                if (length < 8)
                    break;
                stream.Seek(length - 8, SeekOrigin.Current);
            }
        }
        Assert.That(has1024, Is.True,
            "the icon must contain its 1024 px representation");
    }

    [Test]
    public void MacOs_BuildCopiesTheIconIntoTheBundle()
    {
        var script = File.ReadAllText(RepoFile("scripts/build-macos-app.sh"));

        Assert.That(script, Does.Contain(
            "Contents/Resources/AppIcon.icns"),
            "the icon must end up next to Info.plist in the built bundle");
    }

    [Test]
    public void MacOs_DefaultBuildIsUniversal()
    {
        var script = File.ReadAllText(RepoFile("scripts/build-macos-app.sh"));

        Assert.That(script, Does.Contain("TARGET=\"${1:-universal}\""),
            "an argument-free build must produce the universal bundle");
        Assert.That(script, Does.Contain("osx-arm64"));
        Assert.That(script, Does.Contain("osx-x64"));
        Assert.That(script, Does.Contain("lipo -create"),
            "the two architecture slices must be merged");
        Assert.That(script, Does.Contain("merge_universal_publish"));
    }
}
