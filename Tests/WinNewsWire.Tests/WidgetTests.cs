using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using WinNewsWire.Account;
using WinNewsWire.AppShared.Widgets;
using WinNewsWire.Articles;
using WinNewsWire.Core;
using Xunit;

namespace WinNewsWire.AppShared.Tests;

[Collection("Account storage")]
public sealed class WidgetTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "WinNewsWire.Widgets." + Guid.NewGuid().ToString("N"));
    private readonly List<Account.Account> _accounts = [];
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly DateTime _now = DateTime.UtcNow;

    public WidgetTests()
    {
        AppConfig.SetDataDirectoryOverride(_directory);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
    }

    [Fact]
    public async Task SnapshotMergesSubscribedArticlesAcrossActiveAccountsBeforeLimitingRows()
    {
        var first = Create("first");
        var second = Create("second+account");
        var inactive = Create("inactive");
        inactive.IsActive = false;
        var feed = first.AddFeed("https://example.org/news", "News", first.AddFolder("One"));
        first.AddFeed(feed.Url, folder: first.AddFolder("Two"));
        var removed = first.AddFeed("https://example.org/removed");
        first.RemoveFeed(removed);
        var other = second.AddFeed(feed.Url, "Other");
        other.EditedName = "Edited";
        await inactive.Database.UpdateArticlesAsync([Item(inactive.AddFeed(feed.Url), "inactive", 0)]);
        await first.Database.UpdateArticlesAsync(Enumerable.Range(1, 9).Select(i => Item(feed, $"{i}", i))
            .Append(Item(removed, "removed", 0)).Append(Item(feed, "old", 25, read: true, starred: true)));
        await second.Database.UpdateArticlesAsync([
            Item(other, "1", 0, starred: true, title: null),
            Item(other, "id/+?&%2F", 0.5, read: true, starred: true, title: "A <b>bold</b> &amp; ${literal} title")
        ]);

        var snapshot = await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count);
        Assert.Equal((10, 11, 10, 3), (snapshot.Unread.Total, snapshot.Today.Total, snapshot.TodayUnread, snapshot.Starred.Total));
        Assert.Equal(["1", "1", "2", "3", "4", "5", "6", "7", "8"], snapshot.Unread.Articles.Select(item => item.ArticleID));
        Assert.Equal("Edited", snapshot.Today.Articles[0].Feed);
        Assert.Equal("Summary & more", snapshot.Today.Articles[0].Title);
        Assert.Equal("A bold & ${literal} title", snapshot.Today.Articles[1].Title);
        Assert.Equal("old", snapshot.Starred.Articles[^1].ArticleID);

        snapshot.Save();
        var saved = Assert.IsType<WidgetSnapshot>(WidgetSnapshot.Load());
        var card = WidgetCard.Create("Today", WidgetCardSize.Medium, saved);
        var data = JsonSerializer.Deserialize<JsonElement>(card.Data);
        Assert.Equal("11, 10 unread", data.GetProperty("count").GetString());
        var articles = data.GetProperty("articles");
        Assert.Equal(5, articles.GetArrayLength());
        Assert.DoesNotContain("${literal}", card.Template);
        var special = articles.EnumerateArray().FirstOrDefault(item => item.GetProperty("title").GetString() == "A bold & ${literal} title");
        Assert.NotEqual(JsonValueKind.Undefined, special.ValueKind);
        Assert.Equal(new AppActivationRequest(AppActivationKind.ShowToday, ArticleID: "id/+?&%2F", AccountID: "second+account"),
            AppActivationRequest.FromInput(special.GetProperty("url").GetString()!));
    }

    [Theory]
    [InlineData(UnreadCountDisplay.Count, "7", "7, 7 unread")]
    [InlineData(UnreadCountDisplay.Dot, "\u2022", "7")]
    [InlineData(UnreadCountDisplay.Hidden, "", "7")]
    public async Task SizeAndPreferenceControlCountsButNotTheNumberOfAvailableArticles(
        UnreadCountDisplay display, string unread, string today)
    {
        var account = Create("account");
        var feed = account.AddFeed("https://example.org/feed");
        await account.Database.UpdateArticlesAsync(Enumerable.Range(0, 7).Select(i => Item(feed, $"{i}", i, starred: true)));
        var snapshot = await WidgetSnapshot.CaptureAsync(_accounts, display);
        JsonElement Data(string kind, bool large = false) =>
            JsonSerializer.Deserialize<JsonElement>(WidgetCard.Create(kind, large ? WidgetCardSize.Large : WidgetCardSize.Medium, snapshot).Data);
        var small = Data("Summary").GetProperty("feeds");
        Assert.Equal([unread, "7", "7"], small.EnumerateArray().Select(row => row.GetProperty("count").GetString()));
        Assert.Equal(["winnewswire://showunread", "winnewswire://showtoday", "winnewswire://showstarred"],
            small.EnumerateArray().Select(row => row.GetProperty("url").GetString()));
        Assert.Equal(unread, Data("Unread").GetProperty("count").GetString());
        Assert.Equal(today, Data("Today").GetProperty("count").GetString());
        Assert.Equal("7", Data("Starred").GetProperty("count").GetString());
        foreach (var kind in new[] { "Unread", "Today", "Starred" })
        {
            Assert.Equal(5, Data(kind).GetProperty("articles").GetArrayLength());
            Assert.Equal(7, Data(kind, true).GetProperty("articles").GetArrayLength());
            if (kind != "Today") Assert.Equal("", Data(kind, true).GetProperty("count").GetString());
        }
    }

    [Fact]
    public async Task CachedTodayRowsExpireAtTheRollingDayBoundaryEvenAfterTheReaderExits()
    {
        var account = Create("account");
        var feed = account.AddFeed("https://example.org/feed");
        await account.Database.UpdateArticlesAsync([
            Item(feed, "first", 22, read: true), Item(feed, "second", 21), Item(feed, "third", 23, starred: true)
        ]);
        (await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count)).Save();
        var snapshot = Assert.IsType<WidgetSnapshot>(WidgetSnapshot.Load(_now.AddMinutes(61)));
        Assert.Equal(2, snapshot.Today.Total);
        Assert.Equal(1, snapshot.TodayUnread);
        Assert.Equal(["second", "first"], snapshot.Today.Articles.Select(article => article.ArticleID));
        Assert.Equal(2, snapshot.Unread.Total);
        Assert.Equal("third", Assert.Single(snapshot.Starred.Articles).ArticleID);
        var tomorrow = Assert.IsType<WidgetSnapshot>(WidgetSnapshot.Load(_now.AddDays(1)));
        Assert.Empty(tomorrow.Today.Articles);
        Assert.Equal(0, tomorrow.Today.Total);
        Assert.Equal(0, tomorrow.TodayUnread);
        Assert.Empty(tomorrow.SelectedFeed(new(UnreadOnly: true))!.Articles);
    }

    [Fact]
    public async Task MissingPublicationDatesCompeteByArrivalTimeBeforeTheQueryLimit()
    {
        var account = Create("account");
        var feed = account.AddFeed("https://example.org/feed");
        await account.Database.UpdateArticlesAsync(Enumerable.Range(0, 10).Select(i => Item(feed, i.ToString(), i, starred: true)));
        var snapshot = await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count);
        Assert.Equal("0", snapshot.Unread.Articles[0].ArticleID);
        Assert.Equal("0", snapshot.Starred.Articles[0].ArticleID);
        var card = WidgetCard.Create("Unread", WidgetCardSize.Large, snapshot, textScale: 1.3);
        Assert.Equal(6, JsonSerializer.Deserialize<JsonElement>(card.Data).GetProperty("articles").GetArrayLength());
    }

    [Fact]
    public async Task FeedChoiceSelectsTheRightAccountAndFiltersBeforeLimitingEvenOutsideToday()
    {
        var first = Create("first");
        var second = Create("second");
        var feed = first.AddFeed("https://example.org/news?key=a+b&lang=fr", "News");
        first.AddFeed(feed.Url, "News", first.AddFolder("News"));
        var other = second.AddFeed(feed.Url, "News");
        await first.Database.UpdateArticlesAsync([Item(feed, "other", 1)]);
        await second.Database.UpdateArticlesAsync(Enumerable.Range(1, 20)
            .Select(i => Item(other, "item" + i, i + 25, read: i <= 10)));
        (await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count)).Save();
        var snapshot = WidgetSnapshot.Load()!;
        var root = JsonSerializer.Deserialize<JsonElement>(WidgetCard.Create("Today", WidgetCardSize.Large, snapshot).Data);
        var choices = root.GetProperty("settings").GetProperty("choices");
        Assert.Equal(["Today", "News (first)", "News (second)"], choices.EnumerateArray().Select(item => item.GetProperty("title").GetString()));
        var key = choices[2].GetProperty("value").GetString();
        var saved = WidgetOptions.FromInputs(JsonSerializer.Serialize(new { source = key, unreadOnly = "true" }), snapshot.Subscriptions);
        Assert.NotNull(saved);
        var options = WidgetOptions.FromState(JsonSerializer.Serialize(saved));
        var card = WidgetCard.Create("Today", WidgetCardSize.Large, snapshot, options);
        var data = JsonSerializer.Deserialize<JsonElement>(card.Data);
        Assert.Equal("10 unread", data.GetProperty("count").GetString());
        var articles = data.GetProperty("articles");
        Assert.Equal(9, articles.GetArrayLength());
        Assert.Equal(new AppActivationRequest(AppActivationKind.ShowFeed, feed.FeedID, "item11", second.AccountID),
            AppActivationRequest.FromUri(WidgetCard.OpenTarget(articles[0].GetRawText())!));
        Assert.Equal("item1", snapshot.SelectedFeed(options with { UnreadOnly = false })!.Articles.First().ArticleID);
        Assert.Equal(1, snapshot.Today.Total);
        second.IsActive = false;
        var remaining = await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count);
        Assert.Null(remaining.SelectedFeed(options));
        Assert.Null(WidgetOptions.FromInputs(JsonSerializer.Serialize(new { source = key, unreadOnly = true }), remaining.Subscriptions));
    }

    [Fact]
    public async Task UnreadOnlyTodayFillsAllSizesWithoutIncludingYesterdaysUnreadItems()
    {
        var account = Create("local");
        var feed = account.AddFeed("https://example.org/news", "News");
        await account.Database.UpdateArticlesAsync(Enumerable.Range(0, 20)
            .Select(i => Item(feed, "entry" + i, i, read: i < 10)).Append(Item(feed, "old", 25)));
        var snapshot = await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count);
        foreach (var (size, expected) in new[] { (WidgetCardSize.Small, 2), (WidgetCardSize.Medium, 5), (WidgetCardSize.Large, 9) })
        {
            var card = WidgetCard.Create("Today", size, snapshot, new(UnreadOnly: true));
            var data = JsonSerializer.Deserialize<JsonElement>(card.Data);
            Assert.Equal("10 unread", data.GetProperty("count").GetString());
            var rows = data.GetProperty("articles");
            Assert.Equal(expected, rows.GetArrayLength());
            Assert.All(rows.EnumerateArray(), row => Assert.Contains(AppActivationRequest.FromUri(WidgetCard.OpenTarget(row.GetRawText())!).ArticleID,
                Enumerable.Range(10, 10).Select(i => "entry" + i)));
            Assert.All(rows.EnumerateArray(), row => Assert.Equal(size != WidgetCardSize.Small, row.GetProperty("details").GetBoolean()));
        }
        Assert.Equal(20, snapshot.SelectedFeed(new())!.Total);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TodaySamplesAcrossSubscriptionsBeforeLimitingAndKeepsTheMixOnResize(bool unreadOnly)
    {
        var account = Create("first");
        var second = Create("second");
        var busy = account.AddFeed("https://example.org/busy", "Busy");
        var quiet = account.AddFeed("https://example.org/quiet", "Quiet");
        var other = second.AddFeed(busy.Url, "Other");
        await account.Database.UpdateArticlesAsync(Enumerable.Range(0, 14)
            .Select(i => Item(busy, "busy" + i, i, starred: true))
            .Append(Item(quiet, "quiet", 20))
            .Append(Item(quiet, "read", 19, read: true))
            .Append(Item(quiet, "expired", 25)));
        await second.Database.UpdateArticlesAsync([Item(other, "quiet", 21)]);
        var snapshot = await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count);
        var options = new WidgetOptions(UnreadOnly: unreadOnly);
        var large = snapshot.SelectedFeed(options)!;
        Assert.Equal(unreadOnly ? 16 : 17, large.Total);
        Assert.Equal(16, large.UnreadCount);
        Assert.Equal(9, large.Articles.Length);
        Assert.Equal(9, large.Articles.Select(row => (row.AccountID, row.ArticleID)).Distinct().Count());
        Assert.Equal(3, large.Articles.Take(3).Select(row => (row.AccountID, row.FeedID)).Distinct().Count());
        Assert.DoesNotContain(large.Articles, row => row.ArticleID == "expired" || unreadOnly && !row.Unread);
        Assert.Equal("busy0", snapshot.Unread.Articles[0].ArticleID);
        Assert.Equal("busy0", snapshot.Starred.Articles[0].ArticleID);
        snapshot.Save();
        var saved = WidgetSnapshot.Load()!;
        var small = JsonSerializer.Deserialize<JsonElement>(WidgetCard.Create("Today", WidgetCardSize.Small, saved, options).Data);
        var targets = small.GetProperty("articles").EnumerateArray().Select(row =>
            AppActivationRequest.FromUri(WidgetCard.OpenTarget(row.GetRawText())!));
        Assert.Equal(large.Articles.Take(2).Select(row => (row.AccountID, row.ArticleID)),
            targets.Select(target => (target.AccountID!, target.ArticleID!)));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public async Task ArticleMetadataIncludesLocalDateAndShortTime(string culture)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        var account = Create("local");
        var feed = account.AddFeed("https://example.org/news", "News");
        await account.Database.UpdateArticlesAsync([Item(feed, "timed", 2, starred: true)]);
        var snapshot = await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count);
        var local = snapshot.Today.Articles.Single().Date.ToLocalTime();
        foreach (var kind in new[] { "Today", "Unread", "Starred" })
        {
            var card = WidgetCard.Create(kind, WidgetCardSize.Medium, snapshot);
            var date = JsonSerializer.Deserialize<JsonElement>(card.Data).GetProperty("articles")[0].GetProperty("date").GetString();
            Assert.Contains(local.ToString("MMM d, yyyy"), date);
            Assert.Contains(local.ToString("t"), date);
        }
    }

    [Fact]
    public async Task RefreshCanDrawDifferentStoriesEvenWithOneSourceAndExpiryBackfillsFromTheNewest()
    {
        var account = Create("local");
        var feed = account.AddFeed("https://example.org/feed");
        await account.Database.UpdateArticlesAsync(Enumerable.Range(0, 20).Select(i => Item(feed, "story" + i, i)));
        var first = await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count, sampleSeed: 15);
        var next = await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count, sampleSeed: 25);
        Assert.NotEqual(first.SelectedFeed(new())!.Articles.Select(row => row.ArticleID),
            next.SelectedFeed(new())!.Articles.Select(row => row.ArticleID));
        Assert.Contains(first.SelectedFeed(new())!.Articles, row => row.Date < first.Today.Articles.Last().Date);
        first.Save();
        var later = _now.AddHours(12.5);
        var reloaded = WidgetSnapshot.Load(later)!;
        foreach (var unreadOnly in new[] { false, true })
        {
            var rows = reloaded.SelectedFeed(new(UnreadOnly: unreadOnly))!.Articles;
            Assert.Equal(9, rows.Length);
            Assert.Equal(9, rows.Select(row => row.ArticleID).Distinct().Count());
            Assert.All(rows, row => Assert.True(row.Date > later.AddHours(-24)));
        }
    }

    [Fact]
    public async Task ReloadBeforeFirstReaderLaunchDoesNotCreateAnAccount()
    {
        await WidgetRefresh.RefreshClosedAsync(_ => Assert.Fail("A missing profile is not an empty inbox."), CancellationToken.None);
        Assert.False(Directory.Exists(Path.Combine(AppConfig.AccountsDirectory, AccountManager.DefaultAccountID)));
    }

    [Fact]
    public async Task BackgroundReloadPublishesCachedHeadlinesThenNewArticlesWithoutKeepingAccountsOpen()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/feed";
        byte[] icon = [1, 2, 3];
        using (var account = new Account.Account(AccountManager.DefaultAccountID, AccountType.OnMyMac, "Local", new LocalAccountDelegate()))
        {
            var feed = account.AddFeed(url, "Example");
            await account.Database.UpdateArticlesAsync([Item(feed, "cached", 2)]);
            var previous = await WidgetSnapshot.CaptureAsync([account], UnreadCountDisplay.Count);
            previous.TodaySample[0] = previous.TodaySample[0] with { Icon = icon };
            previous.Save();
        }

        var snapshots = new List<WidgetSnapshot>();
        var refresh = WidgetRefresh.RefreshClosedAsync(snapshots.Add, timeout.Token);
        using var client = await listener.AcceptTcpClientAsync(timeout.Token);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
        bool publishedBeforeDownload = snapshots.Count == 1 && snapshots[0].Unread.Articles.Single().ArticleID == "cached";
        const string rss = """
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0"><channel><title>Example</title><link>https://example.org/</link><description>Feed</description>
            <item><guid>new</guid><title>Arrived</title><link>https://example.org/new</link></item></channel></rss>
            """;
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: application/rss+xml\r\nContent-Length: {rss.Length}\r\nConnection: close\r\n\r\n{rss}"), timeout.Token);
        await refresh;

        Assert.True(publishedBeforeDownload);
        Assert.Equal("Arrived", snapshots[^1].Unread.Articles[0].Title);
        Assert.Equal(icon, snapshots[^1].Unread.Articles[0].Icon);
        Assert.Equal(2, WidgetSnapshot.Load()!.Today.Total);
        using var exclusive = File.Open(Path.Combine(AppConfig.AccountsDirectory, AccountManager.DefaultAccountID, "DB.sqlite3"),
            FileMode.Open, FileAccess.Read, FileShare.None);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"url\":\"https://example.org/\"}")]
    [InlineData("{\"url\":\"winnewswire://subscribe?url=https%3A%2F%2Fexample.org\"}")]
    [InlineData("{\"url\":\"winnewswire://showfeed?account=one\"}")]
    [InlineData("{\"url\":\"winnewswire://showtoday?id=1&id=2\"}")]
    public void WidgetActionsOpenOnlyUnambiguousReaderTargets(string data)
        => Assert.Null(WidgetCard.OpenTarget(data));

    [Fact]
    public async Task MissingSnapshotIsNotInboxZeroAndChangesReplacePreviousHeadlines()
    {
        var initial = WidgetCard.Create("Unread", WidgetCardSize.Medium, WidgetSnapshot.Load());
        Assert.True(initial.IsPlaceholder);
        Assert.Contains("Open WinNewsWire", initial.Data);
        var account = Create("account");
        var feed = account.AddFeed("https://example.org/updates");
        await account.Database.UpdateArticlesAsync([Item(feed, "read-me", 26, starred: true)]);
        (await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count)).Save();
        await account.MarkAsync(["read-me"], ArticleStatus.Key.Read, true);
        await account.MarkAsync(["read-me"], ArticleStatus.Key.Starred, false);
        (await WidgetSnapshot.CaptureAsync(_accounts, UnreadCountDisplay.Count)).Save();
        var saved = WidgetSnapshot.Load();
        foreach (var kind in new[] { "Unread", "Today", "Starred" })
        {
            var card = WidgetCard.Create(kind, WidgetCardSize.Medium, saved);
            Assert.False(card.IsPlaceholder);
            Assert.Contains("There are no", card.Data);
            Assert.DoesNotContain("read-me", card.Data);
        }
        var summary = JsonSerializer.Deserialize<JsonElement>(WidgetCard.Create("Summary", WidgetCardSize.Small, saved).Data);
        Assert.All(summary.GetProperty("feeds").EnumerateArray(), row => Assert.Equal("0", row.GetProperty("count").GetString()));
    }

    private Account.Account Create(string id)
    {
        var account = new Account.Account(id, AccountType.OnMyMac, id, new LocalAccountDelegate());
        _accounts.Add(account);
        return account;
    }

    private Article Item(Feed feed, string id, double hours, bool read = false, bool starred = false, string? title = "Title")
        => new(feed.AccountID, id, feed.FeedID, id, title, "<p>Summary &amp; more</p>", null, null, null, null, null, null,
            hours == 0 ? null : _now.AddHours(-hours), null, null, null, new ArticleStatus(id, read, starred, _now));

    public void Dispose()
    {
        foreach (var account in _accounts) account.Dispose();
        AppConfig.SetDataDirectoryOverride(null);
        CultureInfo.CurrentCulture = _culture;
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
