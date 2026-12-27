using WinNewsWire.Account;
using WinNewsWire.Core;

namespace WinNewsWire.AppShared.Widgets;

public static class WidgetRefresh
{
    public static async Task RefreshClosedAsync(Action<WidgetSnapshot> publish, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using var accounts = AccountManager.OpenForBackgroundRefresh();
        if (accounts is null) return;
        var display = new AppDefaults().GetUnreadCountDisplay();
        var seed = Random.Shared.Next();
        var previous = WidgetSnapshot.Load();

        async Task PublishAsync()
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = await WidgetSnapshot.CaptureAsync(accounts.ActiveAccounts, display, seed, previous).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            snapshot.Save();
            publish(snapshot);
        }

        await PublishAsync().ConfigureAwait(false);
        try { await accounts.RefreshAllAsync(ct: ct).ConfigureAwait(false); }
        finally
        {
            // A failed account must not hide updates committed by the other accounts.
            if (!ct.IsCancellationRequested) await PublishAsync().ConfigureAwait(false);
        }
    }
}
