using System;
using System.Threading.Tasks;

namespace WinNewsWire.AppRuntime;

internal static class WebViewShutdown
{
    internal static async Task CloseAsync(Action closeWebPage, Action closeReader)
    {
        // CDP task continuations can run inside CdpHelper::HandleResponse, before
        // it erases the response callback. Let that native stack unwind before Close.
        await Task.Yield();
        try { closeWebPage(); }
        finally { closeReader(); }
    }
}
