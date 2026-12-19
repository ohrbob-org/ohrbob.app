using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace Ohrbob.App.Desktop;

internal enum MacCameraAuthorization
{
    NotDetermined = 0,
    Restricted = 1,
    Denied = 2,
    Authorized = 3,
}

/// <summary>
/// Asks AVFoundation for camera access before OpenCV opens the capture device.
///
/// OpenCV's AVFoundation backend only checks the authorization status: when it
/// is still <see cref="MacCameraAuthorization.NotDetermined"/> OpenCV triggers
/// the system prompt and immediately fails to open the camera. Waiting for the
/// user's answer here means VideoCapture starts on a granted permission instead
/// of requiring the user to close and reopen the scanner.
/// </summary>
internal sealed class MacCameraAccess : ICameraAccess
{
    private const string AvFoundationFramework =
        "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";
    private const string ObjC = "libobjc.dylib";
    private const string LibSystem = "libSystem.B.dylib";

    private const int RtldNow = 2;

    private static readonly object Gate = new();
    private static IntPtr s_avFoundation;
    private static IntPtr s_mediaTypeVideo;
    private static MacBoolCompletionBlock? s_accessBlock;
    private static bool s_initialized;
    private static TaskCompletionSource<bool>? s_accessResult;

    public async Task<bool> EnsureAccessAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsMacOS())
            return true;

        try
        {
            var status = GetAuthorizationStatus();
            if (status == MacCameraAuthorization.Authorized)
                return true;

            if (status != MacCameraAuthorization.NotDetermined)
                return false;

            return await RequestAccessAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // If the AVFoundation bridge is unavailable, still fall back to
            // OpenCV so the scanner behaves as it did before this check.
            Log.Warning(ex, "Could not verify macOS camera permission; letting the capture backend try");
            return true;
        }
    }

    internal static MacCameraAuthorization GetAuthorizationStatus()
    {
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Camera authorization is only available on macOS.");

        EnsureInitialized();

        var raw = SendClassReturningLong(
            Class("AVCaptureDevice"),
            Selector("authorizationStatusForMediaType:"),
            s_mediaTypeVideo);
        return (MacCameraAuthorization)(int)raw;
    }

    private static Task<bool> RequestAccessAsync()
    {
        lock (Gate)
        {
            if (s_accessResult is not null)
                return s_accessResult.Task;

            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            s_accessResult = result;
            try
            {
                SendVoidTwoArguments(
                    Class("AVCaptureDevice"),
                    Selector("requestAccessForMediaType:completionHandler:"),
                    s_mediaTypeVideo,
                    s_accessBlock!.Pointer);
            }
            catch
            {
                s_accessResult = null;
                throw;
            }

            return result.Task;
        }
    }

    private static void OnAccessCompleted(bool granted)
    {
        TaskCompletionSource<bool>? result;
        lock (Gate)
        {
            result = s_accessResult;
            s_accessResult = null;
        }

        result?.TrySetResult(granted);
    }

    private static void EnsureInitialized()
    {
        if (s_initialized)
            return;

        lock (Gate)
        {
            if (s_initialized)
                return;

            s_avFoundation = dlopen(AvFoundationFramework, RtldNow);
            if (s_avFoundation == IntPtr.Zero)
                throw new InvalidOperationException("Could not load AVFoundation.framework");

            var mediaTypeSymbol = dlsym(s_avFoundation, "AVMediaTypeVideo");
            if (mediaTypeSymbol == IntPtr.Zero)
                throw new InvalidOperationException("AVMediaTypeVideo is unavailable");
            s_mediaTypeVideo = Marshal.ReadIntPtr(mediaTypeSymbol);
            if (s_mediaTypeVideo == IntPtr.Zero)
                throw new InvalidOperationException("AVMediaTypeVideo is null");

            s_accessBlock = new MacBoolCompletionBlock(OnAccessCompleted);
            s_initialized = true;
        }
    }

    private static IntPtr Class(string name)
    {
        var cls = objc_getClass(name);
        if (cls == IntPtr.Zero)
            throw new InvalidOperationException($"Objective-C class {name} is unavailable");
        return cls;
    }

    private static IntPtr Selector(string name) => sel_registerName(name);

    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendClassReturningLong(
        IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoidTwoArguments(
        IntPtr receiver, IntPtr selector, IntPtr first, IntPtr second);

    [DllImport(LibSystem)] private static extern IntPtr dlopen(string path, int mode);
    [DllImport(LibSystem)] private static extern IntPtr dlsym(IntPtr handle, string symbol);
}
