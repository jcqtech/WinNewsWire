#if PARITY_PROBE
using System;
using System.Threading.Tasks;

namespace WinNewsWire.Diagnostics;

internal static partial class ParityProbe
{
    private static async Task<object?> CheckWebViewShutdownAsync(MainWindow window)
    {
        window.Activate();
        await window.ContentInitialization;
        const int cycles = 12;
        for (int index = 0; index < cycles; index++)
        {
            var other = App.OpenMainWindow();
            try
            {
                other.Activate();
                await other.ContentInitialization;
                await WaitFor(() => Task.FromResult(other.ProbeContent.ProbeWebViewReady), "Shutdown test reader");
                var core = other.ProbeContent.ProbeWebView.CoreWebView2;
                await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", """{"expression":"1 + 1","returnByValue":true}""");
                await other.ProbeContent.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(15));
                await other.ProbeContent.ShutdownAsync();
            }
            finally { await CloseWindowAsync(other); }
        }
        return new { WindowCycles = cycles, CdpResponseBeforeShutdown = true, RepeatedShutdown = true };
    }
}
#endif
