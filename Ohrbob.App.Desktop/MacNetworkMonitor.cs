using System;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Ohrbob.App.Services;
using Serilog;

namespace Ohrbob.App.Desktop;

/// <summary>
/// Watches macOS reachability through SystemConfiguration. Falls back to the
/// managed NetworkChange monitor if the native setup is unavailable.
/// </summary>
public sealed class MacNetworkMonitor : NetworkMonitorBase
{
    private const string ReachabilityHost = "captive.apple.com";
    private const uint CfStringEncodingUtf8 = 0x08000100;

    private IntPtr _target;
    private Callback? _callback;
    private ManagedNetworkMonitor? _fallback;
    private bool _started;

    public MacNetworkMonitor() : base(ReadOnline())
    {
    }

    protected override bool ProbeIsOnline() => ReadOnline();

    protected override void OnStartWatching()
    {
        if (_started)
            return;

        _started = true;
        try
        {
            _target = CreateTarget();
            if (_target == IntPtr.Zero)
                throw new InvalidOperationException("SCNetworkReachabilityCreateWithName failed");

            _callback = OnReachabilityChanged;
            var context = new Context { Version = IntPtr.Zero };
            if (!SCNetworkReachabilitySetCallback(_target, _callback, ref context))
                throw new InvalidOperationException("SCNetworkReachabilitySetCallback failed");

            if (!Schedule(_target))
                throw new InvalidOperationException("SCNetworkReachabilityScheduleWithRunLoop failed");

            Update(ReadFlags(_target));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Native macOS reachability is unavailable; using the managed network monitor");
            DisposeNative();
            _fallback = new ManagedNetworkMonitor();
            _fallback.NetworkBecameAvailable += OnFallbackAvailable;
            _fallback.StartWatching();
            Update(_fallback.IsOnline);
        }
    }

    protected override void OnStopWatching()
    {
        if (!_started)
            return;

        _started = false;
        DisposeNative();

        if (_fallback is not null)
        {
            _fallback.NetworkBecameAvailable -= OnFallbackAvailable;
            _fallback.StopWatching();
            _fallback = null;
        }
    }

    private void OnReachabilityChanged(IntPtr target, Flags flags, IntPtr info)
    {
        if (_started)
            Update(FlagsAreOnline(flags));
    }

    private void OnFallbackAvailable(object? sender, EventArgs e)
    {
        if (_fallback is not null)
            Update(_fallback.IsOnline);
    }

    private void DisposeNative()
    {
        if (_target != IntPtr.Zero)
        {
            try
            {
                Unschedule(_target);
            }
            catch (Exception)
            {
                // Best effort.
            }

            CFRelease(_target);
            _target = IntPtr.Zero;
        }

        _callback = null;
    }

    private static bool ReadOnline()
    {
        if (!OperatingSystem.IsMacOS())
            return new ManagedNetworkMonitor().IsOnline;

        var target = CreateTarget();
        if (target == IntPtr.Zero)
            return false;

        try
        {
            return ReadFlags(target);
        }
        finally
        {
            CFRelease(target);
        }
    }

    private static bool ReadFlags(IntPtr target)
    {
        return SCNetworkReachabilityGetFlags(target, out var flags) && FlagsAreOnline(flags);
    }

    private static bool FlagsAreOnline(Flags flags)
        => (flags & Flags.Reachable) != 0 && (flags & Flags.ConnectionRequired) == 0;

    private static IntPtr CreateTarget()
        => SCNetworkReachabilityCreateWithName(IntPtr.Zero, ReachabilityHost);

    private static bool Schedule(IntPtr target)
    {
        var runLoop = CFRunLoopGetMain();
        if (runLoop == IntPtr.Zero)
            return false;

        var mode = CFStringCreateWithCString(IntPtr.Zero, "kCFRunLoopDefaultMode", CfStringEncodingUtf8);
        if (mode == IntPtr.Zero)
            return false;

        try
        {
            return SCNetworkReachabilityScheduleWithRunLoop(target, runLoop, mode);
        }
        finally
        {
            CFRelease(mode);
        }
    }

    private static void Unschedule(IntPtr target)
    {
        var runLoop = CFRunLoopGetMain();
        if (runLoop == IntPtr.Zero)
            return;

        var mode = CFStringCreateWithCString(IntPtr.Zero, "kCFRunLoopDefaultMode", CfStringEncodingUtf8);
        if (mode == IntPtr.Zero)
            return;

        try
        {
            SCNetworkReachabilityUnscheduleFromRunLoop(target, runLoop, mode);
        }
        finally
        {
            CFRelease(mode);
        }
    }

    [Flags]
    private enum Flags : uint
    {
        TransientConnection = 1 << 0,
        Reachable = 1 << 1,
        ConnectionRequired = 1 << 2,
        ConnectionOnTraffic = 1 << 3,
        InterventionRequired = 1 << 4,
        ConnectionOnDemand = 1 << 5,
        IsLocalAddress = 1 << 16,
        IsDirect = 1 << 17,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Context
    {
        public IntPtr Version;
        public IntPtr Info;
        public IntPtr Retain;
        public IntPtr Release;
        public IntPtr CopyDescription;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Callback(IntPtr target, Flags flags, IntPtr info);

    private const string SystemConfiguration =
        "/System/Library/Frameworks/SystemConfiguration.framework/SystemConfiguration";
    private const string CoreFoundation =
        "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [DllImport(SystemConfiguration)]
    private static extern IntPtr SCNetworkReachabilityCreateWithName(IntPtr allocator, string nodeName);

    [DllImport(SystemConfiguration)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SCNetworkReachabilitySetCallback(
        IntPtr target, Callback callback, ref Context context);

    [DllImport(SystemConfiguration)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SCNetworkReachabilityScheduleWithRunLoop(
        IntPtr target, IntPtr runLoop, IntPtr runLoopMode);

    [DllImport(SystemConfiguration)]
    private static extern void SCNetworkReachabilityUnscheduleFromRunLoop(
        IntPtr target, IntPtr runLoop, IntPtr runLoopMode);

    [DllImport(SystemConfiguration)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SCNetworkReachabilityGetFlags(IntPtr target, out Flags flags);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFRunLoopGetMain();

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(
        IntPtr allocator, string cStr, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr cf);
}
