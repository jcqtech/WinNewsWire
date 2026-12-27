using System.Diagnostics;
using System.Text.Json;
using WinNewsWire.Account;
using WinNewsWire.AppShared.Extensions;
using WinNewsWire.Articles;
using WinNewsWire.ArticlesDatabase;
using WinNewsWire.Core;
using WinNewsWire.Images;

namespace WinNewsWire.AppShared.Widgets;

public sealed record WidgetArticle(string AccountID, string ArticleID, string Title, string Feed, DateTime Date, byte[]? Icon, bool Unread,
    string? FeedID = null)
{
    public static WidgetArticle FromArticle(Article article, string name, byte[]? icon)
    {
        var formatter = ArticleStringFormatter.Shared;
        var title = formatter.TruncatedTitle(article);
        if (string.IsNullOrWhiteSpace(title)) title = formatter.TruncatedSummary(article);
        if (string.IsNullOrWhiteSpace(title)) title = AppStrings.Get("WidgetUntitled");
        return new(article.AccountID, article.ArticleID, title, formatter.TruncatedFeedName(name),
            article.DatePublished ?? article.Status.DateArrived, icon, !article.Status.Read, article.FeedID);
    }
}

public sealed record WidgetFeed(int Total, WidgetArticle[] Articles, int UnreadCount = 0);

/// <summary>The provider can render the smart feeds without opening accounts or starting a refresh.</summary>
public sealed record WidgetSnapshot(WidgetFeed Unread, WidgetFeed Today, WidgetFeed Starred,
    int TodayUnread, UnreadCountDisplay Display)
{
    public const int MaxArticles = 9;
    public WidgetSubscription[] Subscriptions { get; init; } = [];
    public WidgetArticle[] TodaySample { get; init; } = [];
    public WidgetArticle[] UnreadTodaySample { get; init; } = [];
    private static string FilePath => Path.Combine(AppConfig.CachesDirectory, "widget-data.json");

    public static TodayArticleID[] SampleToday(IEnumerable<TodayArticleID> candidates, int seed)
    {
        // Draw without replacement in rounds so even the smallest card gets a mix of sources.
        var random = new Random(seed);
        var feeds = candidates.GroupBy(row => (row.AccountID, row.FeedID)).Select(group => group.ToArray()).ToArray();
        foreach (var feed in feeds) random.Shuffle(feed);
        var result = new List<TodayArticleID>(MaxArticles);
        for (int round = 0; round < MaxArticles; round++)
        {
            random.Shuffle(feeds);
            int before = result.Count;
            foreach (var feed in feeds)
            {
                if (round >= feed.Length) continue;
                result.Add(feed[round]);
                if (result.Count == MaxArticles) return result.ToArray();
            }
            if (result.Count == before) break;
        }
        return result.ToArray();
    }

    public static async Task<WidgetSnapshot> CaptureAsync(IEnumerable<Account.Account> accounts, UnreadCountDisplay display,
        int? sampleSeed = null, WidgetSnapshot? previous = null)
    {
        var cutoff = DateTime.UtcNow.AddHours(-24);
        var sources = accounts.Where(account => account.IsActive)
            .Select(account => (account.Database, account.NameForDisplay, Feeds: account.FlattenedFeeds().ToDictionary(feed => feed.FeedID)))
            .Where(source => source.Feeds.Count > 0).ToArray();
        var results = await Task.WhenAll(sources.Select(async source =>
        {
            var ids = source.Feeds.Keys;
            var database = source.Database;
            var counts = await database.FetchArticleCountsAsync(ids).ConfigureAwait(false);
            var unread = await database.FetchUnreadArticlesAsync(ids, MaxArticles).ConfigureAwait(false);
            var today = await database.FetchTodayArticleIDsAsync(ids, cutoff).ConfigureAwait(false);
            var starred = await database.FetchStarredAsync(ids, MaxArticles).ConfigureAwait(false);
            return (source.Feeds, counts, unread, today, starred);
        })).ConfigureAwait(false);

        var candidates = results.SelectMany(r => r.today).ToArray();
        var seed = sampleSeed ?? Random.Shared.Next();
        var sample = SampleToday(candidates, seed);
        var unreadSample = SampleToday(candidates.Where(row => row.Unread), seed);
        // Keep the newest rows for rolling expiry and backfill, independent of the random draw.
        var latest = candidates.OrderByDescending(row => row.Date).ThenBy(row => row.ArticleID, StringComparer.Ordinal)
            .ThenBy(row => row.AccountID, StringComparer.Ordinal).Take(MaxArticles).ToArray();
        var selected = sample.Concat(unreadSample).Concat(latest).ToLookup(row => row.AccountID, row => row.ArticleID);
        var fetched = await Task.WhenAll(sources.Select(async source =>
        {
            var articles = await source.Database.FetchArticlesByIDsAsync(selected[source.Database.AccountID]).ConfigureAwait(false);
            return articles.Where(article => source.Feeds.ContainsKey(article.FeedID))
                .Select(article => (Article: article, Feed: source.Feeds[article.FeedID]));
        })).ConfigureAwait(false);

        var icons = new Dictionary<Feed, byte[]?>();
        WidgetArticle Row(Article article, Feed feed)
        {
            if (!icons.TryGetValue(feed, out var icon))
                icons[feed] = icon = CachedIcon(feed) ?? previous?.SavedIcon(feed.AccountID, feed.FeedID);
            return WidgetArticle.FromArticle(article, feed.NameForDisplay, icon);
        }

        WidgetFeed Latest(long count, IEnumerable<(Article Article, Feed Feed)> rows)
        {
            var articles = rows.OrderByDescending(row => row.Article.DatePublished ?? row.Article.Status.DateArrived)
                .ThenBy(row => row.Article.ArticleID, StringComparer.Ordinal)
                .ThenBy(row => row.Article.AccountID, StringComparer.Ordinal)
                .Take(MaxArticles).Select(row => Row(row.Article, row.Feed)).ToArray();
            return new(checked((int)count), articles);
        }

        var headlines = fetched.SelectMany(rows => rows).ToDictionary(row => (row.Article.AccountID, row.Article.ArticleID),
            row => Row(row.Article, row.Feed));
        WidgetArticle[] Rows(TodayArticleID[] ids) => ids.Select(id => headlines.GetValueOrDefault((id.AccountID, id.ArticleID)))
            .OfType<WidgetArticle>().ToArray();

        return new(
            Latest(results.Sum(r => r.counts.UnreadCount), results.SelectMany(r => r.unread.Select(a => (a, r.Feeds[a.FeedID])))),
            new(candidates.Length, Rows(latest)),
            Latest(results.Sum(r => r.counts.StarredCount), results.SelectMany(r => r.starred.Select(a => (a, r.Feeds[a.FeedID])))),
            candidates.Count(row => row.Unread), display)
        {
            TodaySample = Rows(sample),
            UnreadTodaySample = Rows(unreadSample),
            Subscriptions = sources.SelectMany(source => source.Feeds.Values.Select(feed =>
                new WidgetSubscription(feed.AccountID, feed.FeedID, feed.NameForDisplay, source.NameForDisplay))).ToArray()
        };
    }

    public WidgetFeed? SelectedFeed(WidgetOptions options, string? accountsDirectory = null)
    {
        if (options.IsToday)
        {
            var cutoff = DateTime.UtcNow.AddHours(-24);
            int total = options.UnreadOnly ? TodayUnread : Today.Total;
            var sample = options.UnreadOnly ? UnreadTodaySample : TodaySample;
            var fallback = options.UnreadOnly ? Unread.Articles : Today.Articles;
            var rows = sample.Concat(fallback).Where(row => row.Date > cutoff && (!options.UnreadOnly || row.Unread))
                .DistinctBy(row => (row.AccountID, row.ArticleID)).Take(Math.Min(MaxArticles, total)).ToArray();
            return new(total, rows, TodayUnread);
        }

        var feed = Subscriptions.FirstOrDefault(subscription => subscription.Key == options.Source);
        if (feed is null || !FileUtilities.IsValidWindowsFileName(feed.AccountID)) return null;
        var path = Path.Combine(accountsDirectory ?? AppConfig.AccountsDirectory, feed.AccountID, "DB.sqlite3");
        if (!File.Exists(path)) return null;
        var result = ArticlesDatabaseStore.ReadFeedHeadlines(path, feed.AccountID, feed.FeedID, options.UnreadOnly, MaxArticles);
        var icon = SavedIcon(feed.AccountID, feed.FeedID);
        return new(options.UnreadOnly ? result.Unread : result.Total,
            result.Articles.Select(article => WidgetArticle.FromArticle(article, feed.Name, icon)).ToArray(), result.Unread);
    }

    private byte[]? SavedIcon(string accountID, string feedID) =>
        TodaySample.Concat(UnreadTodaySample).Concat(Today.Articles).Concat(Unread.Articles).Concat(Starred.Articles)
            .FirstOrDefault(row => row.AccountID == accountID && row.FeedID == feedID && row.Icon is { Length: > 0 })?.Icon;

    private static byte[]? CachedIcon(Feed feed)
    {
        if (!OperatingSystem.IsWindows() || !FeedImageDownloader.IsSharedCreated) return null;
        var source = new FeedImageSource(feed.Url, feed.HomePageUrl, feed.FaviconUrl, feed.IconUrl);
        if (FeedImageDownloader.Shared.CachedIcon(source) is not { } image) return null;
        try
        {
            return WindowsImage.ScaledImageData(image.Data, 28, alwaysEncodePng: true);
        }
        catch (Exception error) when (error is InvalidDataException or System.Runtime.InteropServices.COMException)
        {
            Trace.TraceWarning($"Could not prepare a widget icon: {error.Message}");
            return null;
        }
    }

    public void Save() => FileUtilities.WriteAllBytesAtomically(FilePath, JsonSerializer.SerializeToUtf8Bytes(this));

    public static WidgetSnapshot? Load() => Load(DateTime.UtcNow);

    internal static WidgetSnapshot? Load(DateTime now)
    {
        try
        {
            using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var snapshot = JsonSerializer.Deserialize<WidgetSnapshot>(stream);
            if (snapshot?.Subscriptions is null || !Enum.IsDefined(snapshot.Display)
                || snapshot.Subscriptions.Any(feed => feed is not { AccountID.Length: > 0, FeedID.Length: > 0, Name: not null, AccountName: not null })
                || !ValidRows(snapshot.TodaySample) || !ValidRows(snapshot.UnreadTodaySample)
                || !Valid(snapshot.Unread) || !Valid(snapshot.Starred) || !Valid(snapshot.Today)) return null;

            // Once one of the newest articles expires, all the omitted articles have expired too.
            var cutoff = now.AddHours(-24);
            snapshot = snapshot with
            {
                TodaySample = snapshot.TodaySample.Where(row => row.Date > cutoff).ToArray(),
                UnreadTodaySample = snapshot.UnreadTodaySample.Where(row => row.Date > cutoff).ToArray()
            };
            var current = snapshot.Today.Articles.TakeWhile(row => row.Date > cutoff).ToArray();
            if (current.Length < snapshot.Today.Articles.Length)
                return snapshot with { Today = new(current.Length, current), TodayUnread = current.Count(row => row.Unread) };
            var unread = snapshot.Unread.Articles.TakeWhile(row => row.Date > cutoff).Count();
            return unread < snapshot.Unread.Articles.Length ? snapshot with { TodayUnread = unread } : snapshot;
        }
        catch (FileNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"Could not load the widget snapshot: {error.Message}");
            return null;
        }

        static bool Valid(WidgetFeed? feed) => feed is { Total: >= 0 } && ValidRows(feed.Articles);
        static bool ValidRows(WidgetArticle[]? rows) => rows is { Length: <= MaxArticles }
            && rows.All(row => row is { AccountID.Length: > 0, ArticleID.Length: > 0, Title: not null, Feed: not null });
    }
}
