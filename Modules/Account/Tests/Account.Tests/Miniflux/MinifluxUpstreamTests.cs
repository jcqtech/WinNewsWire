using System.Net;
using System.Text.Json;
using WinNewsWire.Articles;
using WinNewsWire.Miniflux;
using WinNewsWire.Secrets;
using WinNewsWire.SyncDatabase;
using Xunit;

namespace WinNewsWire.Account.Tests.Miniflux;

public sealed class AccountMinifluxFolderSyncTest
{
    [Fact]
    public async Task FeedsLandInTheirCategoryFolders()
    {
        using var fixture = new MinifluxFixture();
        fixture.InitialResponses();
        var account = fixture.CreateAccount();
        await account.RefreshAllAsync();
        Assert.Equal(new Dictionary<string, string> { ["All"] = "1", ["Tech"] = "2", ["News"] = "3" },
            account.Folders.ToDictionary(folder => folder.Name!, folder => folder.ExternalID!));
        var folders = account.Folders.ToDictionary(folder => folder.Name!, folder => folder.Feeds.Select(feed => feed.ExternalID!).Order().ToArray());
        Assert.Equal(["101", "105"], folders["All"]);
        Assert.Equal(["102", "103"], folders["Tech"]);
        Assert.Equal(["104"], folders["News"]);
        Assert.Empty(account.TopLevelFeeds);
        var general = account.FlattenedFeeds().Single(feed => feed.ExternalID == "101");
        Assert.Equal("https://miniflux.test/feeds/general.xml", general.Url);
        Assert.Equal("General Feed", general.Name);
    }

    [Fact]
    public async Task RemovedAndAddedCategoriesUpdateFolders()
    {
        using var fixture = new MinifluxFixture();
        fixture.InitialResponses();
        var account = fixture.CreateAccount();
        await account.RefreshAllAsync();
        fixture.SetFixture("/v1/categories", "miniflux_categories_delete.json");
        await account.RefreshAllAsync();
        Assert.Equal(new Dictionary<string, string> { ["All"] = "1", ["Tech"] = "2" },
            account.Folders.ToDictionary(folder => folder.Name!, folder => folder.ExternalID!));
        fixture.SetFixture("/v1/categories", "miniflux_categories_add.json");
        await account.RefreshAllAsync();
        Assert.Equal(new Dictionary<string, string> { ["All"] = "1", ["Tech"] = "2", ["News"] = "3", ["Reviews"] = "4" },
            account.Folders.ToDictionary(folder => folder.Name!, folder => folder.ExternalID!));
    }
}

public sealed class MinifluxEndpointURLTests
{
    [Fact]
    public void PastedAPIURLBecomesBaseURL()
        => Assert.Equal(new Uri("https://miniflux.example.com"), WinNewsWire.Miniflux.Miniflux.NormalizedEndpointUrl(" miniflux.example.com/v1/ "));

    [Fact]
    public void SchemeWithNoHostIsRejected()
        => Assert.Null(WinNewsWire.Miniflux.Miniflux.NormalizedEndpointUrl("https://"));
}

public sealed class MinifluxEntryIDPagingTests
{
    [Fact]
    public async Task PagingByEntryIDDoesNotSkipWhenUnreadSetShrinks()
    {
        using var fixture = new MinifluxFixture();
        fixture.SetJson("after_entry_id=0", """{"total":4,"entries":[{"id":1,"feed_id":1},{"id":2,"feed_id":1}]}""");
        fixture.SetJson("after_entry_id=2", """{"total":2,"entries":[{"id":3,"feed_id":1},{"id":4,"feed_id":1}]}""");
        var account = fixture.CreateAccount();
        account.Settings.DetectedServerVersion = "2.1.0";
        var api = ((MinifluxAccountDelegate)account.Delegate).API;
        api.AccountSettings = account.Settings;
        api.Credentials = new(CredentialsType.MinifluxAPIToken, "", "token");
        Assert.Equal(new HashSet<long> { 1, 2, 3, 4 }, await api.RetrieveUnreadEntryIDsAsync());
    }
}

public sealed class MinifluxKeychainServerTests
{
    [Fact]
    public void ServerIncludesPortAndPath()
    {
        using var first = new MinifluxAPICaller("https://example.com/miniflux/");
        using var second = new MinifluxAPICaller("https://example.com:8443/miniflux");
        using var third = new MinifluxAPICaller("https://example.com/");
        Assert.Equal("example.com/miniflux", first.Server);
        Assert.Equal("example.com:8443/miniflux", second.Server);
        Assert.Equal("example.com", third.Server);
    }
}

public sealed class MinifluxModelDecodingTests
{
    [Fact]
    public void EntriesResponse()
    {
        var data = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "JSON", "miniflux_entries_page1.json"));
        var entries = JsonSerializer.Deserialize<MinifluxEntriesResponse>(data)!.Entries;
        var unreadStarred = entries.Single(entry => entry.EntryID == 5001);
        Assert.Equal(MinifluxEntryStatus.Unread, unreadStarred.Status);
        Assert.True(unreadStarred.Starred);
        Assert.NotNull(unreadStarred.ParsedDatePublished);
        Assert.Equal(MinifluxEntryStatus.Read, entries.Single(entry => entry.EntryID == 5002).Status);
        Assert.Null(entries.Single(entry => entry.EntryID == 5003).Author);
        var empty = entries.Single(entry => entry.EntryID == 5004);
        Assert.Empty(empty.Enclosures!);
        Assert.Null(empty.Attachments);
        var withEnclosures = entries.Single(entry => entry.EntryID == 5005);
        Assert.Equal(["https://media.example/ep1.mp3", "https://media.example/ep1.jpg"],
            withEnclosures.Attachments!.Select(attachment => attachment.Url));
        Assert.Equal(1234567, withEnclosures.Attachments![0].SizeInBytes);
        Assert.Null(withEnclosures.Attachments[^1].SizeInBytes);
        Assert.Equal("https://media.example/ep1.jpg", withEnclosures.ImageUrl);
    }
}

public sealed class MinifluxStarredFallbackTests
{
    [Fact]
    public async Task FallbackOnlyTogglesEntriesWhoseStateDiffers()
    {
        using var fixture = new MinifluxFixture();
        fixture.SetFixture("/v1/entries/5001", "miniflux_entry_5001_starred.json");
        fixture.SetFixture("/v1/entries/5002", "miniflux_entry_5002_unstarred.json");
        var account = fixture.CreateAccount();
        account.Settings.DetectedServerVersion = "2.1.0";
        var api = ((MinifluxAccountDelegate)account.Delegate).API;
        api.AccountSettings = account.Settings;
        api.Credentials = new(CredentialsType.MinifluxAPIToken, "", "token");
        await api.UpdateStarredAsync([5001, 5002], true);
        Assert.Equal(0, fixture.Handler.RequestCount("/entries/5001/bookmark"));
        Assert.True(fixture.Handler.RequestCount("/entries/5002/bookmark") > 0);
    }
}

public sealed class MinifluxSyncRegressionTests
{
    [Fact]
    public async Task FailedStarredSendKeepsItsQueuedStatusAfterReadSendSucceeds()
    {
        using var fixture = new MinifluxFixture();
        var account = fixture.CreateAccount();
        account.Settings.DetectedServerVersion = "2.1.0";
        await account.SyncDatabase.InsertStatusesAsync([new("5001", SyncStatus.SyncKey.Read, true), new("5001", SyncStatus.SyncKey.Starred, true)]);
        fixture.SetStatus("/v1/entries", HttpStatusCode.NoContent, HttpMethod.Put);
        fixture.SetStatus("/v1/entries/5001", HttpStatusCode.InternalServerError, HttpMethod.Get);
        await Assert.ThrowsAsync<ArticleStatusSyncException>(() => account.SendArticleStatusAsync());
        Assert.Empty(await account.SyncDatabase.SelectPendingArticleIDsForKeyAsync(SyncStatus.SyncKey.Read));
        Assert.Equal(new HashSet<string> { "5001" }, await account.SyncDatabase.SelectPendingArticleIDsForKeyAsync(SyncStatus.SyncKey.Starred));
    }

    [Fact]
    public async Task FailedInitialReconciliationIsRetried()
    {
        using var fixture = new MinifluxFixture();
        fixture.InitialResponses();
        fixture.SetStatus("/v1/entries/ids", HttpStatusCode.InternalServerError);
        var account = fixture.CreateAccount();
        await Assert.ThrowsAsync<HttpRequestException>(() => account.RefreshAllAsync());
        var firstCount = fixture.Handler.RequestCount("/v1/entries/ids");
        Assert.True(firstCount > 0);
        fixture.SetFixture("/v1/entries/ids", "miniflux_entry_ids.json");
        await account.RefreshAllAsync();
        Assert.True(fixture.Handler.RequestCount("/v1/entries/ids") > firstCount);
    }

    [Fact]
    public async Task RefreshAfterFailedInitialSyncSendsChangedAfter()
    {
        using var fixture = new MinifluxFixture();
        fixture.InitialResponses();
        fixture.SetStatus("/v1/entries/ids", HttpStatusCode.InternalServerError);
        var account = fixture.CreateAccount();
        await Assert.ThrowsAsync<HttpRequestException>(() => account.RefreshAllAsync());
        Assert.Equal(0, fixture.Handler.RequestCount("changed_after"));
        await Assert.ThrowsAsync<HttpRequestException>(() => account.RefreshAllAsync());
        Assert.True(fixture.Handler.RequestCount("changed_after") > 0);
    }

    [Fact]
    public async Task MissingArticleHTTPErrorDoesNotFailRefresh()
    {
        using var fixture = new MinifluxFixture();
        fixture.InitialResponses();
        fixture.SetFixture("/v1/entries/ids", "miniflux_entry_ids_missing_article.json");
        fixture.SetStatus("/v1/entries/9001", HttpStatusCode.InternalServerError);
        var account = fixture.CreateAccount();
        await account.RefreshAllAsync();
        Assert.True(fixture.Handler.RequestCount("/v1/entries/9001") > 0);
        Assert.NotNull(account.Settings.LastRefreshCompletedDate);
    }

    [Fact]
    public async Task InitialReconciliationPreservesPendingLocalStatus()
    {
        using var fixture = new MinifluxFixture();
        var account = fixture.CreateAccount();
        await account.Database.CreateStatusesIfNeededAsync(["5001"], defaultRead: false);
        await account.SyncDatabase.InsertStatusesAsync([new("5001", SyncStatus.SyncKey.Read, false)]);
        var changed = await RemoteSyncHelpers.ReconcileStatusesAsync(account, new HashSet<string>(), null);
        Assert.Equal(0, changed.UnreadRemoved);
        Assert.Equal(0, changed.UnreadAdded);
        Assert.Equal(new HashSet<string> { "5001" }, await account.Database.FetchStatusArticleIDsAsync(ArticleStatus.Key.Read, false));
    }
}

public sealed class MinifluxVersionFallbackTests
{
    [Fact]
    public async Task InitialSyncOnOldServerFallsBackToPagedEntries()
    {
        using var fixture = new MinifluxFixture();
        fixture.InitialResponses(oldVersion: true);
        var account = fixture.CreateAccount();
        await account.RefreshAllAsync();
        Assert.Contains("5001", await account.Database.FetchStatusArticleIDsAsync(ArticleStatus.Key.Read, false));
        Assert.Contains("5001", await account.Database.FetchStatusArticleIDsAsync(ArticleStatus.Key.Starred, true));
        Assert.Equal(0, fixture.Handler.RequestCount("/v1/entries/ids"));
    }
}

public sealed class MinifluxVersionTests
{
    [Fact]
    public void ComparesNumericallyNotLexicographically()
        => Assert.True(new MinifluxVersion(2, 3, 10).CompareTo(new(2, 3, 2)) > 0);

    [Fact]
    public void ParsesDevSuffixAndMissingComponent()
    {
        Assert.Equal(new(2, 3, 2), MinifluxVersion.Parse("2.3.2-dev"));
        Assert.Equal(new(2, 3, 0), MinifluxVersion.Parse("2.3"));
    }

    [Fact]
    public void WhollyNonNumericStringFailsToParse() => Assert.Null(MinifluxVersion.Parse("dev"));
}

public sealed class AccountManagerDuplicateEndpointTests
{
    [Fact]
    public void HostCaseTrailingSlashSchemeAndDefaultPortAreIgnored()
    {
        var endpoint = AccountManager.NormalizedEndpointForComparison(new("https://miniflux.example.com"));
        Assert.Equal(endpoint, AccountManager.NormalizedEndpointForComparison(new("https://Miniflux.Example.com/")));
        Assert.Equal(endpoint, AccountManager.NormalizedEndpointForComparison(new("https://miniflux.example.com:443")));
        Assert.Equal(endpoint, AccountManager.NormalizedEndpointForComparison(new("http://miniflux.example.com")));
    }

    [Fact]
    public void DifferentPathsDoNotMatch()
        => Assert.NotEqual(AccountManager.NormalizedEndpointForComparison(new("https://example.com/miniflux")),
            AccountManager.NormalizedEndpointForComparison(new("https://example.com/other")));

    [Fact]
    public void DuplicateRequiresSameUsernameAndServer()
    {
        using var fixture = new MinifluxFixture();
        var account = fixture.CreateAccount();
        account.CredentialUsername = "admin";
        account.Server = "https://first.miniflux.test";
        Assert.True(AccountManager.DuplicateServiceAccount(AccountType.Miniflux, "admin", new("https://first.miniflux.test"), [account]));
        Assert.False(AccountManager.DuplicateServiceAccount(AccountType.Miniflux, "admin", new("https://second.miniflux.test"), [account]));
        Assert.False(AccountManager.DuplicateServiceAccount(AccountType.Miniflux, "claude", new("https://first.miniflux.test"), [account]));
    }
}
