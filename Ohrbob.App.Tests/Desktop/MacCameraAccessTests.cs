using System;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Ohrbob.App.Desktop;

namespace Ohrbob.App.Tests.Desktop;

[TestFixture]
public class MacCameraAccessTests
{
    private const string ObjC = "libobjc.dylib";
    private const string LibSystem = "libSystem.B.dylib";

    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector, nuint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(LibSystem)] private static extern IntPtr _Block_copy(IntPtr block);
    [DllImport(LibSystem)] private static extern void _Block_release(IntPtr block);

    [Test]
    public void MacOsCameraAuthorization_ReturnsAKnownStatus()
    {
        if (!OperatingSystem.IsMacOS())
            Assert.Ignore("AVFoundation authorization is only available on macOS");

        var status = MacCameraAccess.GetAuthorizationStatus();

        Assert.That(Enum.IsDefined(status), Is.True, $"unexpected authorization status: {status}");
    }

    // Guards the hand-rolled block literal against ABI mistakes: ObjC must
    // accept it, copy it and invoke the managed callback.
    [Test]
    public void CompletionBlock_IsAcceptedByObjCAndInvokesCallback()
    {
        if (!OperatingSystem.IsMacOS())
            Assert.Ignore("Objective-C blocks are only available on macOS");

        var granted = (bool?)null;
        var block = new MacBoolCompletionBlock(result => granted = result);

        var copied = _Block_copy(block.Pointer);
        Assert.That(copied, Is.Not.EqualTo(IntPtr.Zero));

        // NSIndexSet invokes its block with the index as the first argument.
        // Index 1 stands in for a YES BOOL argument in the completion block.
        var indexSet = Send(objc_getClass("NSIndexSet"), sel_registerName("indexSetWithIndex:"), 1);
        Assert.That(indexSet, Is.Not.EqualTo(IntPtr.Zero));
        SendVoid(indexSet, sel_registerName("enumerateIndexesUsingBlock:"), copied);

        Assert.That(granted, Is.True, "Objective-C did not invoke the managed callback");

        _Block_release(copied);
    }
}
