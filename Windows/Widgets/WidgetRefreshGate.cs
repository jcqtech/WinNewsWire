using System;
using System.Threading;
using System.Threading.Tasks;

namespace WinNewsWire.Widgets;

internal static class WidgetRefreshGate
{
    // Claim the profile before opening any accounts. A reader launch takes priority over a silent reload.
    internal static async Task<EventWaitHandle> EnterReaderAsync(string name)
    {
        var reader = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Reader");
        try
        {
            while (EventWaitHandle.TryOpenExisting(name + ".Background", out var background))
            {
                using (background) background.Set();
                await Task.Delay(50);
            }
            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    internal static async Task WithClosedReaderAsync(string name, Func<CancellationToken, Task> refresh)
    {
        using var background = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Background", out bool first);
        if (!first) return;
        if (EventWaitHandle.TryOpenExisting(name + ".Reader", out var reader))
        {
            reader.Dispose();
            return;
        }

        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var launched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(background, (_, _) => launched.TrySetResult(),
            null, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            var work = refresh(stop.Token);
            if (await Task.WhenAny(work, launched.Task) != work) await stop.CancelAsync();
            await work;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { wait.Unregister(null); }
    }
}
