#if PARITY_PROBE
using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using WinNewsWire.Account;
using WinNewsWire.AppShared;
using WinNewsWire.AppShared.Widgets;
using WinNewsWire.Articles;
using WinNewsWire.Core;
using WinNewsWire.Widgets;

namespace WinNewsWire.Diagnostics;

internal static partial class ParityProbe
{
    private static async Task<object?> CheckWidgetsAsync(MainWindow window, Account.Account account, Feed feed, Article article)
    {
        var defaults = AppDefaults.Shared;
        var model = window.ProbeContent.ViewModel;
        await window.ContentInitialization;
        await model.ProbeDrainViewUpdatesAsync();
        await AppShared.Favicons.FaviconDownloader.Shared.FaviconAsync(feed);
        var pinEvent = @"Local\WinNewsWire.WidgetProbe." + Guid.NewGuid().ToString("N");
        var refreshEvent = pinEvent + ".Refresh";
        var reload = WidgetRefreshGate.WithClosedReaderAsync(refreshEvent, ct => Task.Delay(Timeout.InfiniteTimeSpan, ct));
        await WidgetRefreshGate.WithClosedReaderAsync(refreshEvent, _ => throw new InvalidOperationException("Duplicate reload."));
        using var reader = await WidgetRefreshGate.EnterReaderAsync(refreshEvent).WaitAsync(TimeSpan.FromSeconds(5));
        await reload.WaitAsync(TimeSpan.FromSeconds(5));
        await WidgetRefreshGate.WithClosedReaderAsync(refreshEvent, _ => throw new InvalidOperationException("Two profile owners."));
        var checkedPins = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool pinned = false;
        var publisher = new WidgetPublisher(AccountManager.Shared, defaults, () =>
        {
            checkedPins.TrySetResult();
            return Volatile.Read(ref pinned) ? _ => { } : null;
        }, pinEvent, refreshEvent);
        try
        {
            await account.MarkAsync([article.ArticleID], ArticleStatus.Key.Starred, true);
            await checkedPins.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Require(WidgetSnapshot.Load() is null, "A reader with no pinned widgets wrote a snapshot during use.");
            Volatile.Write(ref pinned, true);
            using (var signal = EventWaitHandle.OpenExisting(pinEvent)) signal.Set();
            await WaitFor(() => Task.FromResult(WidgetSnapshot.Load()?.Starred.Total == 1), "Widget star update");
            var snapshot = WidgetSnapshot.Load()!;
            var icon = snapshot.Starred.Articles.Single().Icon;
            Require(icon is { Length: > 0 } && WindowsImage.LargestFramePixelSize(icon) == (1u, 1u),
                "The widget did not reuse the cached feed icon.");
            var card = WidgetCard.Create("Starred", WidgetCardSize.Medium, snapshot);
            var data = JsonSerializer.Deserialize<JsonElement>(card.Data);
            var request = AppActivationRequest.FromInput(data.GetProperty("articles")[0].GetProperty("url").GetString()!);
            await window.HandleActivationAsync(request);
            Require(model.SelectedSidebarItem?.Title == "Starred" && model.SelectedArticle?.Id == article.ArticleID,
                "The widget did not reveal the article in Starred.");
            var subscription = snapshot.Subscriptions.Single(item => item.FeedID == feed.FeedID);
            var feedCard = WidgetCard.Create("Today", WidgetCardSize.Small, snapshot, new(subscription.Key));
            var row = JsonSerializer.Deserialize<JsonElement>(feedCard.Data).GetProperty("articles")[0];
            var target = WidgetCard.OpenTarget(row.GetRawText()) ?? throw new InvalidOperationException("Missing feed article action.");
            var presenter = (OverlappedPresenter)window.AppWindow.Presenter;
            presenter.Minimize();
            await WaitFor(() => Task.FromResult(presenter.State == OverlappedPresenterState.Minimized), "Minimize reader");
            await window.HandleActivationAsync(AppActivationRequest.FromUri(target));
            await WaitFor(() => Task.FromResult(presenter.State != OverlappedPresenterState.Minimized
                && GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(window)), "Foreground reader after widget action");
            Require(ReferenceEquals(model.SelectedSidebarItem?.Tag, feed) && model.SelectedArticle?.Id == article.ArticleID,
                "The selected subscription was not opened with its article.");
            defaults.SetShowStarredFeed(false);
            await WaitFor(() => Task.FromResult(!model.SidebarItems.SelectMany(item => item.Children)
                .Any(item => item.Title == "Starred")), "Hidden Starred row");
            await window.HandleActivationAsync(AppActivationRequest.FromInput(data.GetProperty("url").GetString()!));
            Require(model.SelectedSidebarItem is null && model.ArticleListTitle == "Starred"
                && model.ArticleItems.Single().Id == article.ArticleID, "Hidden feed activation opened the wrong timeline.");
            await window.HandleActivationAsync(request);
            Require(model.SelectedArticle?.Id == article.ArticleID && !defaults.GetShowStarredFeed(),
                "The widget lost the article or changed sidebar preferences.");
            defaults.SetUnreadCountDisplay(UnreadCountDisplay.Dot);
            await WaitFor(() => Task.FromResult(WidgetSnapshot.Load()?.Display == UnreadCountDisplay.Dot), "Widget count preference");
            var refreshed = account.AddFeed(new Uri(new Uri(feed.Url), "/reading-feed").AbsoluteUri, "Widget refresh");
            presenter.Minimize();
            await WaitFor(() => Task.FromResult(presenter.State == OverlappedPresenterState.Minimized), "Minimize before widget reload");
            await WidgetProvider.RefreshAsync(refreshEvent, () => throw new InvalidOperationException("The reader is already running."));
            await WaitFor(() => Task.FromResult(WidgetSnapshot.Load()?.Unread.Articles.Any(item =>
                item.FeedID == refreshed.FeedID && item.Title.StartsWith("Reading fixture", StringComparison.Ordinal)) == true),
                "New widget headlines after a manual refresh");
            Require(presenter.State == OverlappedPresenterState.Minimized
                && GetForegroundWindow() != WinRT.Interop.WindowNative.GetWindowHandle(window),
                "Reloading a widget activated the reader.");
            await account.MarkAsync([article.ArticleID], ArticleStatus.Key.Starred, false);
        }
        finally { await publisher.StopAsync(); }
        Require(WidgetSnapshot.Load()?.Starred.Total == 0, "Shutdown lost the final change to the widget.");
        return new { CachedIcon = true, ArticleLink = true, Subscription = true, Foreground = true, Refresh = true, SilentReload = true,
            HiddenFeed = true, PreferenceUpdate = true, Shutdown = true };
    }
}
#endif
