using System;
using System.Runtime.InteropServices;

namespace Ohrbob.App.Desktop;

/// <summary>
/// Minimal Objective-C block literal for completion handlers that take a
/// single BOOL, such as AVCaptureDevice.requestAccessForMediaType:.
/// </summary>
internal sealed class MacBoolCompletionBlock
{
    private const string LibSystem = "libSystem.B.dylib";
    private const int BlockIsGlobal = 1 << 28;
    private static readonly IntPtr RtldDefault = new(-2);

    private readonly Action<bool> _callback;
    private readonly BoolBlockInvoke _invoke;
    private readonly IntPtr _block;

    public MacBoolCompletionBlock(Action<bool> callback)
    {
        _callback = callback;
        _invoke = OnInvoked;

        var globalBlockSymbol = dlsym(RtldDefault, "_NSConcreteGlobalBlock");
        if (globalBlockSymbol == IntPtr.Zero)
            throw new InvalidOperationException("_NSConcreteGlobalBlock is unavailable");

        // Block ABI on 64-bit macOS:
        //   isa, flags, reserved, invoke, descriptor
        // with a descriptor of { reserved, size }. The block captures nothing,
        // so it is a global block and the runtime can copy it by returning the
        // same pointer.
        var pointerSize = IntPtr.Size;
        var descriptor = Marshal.AllocHGlobal(pointerSize * 2);
        Marshal.WriteIntPtr(descriptor, 0, IntPtr.Zero);
        Marshal.WriteIntPtr(descriptor, pointerSize, pointerSize * 4);

        _block = Marshal.AllocHGlobal(pointerSize * 4);
        Marshal.WriteIntPtr(_block, 0, globalBlockSymbol);
        Marshal.WriteInt32(_block, pointerSize, BlockIsGlobal);
        Marshal.WriteInt32(_block, pointerSize + 4, 0);
        Marshal.WriteIntPtr(_block, pointerSize * 2,
            Marshal.GetFunctionPointerForDelegate(_invoke));
        Marshal.WriteIntPtr(_block, pointerSize * 3, descriptor);
    }

    public IntPtr Pointer => _block;

    private void OnInvoked(IntPtr block, byte granted) => _callback(granted != 0);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void BoolBlockInvoke(IntPtr block, byte granted);

    [DllImport(LibSystem)] private static extern IntPtr dlsym(IntPtr handle, string symbol);
}
