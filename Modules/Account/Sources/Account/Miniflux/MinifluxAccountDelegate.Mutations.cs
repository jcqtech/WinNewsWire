using System.Diagnostics;
using WinNewsWire.Account;
using WinNewsWire.FeedFinder;
using ActivityKind = WinNewsWire.ActivityLog.ActivityKind;

namespace WinNewsWire.Miniflux;

public sealed partial class MinifluxAccountDelegate
{
    public async Task<Folder> CreateFolderAsync(Account.Account account, string name, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        API.AccountSettings = account.Settings;
        var category = await API.CreateCategoryAsync(name, ct);
        var folder = account.AddFolder(category.Title, matchExistingName: false);
        folder.ExternalID = ID(category.CategoryID);
        return folder;
    }

    public async Task RenameFolderAsync(Account.Account account, Folder folder, string name, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        API.AccountSettings = account.Settings;
        await API.RenameCategoryAsync(FolderID(folder), name, ct);
        folder.Name = name;
    }

    public async Task RemoveFolderAsync(Account.Account account, Folder folder, CancellationToken ct = default)
    {
        API.AccountSettings = account.Settings;
        await API.DeleteCategoryAsync(FolderID(folder), ct);
        account.ClearFeedSettings(folder.Feeds);
        account.RemoveFolder(folder);
    }

    public async Task<Feed?> CreateFeedAsync(Account.Account account, string urlOrSite, string? name, Folder? folder, CancellationToken ct)
    {
        API.AccountSettings = account.Settings;
        var specifiers = await FeedFinder.FeedFinder.FindAsync(urlOrSite, ct);
        var specifier = FeedSpecifier.BestFeed(specifiers) ?? throw new FeedNotFoundException();
        var categoryID = folder is not null ? FolderID(folder)
            : (await API.RetrieveCategoriesAsync(ct)).OrderBy(category => category.CategoryID).FirstOrDefault()?.CategoryID
                ?? throw new InvalidOperationException("Create a Miniflux category before subscribing.");
        var id = await API.CreateFeedAsync(specifier.UrlString, categoryID, ct);
        var remote = await API.RetrieveFeedAsync(id, ct);
        var destination = account.Folders.FirstOrDefault(item => item.ExternalID == ID(categoryID));
        var feed = account.CreateFeedModel(remote.FeedUrl, remote.Title, ID(id));
        feed.ExternalID = ID(id);
        feed.HomePageUrl = remote.SiteUrl;
        account.AddFeedToContainer(feed, destination);
        if (name is not null) await RenameFeedAsync(account, feed, name, ct);
        StartInitialDownload(account, feed, id);
        return feed;
    }

    public async Task RenameFeedAsync(Account.Account account, Feed feed, string name, CancellationToken ct = default)
    {
        API.AccountSettings = account.Settings;
        await API.RenameFeedAsync(FeedID(feed), name, ct);
        feed.EditedName = name;
        feed.OnDisplayNameChanged();
    }

    public async Task RemoveFeedAsync(Account.Account account, Feed feed, Folder? folder, CancellationToken ct = default)
    {
        API.AccountSettings = account.Settings;
        await API.DeleteFeedAsync(FeedID(feed), ct);
        account.ClearFeedSettings(feed);
        account.RemoveFeed(feed);
    }

    public Task MoveFeedAsync(Account.Account account, Feed feed, Folder? source, Folder? destination, CancellationToken ct = default)
        => AddFeedAsync(account, feed, destination, ct);

    public async Task AddFeedAsync(Account.Account account, Feed feed, Folder? folder, CancellationToken ct = default)
    {
        if (folder is null) throw new InvalidOperationException("Choose a Miniflux category.");
        API.AccountSettings = account.Settings;
        await API.MoveFeedAsync(FeedID(feed), FolderID(folder), ct);
        account.PerformBatchUpdate(() =>
        {
            account.RemoveFeed(feed);
            account.AddFeedToContainer(feed, folder);
        });
    }

    public async Task RestoreFeedAsync(Account.Account account, Feed feed, Folder? folder, CancellationToken ct = default)
    {
        if (account.ExistingFeedWithUrl(feed.Url) is { } existing)
            await AddFeedAsync(account, existing, folder, ct);
        else
            await CreateFeedAsync(account, feed.Url, feed.EditedName, folder, ct);
    }

    public async Task RestoreFolderAsync(Account.Account account, Folder folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder.Name);
        API.AccountSettings = account.Settings;
        var category = await API.CreateCategoryAsync(folder.Name, ct);
        folder.ExternalID = ID(category.CategoryID);
        var feeds = folder.Feeds.ToArray();
        folder.Feeds.Clear();
        account.RestoreFolder(folder);
        foreach (var feed in feeds)
        {
            try
            {
                await account.LogActivityAsync(ActivityKind.RestoreFeed,
                    () => RestoreFeedAsync(account, feed, folder, ct), detail: feed.NameForDisplay);
            }
            catch (Exception error) when (IsSyncError(error) || error is FeedNotFoundException
                || error is OperationCanceledException && !ct.IsCancellationRequested)
            {
                Trace.TraceError($"Miniflux could not restore feed {feed.Url}: {error}");
            }
        }
    }

    private void StartInitialDownload(Account.Account account, Feed feed, long id)
    {
        var task = InitialDownloadAsync(account, feed, id);
        lock (_pendingGate) _pending.Add(task);
        _ = task.ContinueWith(completed =>
        {
            lock (_pendingGate) _pending.Remove(completed);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task InitialDownloadAsync(Account.Account account, Feed feed, long id)
    {
        try
        {
            await account.LogActivityAsync(ActivityKind.RefreshFeedContent(feed.Url), async () =>
            {
                int offset = 0;
                while (true)
                {
                    var page = await API.RetrieveFeedEntriesAsync(id, offset, _lifetime.Token);
                    await ProcessEntriesAsync(account, page.Entries, _lifetime.Token);
                    offset += page.Entries.Count;
                    if (page.Entries.Count == 0 || offset >= page.Total) break;
                }
                await account.RecalculateUnreadCountsAsync();
            }, detail: feed.NameForDisplay);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsSyncError(error))
        {
            Trace.TraceError($"Miniflux initial article download failed: {error}");
        }
    }

    private static long FolderID(Folder folder) => ParseID(folder.ExternalID
        ?? throw new InvalidOperationException("The Miniflux category ID is missing. Refresh the account."));
    private static long FeedID(Feed feed) => ParseID(feed.ExternalID
        ?? throw new InvalidOperationException("The Miniflux feed ID is missing. Refresh the account."));
}
