using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WinNewsWire.Account;
using WinNewsWire.AppShared;
using WinNewsWire.AppShared.Widgets;
using WinNewsWire.Core;

namespace WinNewsWire.Widgets;

internal sealed class WidgetPublisher
{
    private readonly AccountManager _accounts;
    private readonly AppDefaults _defaults;
    private readonly Func<Action<WidgetSnapshot>?> _pinnedWidgets;
    internal static string PinEventName => @"Local\WinNewsWire.WidgetPinned." + global::Windows.ApplicationModel.Package.Current.Id.FamilyName;
    internal static string RefreshEventName => PinEventName + ".Refresh";
    private readonly EventWaitHandle? _pinEvent;
    private readonly RegisteredWaitHandle? _pinWait;
    private readonly EventWaitHandle? _refreshEvent;
    private readonly RegisteredWaitHandle? _refreshWait;
    private int _refreshRequested;
    private int _sampleSeed = Random.Shared.Next();
    private DateTime _nextSample = DateTime.UtcNow.AddMinutes(30);
    private readonly HashSet<Account.Account> _observed = [];
    private readonly SemaphoreSlim _changed = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _updates;

    internal static WidgetPublisher? Start(AccountManager accounts, AppDefaults defaults)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return null;
        try { return new(accounts, defaults, WidgetProvider.PinnedWidgets, PinEventName, RefreshEventName); }
        catch (Exception error) when (error is InvalidOperationException or COMException or UnauthorizedAccessException
            or WaitHandleCannotBeOpenedException or System.IO.IOException) { return null; }
    }

    internal WidgetPublisher(AccountManager accounts, AppDefaults defaults, Func<Action<WidgetSnapshot>?> pinnedWidgets,
        string? pinEventName = null, string? refreshEventName = null)
    {
        _accounts = accounts;
        _defaults = defaults;
        _pinnedWidgets = pinnedWidgets;
        if (pinEventName is not null)
        {
            _pinEvent = new(false, EventResetMode.AutoReset, pinEventName);
            _pinWait = ThreadPool.RegisterWaitForSingleObject(_pinEvent, (_, _) => Changed(null, EventArgs.Empty),
                null, Timeout.Infinite, executeOnlyOnce: false);
        }
        if (refreshEventName is not null)
        {
            _refreshEvent = new(false, EventResetMode.AutoReset, refreshEventName);
            _refreshWait = ThreadPool.RegisterWaitForSingleObject(_refreshEvent, (_, _) =>
            {
                Interlocked.Exchange(ref _refreshRequested, 1);
                Changed(null, EventArgs.Empty);
            }, null, Timeout.Infinite, executeOnlyOnce: false);
        }
        _accounts.AccountsDidChange += AccountsChanged;
        _defaults.Changed += PreferenceChanged;
        AccountsChanged(null, EventArgs.Empty);
        _updates = RunAsync();
    }

    private void AccountsChanged(object? sender, EventArgs args)
    {
        lock (_observed)
        {
            if (_stop.IsCancellationRequested) return;
            var current = _accounts.Accounts;
            foreach (var account in _observed.Except(current).ToArray()) Unobserve(account);
            foreach (var account in current)
            {
                if (!_observed.Add(account)) continue;
                account.AccountStructureChanged += Changed;
                account.ArticlesDeleted += Changed;
                account.UnreadCountChanged += Changed;
                account.NewArticlesDownloaded += Changed;
                account.StatusesChanged += Changed;
            }
        }
        Changed(sender, args);
    }

    private void Unobserve(Account.Account account)
    {
        _observed.Remove(account);
        account.AccountStructureChanged -= Changed;
        account.ArticlesDeleted -= Changed;
        account.UnreadCountChanged -= Changed;
        account.NewArticlesDownloaded -= Changed;
        account.StatusesChanged -= Changed;
    }

    private void PreferenceChanged(object? sender, string key)
    {
        if (key == AppDefaultsSharedExtensions.UnreadCountDisplayKey) Changed(sender, EventArgs.Empty);
    }

    private void Changed(object? sender, EventArgs args)
    {
        lock (_observed)
            if (!_stop.IsCancellationRequested && _changed.CurrentCount == 0) _changed.Release();
    }

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Also advance Today's rolling cutoff when automatic refresh is off.
                await _changed.WaitAsync(TimeSpan.FromMinutes(30), ct);
                if (Volatile.Read(ref _refreshRequested) == 0) await Task.Delay(TimeSpan.FromSeconds(2), ct);
                _changed.Wait(0);
                bool refresh = Interlocked.Exchange(ref _refreshRequested, 0) != 0;
                if (refresh || DateTime.UtcNow >= _nextSample)
                {
                    _sampleSeed = Random.Shared.Next();
                    _nextSample = DateTime.UtcNow.AddMinutes(30);
                }
                if (refresh && _accounts.CanRefresh)
                {
                    await PublishAsync();
                    try { await _accounts.RefreshAllAsync(ct: ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                    catch (Exception error) { App.LogException("Refresh feeds from widget", error); }
                }
                await PublishAsync();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task PublishAsync(bool closing = false)
    {
        try
        {
            var publish = await Task.Run(_pinnedWidgets);
            // Seed the first pin after exit, but don't read every account on each change for non-widget users.
            if (publish is null && !closing) return;
            var snapshot = await WidgetSnapshot.CaptureAsync(_accounts.ActiveAccounts, _defaults.GetUnreadCountDisplay(), _sampleSeed);
            await Task.Run(() =>
            {
                snapshot.Save();
                publish?.Invoke(snapshot);
            });
        }
        catch (Exception error) { App.LogException("Publish widget snapshot", error); }
    }

    internal async Task StopAsync()
    {
        _accounts.AccountsDidChange -= AccountsChanged;
        _defaults.Changed -= PreferenceChanged;
        _pinWait?.Unregister(null);
        _pinEvent?.Dispose();
        _refreshWait?.Unregister(null);
        _refreshEvent?.Dispose();
        lock (_observed)
        {
            _stop.Cancel();
            foreach (var account in _observed.ToArray()) Unobserve(account);
        }
        await _updates;
        await PublishAsync(closing: true);
        _changed.Dispose();
        _stop.Dispose();
    }
}
