using System;
using System.IO;
using NUnit.Framework;
using Ohrbob.App.Services;
using Ohrbob.App.Tests.ViewModels;
using Ohrbob.App.ViewModels;

namespace Ohrbob.App.Tests.Services;

[TestFixture]
public class AudioPlayerHostTests
{
    private string _tempConfigPath = null!;

    [SetUp]
    public void SetUp()
    {
        _tempConfigPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + ".json");
    }

    [TearDown]
    public void TearDown()
    {
        AudioPlayerHost.Factory = null;
        try { File.Delete(_tempConfigPath); } catch { }
    }

    [Test]
    public void Factory_IsUsedWhenNoPlayerIsInjected()
    {
        var calls = 0;
        var player = new TestAudioPlayer();
        AudioPlayerHost.Factory = () =>
        {
            calls++;
            return player;
        };

        var vm = new MainViewModel(new ConfigService(_tempConfigPath), null, null, null, a => a());

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(vm, Is.Not.Null);
    }
}
