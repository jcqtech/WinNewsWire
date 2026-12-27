using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WinNewsWire.Secrets;

namespace WinNewsWire.AppRuntime;

public sealed partial class AppService
{
    private readonly Dictionary<(string AccountID, Account.IAccountDelegate Delegate), Task> _accountSetupRefreshes = new();

    internal Task RefreshAfterAccountSetupAsync(Account.Account account)
    {
        lock (_maintenanceGate)
        {
            if (_lifetime.IsCancellationRequested) throw new InvalidOperationException("The application is stopping.");
            var key = (account.AccountID, account.Delegate);
            if (_accountSetupRefreshes.TryGetValue(key, out var pending)) return pending;
            var task = RefreshAfterAccountSetupCoreAsync(account, _lifetime.Token);
            _accountSetupRefreshes.Add(key, task);
            _ = task.ContinueWith(_ =>
            {
                lock (_maintenanceGate) _accountSetupRefreshes.Remove(key);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }

    private async Task RefreshAfterAccountSetupCoreAsync(Account.Account account, CancellationToken ct)
    {
        try
        {
            await account.RefreshAllAsync(ct: ct);
            await SmartFeeds.RefreshAllAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException
            or InvalidOperationException or JsonException or AggregateException or Microsoft.Data.Sqlite.SqliteException
            or CredentialsException or OperationCanceledException)
        {
            await LogAsync("Refresh account after setup", error);
            if (!ct.IsCancellationRequested)
                foreach (var window in App.MainWindows) window.ReportAccountSetupRefreshError(account, error);
        }
    }
}
