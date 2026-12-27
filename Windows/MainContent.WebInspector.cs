using System;
using System.Runtime.InteropServices;

namespace WinNewsWire;

public sealed partial class MainContent
{
    internal bool TryOpenWebInspector()
    {
        if (_shuttingDown) return false;
        var core = (_showingWebPage ? WebPageView : ContentWebView).CoreWebView2;
        if (core is null) return false;
        try { core.OpenDevToolsWindow(); }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            App.LogException("Open Web Inspector", error);
            ViewModel.StatusMessage = error.Message;
        }
        return true;
    }
}
