using SoundFlow.Abstracts.Devices;

namespace Ohrbob.App.Services;

/// <summary>Testable seam over the SoundFlow playback device.</summary>
internal interface IPlaybackDevice
{
    bool IsRunning { get; }

    void Start();

    void Stop();

    void Dispose();
}

internal sealed class AudioPlaybackDeviceAdapter : IPlaybackDevice
{
    private readonly AudioPlaybackDevice _device;

    public AudioPlaybackDeviceAdapter(AudioPlaybackDevice device) => _device = device;

    public bool IsRunning => _device.IsRunning;

    public void Start()
    {
        if (!_device.IsRunning)
            _device.Start();
    }

    public void Stop()
    {
        if (_device.IsRunning)
            _device.Stop();
    }

    public void Dispose() => _device.Dispose();
}
