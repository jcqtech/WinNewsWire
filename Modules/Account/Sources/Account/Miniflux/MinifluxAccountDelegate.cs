using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using WinNewsWire.Account;
using WinNewsWire.Articles;
using WinNewsWire.Core;
using WinNewsWire.Parsers;
using WinNewsWire.Secrets;
using WinNewsWire.SyncDatabase;
using ActivityKind = WinNewsWire.ActivityLog.ActivityKind;

namespace WinNewsWire.Miniflux;

public sealed partial class MinifluxAccountDelegate : IAccountDelegate
{
    public AccountType Type => AccountType.Miniflux;
    public bool SupportsRemoteSync => true;
    public bool SupportsOpmlImport => true;
    public string? CredentialUsername => API.Credentials?.Username;
    public string? Server => API.Endpoint?.AbsoluteUri.TrimEnd('/');
    public MinifluxAPICaller API { get; }
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _pendingGate = new();
    private readonly HashSet<Task> _pending = [];
    private Task? _shutdown;

    public MinifluxAccountDelegate(string? endpoint = null, Credentials? credentials = null, HttpClient? http = null)
        => API = new(endpoint, credentials, http);

    public void CredentialsChanged(Credentials credentials) => API.Credentials = credentials;
    public Task ImportOpmlAsync(Account.Account account, ParserData data, CancellationToken ct = default)
    {
        API.AccountSettings = account.Settings;
        return API.ImportOpmlAsync(data.Data, ct);
    }
    public bool CanDisposeSynchronously { get { lock (_pendingGate) return _pending.Count == 0 && (_shutdown is null || _shutdown.IsCompleted); } }
    public void Dispose()
    {
        lock (_pendingGate)
        {
            if (!CanDisposeSynchronously) throw new InvalidOperationException("Await Miniflux disposal while initial article downloads finish.");
            if (_shutdown is not null) { _shutdown.GetAwaiter().GetResult(); return; }
            _lifetime.Cancel();
            API.Dispose();
            _lifetime.Dispose();
            _shutdown = Task.CompletedTask;
        }
    }
    public ValueTask DisposeAsync()
    {
        lock (_pendingGate)
        {
            if (_shutdown is not null) return new(_shutdown);
            _lifetime.Cancel();
            return new(_shutdown = DrainAsync(_pending.ToArray()));
        }
    }
    private async Task DrainAsync(Task[] tasks)
    {
        try { await Task.WhenAll(tasks); }
        finally
        {
            API.Dispose();
            _lifetime.Dispose();
        }
    }
    public async Task WaitForPendingWorkAsync(CancellationToken ct = default)
    {
        Task[] pending;
        lock (_pendingGate) pending = [.. _pending];
        await Task.WhenAll(pending).WaitAsync(ct);
    }

    public Task RefreshAllAsync(Account.Account account, IProgress<ProgressInfo>? progress, CancellationToken ct)
        => account.LogActivityAsync(ActivityKind.RefreshAll, async () =>
        {
            API.AccountSettings = account.Settings;
            await account.LogActivityAsync(ActivityKind.RefreshFeedList, async () =>
            {
                await API.DetectServerVersionAsync(ct);
                var categoriesTask = API.RetrieveCategoriesAsync(ct);
                var feedsTask = API.RetrieveFeedsAsync(ct);
                await Task.WhenAll(categoriesTask, feedsTask);
                SyncStructure(account, await categoriesTask, await feedsTask);
            });
            progress?.Report(new ProgressInfo(3, 5, 2));
            var initialSync = account.Settings.LastRefreshCompletedDate is null;
            await RemoteSyncHelpers.SendBeforeRefreshAsync(account, ct);
            await RefreshArticlesAsync(account, ct);
            if (initialSync) await ReconcileAllStatusesAsync(account, ct);
            await RefreshMissingArticlesAsync(account, ct);
            await account.RecalculateUnreadCountsAsync();
            account.Settings.LastRefreshCompletedDate = DateTime.UtcNow;
            progress?.Report(new ProgressInfo(0, 5, 5));
        });

    internal void SyncStructure(Account.Account account, IReadOnlyList<MinifluxCategory> categories, IReadOnlyList<MinifluxFeed> feeds)
    {
        var previous = account.FlattenedFeeds().ToDictionary(feed => feed.ExternalID ?? feed.FeedID, StringComparer.Ordinal);
        var categoryIDs = categories.Select(category => ID(category.CategoryID)).ToHashSet(StringComparer.Ordinal);
        var feedIDs = feeds.Select(feed => ID(feed.FeedID)).ToHashSet(StringComparer.Ordinal);
        if (categoryIDs.Count == categories.Count && feedIDs.Count == feeds.Count
            && MatchesStructure(account, categories, feeds, previous)) return;
        account.PerformBatchUpdate(() =>
        {
            account.ClearFeedSettings(previous.Values.Where(feed => !feedIDs.Contains(feed.ExternalID ?? feed.FeedID)));
            account.Folders.RemoveAll(folder => folder.ExternalID is null || !categoryIDs.Contains(folder.ExternalID));
            var folders = account.Folders.ToDictionary(folder => folder.ExternalID!, StringComparer.Ordinal);
            foreach (var category in categories)
            {
                var id = ID(category.CategoryID);
                if (!folders.TryGetValue(id, out var folder))
                    folders[id] = folder = account.AddFolder(category.Title, matchExistingName: false);
                folder.ExternalID = id;
                folder.Name = category.Title;
            }
            account.CreateMissingFeedSettings(feeds.Where(remote => !previous.ContainsKey(ID(remote.FeedID))
                    && remote.Category is { } category && folders.ContainsKey(ID(category.CategoryID)))
                .Select(remote => (remote.FeedUrl, new FeedSettingsDatabase.Row(ID(remote.FeedID),
                    HomePageUrl: SiteUrl(remote), ExternalID: ID(remote.FeedID)))));
            var assigned = new HashSet<Feed>();
            var destinations = new Dictionary<Folder, HashSet<Feed>>();
            foreach (var remote in feeds)
            {
                var id = ID(remote.FeedID);
                previous.TryGetValue(id, out var feed);
                string? siteUrl = SiteUrl(remote);
                if (feed is not null)
                {
                    feed.Name = remote.Title;
                    if (feed.EditedName is not null) feed.EditedName = null;
                    if (feed.HomePageUrl != siteUrl) feed.HomePageUrl = siteUrl;
                }
                if (remote.Category is null)
                {
                    Trace.TraceWarning($"Miniflux feed {id} has no category; leaving its local placement unchanged.");
                    continue;
                }
                if (feed is not null) assigned.Add(feed);
                var destination = folders.GetValueOrDefault(ID(remote.Category.CategoryID));
                if (destination is null) continue;
                feed ??= account.CreateFeedModel(remote.FeedUrl, remote.Title, id);
                if (feed.ExternalID != id) feed.ExternalID = id;
                if (feed.HomePageUrl != siteUrl) feed.HomePageUrl = siteUrl;
                if (feed.FolderRelationship is not null) feed.FolderRelationship = null;
                assigned.Add(feed);
                if (!destinations.TryGetValue(destination, out var desired))
                    destinations[destination] = desired = [];
                desired.Add(feed);
            }
            account.TopLevelFeeds.RemoveAll(feed => !feedIDs.Contains(feed.ExternalID ?? feed.FeedID) || assigned.Contains(feed));
            foreach (var folder in account.Folders)
            {
                destinations.TryGetValue(folder, out var desired);
                folder.Feeds.RemoveAll(feed => !feedIDs.Contains(feed.ExternalID ?? feed.FeedID)
                    || assigned.Contains(feed) && (desired is null || !desired.Contains(feed)));
                if (desired is not null) folder.Feeds.AddRange(desired.Except(folder.Feeds));
            }
        });
    }

    private static bool MatchesStructure(Account.Account account, IReadOnlyList<MinifluxCategory> categories,
        IReadOnlyList<MinifluxFeed> feeds, IReadOnlyDictionary<string, Feed> previous)
    {
        if (account.TopLevelFeeds.Count != 0 || categories.Count != account.Folders.Count || feeds.Count != previous.Count)
            return false;
        var folders = account.Folders.Where(folder => folder.ExternalID is not null)
            .ToDictionary(folder => folder.ExternalID!, StringComparer.Ordinal);
        if (categories.Any(category => !folders.TryGetValue(ID(category.CategoryID), out var folder)
            || folder.Name != category.Title)) return false;
        var placements = new Dictionary<Feed, string?>();
        foreach (var folder in account.Folders)
            foreach (var feed in folder.Feeds)
                if (!placements.TryAdd(feed, folder.ExternalID)) return false;
        return feeds.All(remote => remote.Category is { } category
            && previous.TryGetValue(ID(remote.FeedID), out var feed)
            && placements.TryGetValue(feed, out var folderID) && folderID == ID(category.CategoryID)
            && feed.Name == remote.Title && feed.EditedName is null && feed.HomePageUrl == SiteUrl(remote)
            && feed.ExternalID == ID(remote.FeedID) && feed.FolderRelationship is null);
    }

    private static string? SiteUrl(MinifluxFeed feed)
        => string.IsNullOrEmpty(feed.SiteUrl) ? null : feed.SiteUrl.NormalizedUrl();

    public Task SendArticleStatusAsync(Account.Account account, CancellationToken ct = default)
        => SendStatusesAsync(account, ct);

    private Task<int> SendStatusesAsync(Account.Account account, CancellationToken ct)
    {
        API.AccountSettings = account.Settings;
        return account.LogActivityAsync(ActivityKind.SendArticleStatuses, () => RemoteSyncHelpers.FlushPendingAsync(account,
            async (key, flag, ids, token) =>
            {
                var entryIDs = ids.Select(ParseID).ToArray();
                if (key == SyncStatus.SyncKey.Read) await API.UpdateReadAsync(entryIDs, flag, token);
                else await API.UpdateStarredAsync(entryIDs, flag, token);
            }, ct, batchSize: (_, _) => MinifluxAPICaller.StatusChunkSize, continueAfterFailure: true));
    }

    public async Task<bool> SyncArticleStatusAsync(Account.Account account, CancellationToken ct = default)
    {
        var sent = await SendStatusesAsync(account, ct);
        return await RefreshArticlesAsync(account, ct) > 0 || sent > 0;
    }

    public Task RefreshArticleStatusAsync(Account.Account account, CancellationToken ct = default)
        => RefreshArticlesAsync(account, ct);

    private Task<int> RefreshArticlesAsync(Account.Account account, CancellationToken ct)
        => account.LogActivityAsync(ActivityKind.RefreshArticles, async () =>
        {
            API.AccountSettings = account.Settings;
            var start = DateTime.UtcNow;
            var changedAfter = account.Settings.LastArticleFetchStartTime?.AddMinutes(-5);
            var publishedAfter = changedAfter is null ? start.AddMonths(-3) : (DateTime?)null;
            int offset = 0, changed = 0;
            while (true)
            {
                var response = await account.LogRefreshPageAsync(ActivityKind.RefreshArticles,
                    () => API.RetrieveEntriesAsync(offset, changedAfter, publishedAfter, ct),
                    page => $"{page.Entries.Count} articles");
                changed += await ProcessEntriesAsync(account, response.Entries, ct);
                offset += response.Entries.Count;
                if (response.Entries.Count == 0 || offset >= response.Total) break;
            }
            account.Settings.LastArticleFetchStartTime = start;
            return changed;
        });

    private async Task<int> ReconcileAllStatusesAsync(Account.Account account, CancellationToken ct)
    {
        HashSet<string>? unread = null, starred = null;
        Exception? failure = null;
        var unreadTask = API.RetrieveUnreadEntryIDsAsync(ct);
        var starredTask = API.RetrieveStarredEntryIDsAsync(ct);
        try { await Task.WhenAll(unreadTask, starredTask); }
        catch (Exception error) when (IsSyncError(error))
        {
            failure = starredTask.Exception?.InnerException ?? unreadTask.Exception?.InnerException ?? error;
            Trace.TraceError($"Miniflux status reconciliation failed: {failure}");
        }
        ct.ThrowIfCancellationRequested();
        if (unreadTask.IsCompletedSuccessfully) unread = unreadTask.Result.Select(ID).ToHashSet(StringComparer.Ordinal);
        if (starredTask.IsCompletedSuccessfully) starred = starredTask.Result.Select(ID).ToHashSet(StringComparer.Ordinal);
        var result = await RemoteSyncHelpers.ReconcileStatusesAsync(account, unread, starred);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return result.UnreadAdded + result.UnreadRemoved + result.StarredAdded + result.StarredRemoved;
    }

    private Task RefreshMissingArticlesAsync(Account.Account account, CancellationToken ct)
        => account.LogActivityAsync(ActivityKind.RefreshMissingArticles, async () =>
        {
            var ids = (await account.Database.FetchMissingArticleIDsAsync(DateTime.UtcNow.AddMonths(-3)))
                .Select(ParseID).OrderDescending().Take(250).ToArray();
            foreach (var chunk in ids.Chunk(50))
            {
                await account.LogRefreshPageAsync(ActivityKind.RefreshMissingArticles, async () =>
                {
                    var entries = new List<MinifluxEntry>();
                    var deleted = new List<string>();
                    foreach (var id in chunk)
                    {
                        try
                        {
                            if (await API.RetrieveEntryAsync(id, ct) is { } entry) entries.Add(entry);
                            else deleted.Add(ID(id));
                        }
                        catch (HttpRequestException error) when (error.StatusCode is not null)
                        {
                            Trace.TraceError($"Miniflux could not retrieve missing article {ID(id)}: {error.Message}");
                        }
                    }
                    await ProcessEntriesAsync(account, entries, ct);
                    if (deleted.Count > 0) await account.DeleteServerDeletedStatusesAsync(deleted, ct);
                    return entries.Count;
                }, count => $"{count} articles");
            }
        });

    private async Task<int> ProcessEntriesAsync(Account.Account account, IReadOnlyList<MinifluxEntry> entries, CancellationToken ct)
    {
        var feedIDs = account.FlattenedFeeds().ToDictionary(feed => feed.ExternalID ?? feed.FeedID, feed => feed.FeedID, StringComparer.Ordinal);
        var articles = entries.Select(entry =>
        {
            var id = ID(entry.EntryID);
            var feedID = ID(entry.FeedID);
            var item = new ParsedItem(id, id, feedID, entry.Url, null, entry.Title, null, entry.ContentHtml, null, null,
                null, entry.ImageUrl, null, entry.ParsedDatePublished, null,
                entry.Author is null ? null : new HashSet<ParsedAuthor> { new(entry.Author, null, null, null) }, null, entry.Attachments);
            return RemoteSyncHelpers.ArticleFromParsedItem(account, item, feedIDs.GetValueOrDefault(feedID, feedID), defaultRead: true);
        }).ToArray();
        ct.ThrowIfCancellationRequested();
        var added = await account.Database.UpdateArticlesAsync(articles);
        int changed = 0;
        await account.StatusMutationGate.WaitAsync(ct);
        try
        {
            var pendingRead = await account.SyncDatabase.SelectPendingArticleIDsForKeyAsync(SyncStatus.SyncKey.Read);
            var pendingStarred = await account.SyncDatabase.SelectPendingArticleIDsForKeyAsync(SyncStatus.SyncKey.Starred);
            foreach (var flag in new[] { false, true })
            {
                var readIDs = entries.Where(entry => entry.Status == (flag ? MinifluxEntryStatus.Read : MinifluxEntryStatus.Unread))
                    .Select(entry => ID(entry.EntryID)).Except(pendingRead);
                var starredIDs = entries.Where(entry => entry.Starred == flag).Select(entry => ID(entry.EntryID)).Except(pendingStarred);
                changed += (await account.Database.MarkAsync(readIDs, ArticleStatus.Key.Read, flag)).Count;
                changed += (await account.Database.MarkAsync(starredIDs, ArticleStatus.Key.Starred, flag)).Count;
            }
        }
        finally { account.StatusMutationGate.Release(); }
        if (added.Count > 0) account.RaiseNewArticlesDownloaded(added);
        return changed;
    }

    private static bool IsSyncError(Exception error)
        => error is HttpRequestException or IOException or InvalidDataException or JsonException
            or InvalidOperationException or TimeoutException or CredentialsException;
    private static string ID(long id) => id.ToString(CultureInfo.InvariantCulture);
    private static long ParseID(string id) => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        ? value : throw new InvalidDataException($"Invalid Miniflux ID: {id}");
}
