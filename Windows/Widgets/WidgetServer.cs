using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Windows.Widgets.Providers;

namespace WinNewsWire.Widgets;

internal static class WidgetServer
{
    private static readonly Guid ClassId = new("0fa8d68d-ce38-467d-918b-16184266ef2f");
    private static readonly ManualResetEvent Released = new(false);

    internal static void Run()
    {
        var factory = new Factory();
        uint cookie = 0;
        try
        {
            Marshal.ThrowExceptionForHR(CoRegisterClassObject(in ClassId, factory, 4, 1, out cookie));
            // A managed provider can outlive its last COM reference until collection. This process has no UI.
            while (!Released.WaitOne(TimeSpan.FromSeconds(30)))
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                if (Released.WaitOne(0)) break;
                CoAddRefServerProcess();
                Release();
            }
        }
        catch (Exception error)
        {
            App.LogException("Start widget provider", error);
            Environment.ExitCode = 1;
        }
        finally
        {
            if (cookie != 0) CoRevokeClassObject(cookie);
            GC.KeepAlive(factory);
        }
    }

    internal static void AddRef() => CoAddRefServerProcess();

    internal static void Release()
    {
        if (CoReleaseServerProcess() == 0) Released.Set();
    }

    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig] int CreateInstance(nint outer, in Guid iid, out nint instance);
        [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool takeLock);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Factory : IClassFactory
    {
        public int CreateInstance(nint outer, in Guid iid, out nint instance)
        {
            instance = 0;
            if (outer != 0) return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
            nint provider = 0;
            try
            {
                provider = WinRT.MarshalInspectable<IWidgetProvider>.FromManaged(new WidgetProvider());
                return Marshal.QueryInterface(provider, in iid, out instance);
            }
            catch (Exception error) { return Marshal.GetHRForException(error); }
            finally { if (provider != 0) Marshal.Release(provider); }
        }

        public int LockServer(bool takeLock)
        {
            if (takeLock) AddRef();
            else Release();
            return 0;
        }
    }

    [DllImport("ole32.dll")] private static extern int CoRegisterClassObject(in Guid clsid,
        [MarshalAs(UnmanagedType.IUnknown)] object factory, uint context, uint flags, out uint cookie);
    [DllImport("ole32.dll")] private static extern int CoRevokeClassObject(uint cookie);
    [DllImport("ole32.dll")] private static extern uint CoAddRefServerProcess();
    [DllImport("ole32.dll")] private static extern uint CoReleaseServerProcess();
}
