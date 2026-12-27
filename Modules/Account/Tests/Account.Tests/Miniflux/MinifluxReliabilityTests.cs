using System.Net;
using System.Text;
using System.Text.Json;
using WinNewsWire.Articles;
using WinNewsWire.Miniflux;
using WinNewsWire.Secrets;
using WinNewsWire.SyncDatabase;
using Xunit;

namespace WinNewsWire.Account.Tests.Miniflux;

public sealed class MinifluxReliabilityTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }
    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    [Theory]
    [InlineData(CredentialsType.MinifluxAPIToken)]
    [InlineData(CredentialsType.MinifluxBasic)]
    public async Task ValidationUsesTheNativeAuthenticationAndSubpath(CredentialsType type)
    {
        var paths = new List<string>();
        using var http = new HttpClient(new Handler((request, _) =>
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            if (type == CredentialsType.MinifluxAPIToken)
            {
                Assert.Equal("token", Assert.Single(request.Headers.GetValues("X-Auth-Token")));
                Assert.Null(request.Headers.Authorization);
            }
            else
            {
                Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
                Assert.Equal("admin:token", Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization.Parameter!)));
                Assert.False(request.Headers.Contains("X-Auth-Token"));
            }
            return Task.FromResult(Json(request.RequestUri.AbsolutePath.EndsWith("/me", StringComparison.Ordinal)
                ? """{"username":"admin"}""" : """{"version":"2.3.2"}"""));
        }));
        using var api = new MinifluxAPICaller("https://miniflux.test/family/v1/",
            new(type, type == CredentialsType.MinifluxAPIToken ? "" : "admin", "token"), http);
        Assert.Equal(new(type, "admin", "token"), await api.ValidateCredentialsAsync());
        Assert.Equal(["/family/v1/me", "/family/v1/version"], paths);
    }

    [Theory]
    [InlineData("2.0.48", false)]
    [InlineData("2.0.49", true)]
    [InlineData("dev", true)]
    public async Task ValidationEnforcesTheSupportedServerFloor(string version, bool supported)
    {
        using var fixture = new MinifluxFixture();
        fixture.SetJson("/v1/me", """{"username":"admin"}""");
        fixture.SetJson("/v1/version", JsonSerializer.Serialize(new { version }));
        using var api = new MinifluxAPICaller("https://miniflux.test", new(CredentialsType.MinifluxAPIToken, "", "token"), fixture.Http);
        if (supported) Assert.NotNull(await api.ValidateCredentialsAsync());
        else await Assert.ThrowsAsync<InvalidOperationException>(() => api.ValidateCredentialsAsync());
    }

    [Fact]
    public async Task UnknownStarredStateIsNotToggledAndVersionDetectionHonorsSuspension()
    {
        using var fixture = new MinifluxFixture();
        fixture.SetJson("/v1/entries/5001", """{"id":5001,"feed_id":101,"starred":"unknown"}""");
        fixture.SetJson("/v1/version", """{"version":"2.3.2"}""");
        var account = fixture.CreateAccount();
        var api = ((MinifluxAccountDelegate)account.Delegate).API;
        api.AccountSettings = account.Settings;
        await api.UpdateStarredAsync([5001], true);
        Assert.Equal(0, fixture.Handler.RequestCount("/bookmark"));
        api.Suspend();
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.DetectServerVersionAsync());
        Assert.Equal(0, fixture.Handler.RequestCount("/v1/version"));
        api.Resume();
        await api.DetectServerVersionAsync();
        fixture.SetStatus("/v1/version", HttpStatusCode.ServiceUnavailable);
        await api.DetectServerVersionAsync();
        Assert.Equal("2.3.2", account.Settings.DetectedServerVersion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedIDSnapshotsRestartAndNeverApplyAnUnstableScan(bool alwaysChanging)
    {
        using var manager = new TestAccountManager();
        int attempts = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            if (request.RequestUri!.Query.Contains("offset=0", StringComparison.Ordinal))
            {
                attempts++;
                return Task.FromResult(Json("""{"total":4,"entry_ids":[1,2]}"""));
            }
            return Task.FromResult(Json(alwaysChanging || attempts == 1
                ? """{"total":3,"entry_ids":[4]}""" : """{"total":4,"entry_ids":[3,4]}"""));
        }));
        var account = manager.CreateAccount(accountDelegate: new MinifluxAccountDelegate("https://miniflux.test", http: http));
        var api = ((MinifluxAccountDelegate)account.Delegate).API;
        api.AccountSettings = account.Settings;
        account.Settings.DetectedServerVersion = "2.3.2";
        if (alwaysChanging)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => api.RetrieveUnreadEntryIDsAsync());
            Assert.Equal(3, attempts);
        }
        else
        {
            Assert.Equal(new HashSet<long> { 1, 2, 3, 4 }, await api.RetrieveUnreadEntryIDsAsync());
            Assert.Equal(2, attempts);
        }
    }

    [Fact]
    public void OptionalFieldsAreLenientButIDsAreRequiredAndRemain64Bit()
    {
        var entry = JsonSerializer.Deserialize<MinifluxEntry>("""
            {"id":9223372036854775806,"feed_id":5000000000,"title":12,"author":false,"status":"other",
             "starred":false,"enclosures":[{"url":"https://example.test/a.mp3","mime_type":34,"size":9223372036854775806}]}
            """)!;
        Assert.Equal(9223372036854775806, entry.EntryID);
        Assert.Equal(5000000000, entry.FeedID);
        Assert.Null(entry.Title);
        Assert.Null(entry.Author);
        Assert.Null(entry.Status);
        Assert.False(entry.Starred);
        Assert.Equal(9223372036854775806, Assert.Single(entry.Attachments!).SizeInBytes);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MinifluxEntry>("""{"feed_id":1}"""));
        Assert.Null(JsonSerializer.Deserialize<MinifluxFeed>("""{"id":1,"feed_url":"https://example.test/feed","category":false}""")!.Category);
        Assert.Null(JsonSerializer.Deserialize<MinifluxFeed>("""{"id":1,"feed_url":"https://example.test/feed","category":{"id":1,"title":null}}""")!.Category);
        Assert.Null(JsonSerializer.Deserialize<MinifluxEntry>("""{"id":1,"feed_id":1,"enclosures":[null]}""")!.Enclosures);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MinifluxEntriesResponse>("""{"total":0,"entries":null}"""));
    }

    [Fact]
    public async Task FolderIdentityAndServerMovesPreserveFeedObjects()
    {
        using var fixture = new MinifluxFixture();
        var account = fixture.CreateAccount();
        var provider = (MinifluxAccountDelegate)account.Delegate;
        var first = new MinifluxCategory(1, "Same");
        var second = new MinifluxCategory(2, "Same");
        var remote = new MinifluxFeed(101, "https://miniflux.test/feed", null, "Feed", first);
        provider.SyncStructure(account, [first, second], [remote]);
        var feed = Assert.Single(account.FlattenedFeeds());
        var originalFolder = account.Folders.Single(folder => folder.ExternalID == "1");
        Assert.Equal(2, account.Folders.Count);
        provider.SyncStructure(account, [first with { Title = "Renamed" }, second], [remote with { Category = second }]);
        Assert.Same(originalFolder, account.Folders.Single(folder => folder.ExternalID == "1"));
        Assert.Empty(originalFolder.Feeds);
        Assert.Same(feed, Assert.Single(account.Folders.Single(folder => folder.ExternalID == "2").Feeds));
        provider.SyncStructure(account, [first, second], [remote with { Category = null }]);
        Assert.Same(feed, Assert.Single(account.Folders.Single(folder => folder.ExternalID == "2").Feeds));
        Assert.Empty(account.TopLevelFeeds);
        provider.SyncStructure(account, [first, second], []);
        provider.SyncStructure(account, [first, second], [remote with { FeedID = 202 }]);
        Assert.Equal("202", Assert.Single(account.FlattenedFeeds()).FeedID);
        await account.Delegate.WaitForPendingWorkAsync();
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(5000, 500)]
    public void UnchangedCategoriesPreserveLocalFeedOrderWhenTheServerReordersItsResponse(int feedCount, int categoryCount)
    {
        using var fixture = new MinifluxFixture();
        var account = fixture.CreateAccount();
        var provider = (MinifluxAccountDelegate)account.Delegate;
        var categories = Enumerable.Range(1, categoryCount).Select(id => new MinifluxCategory(id, $"Category {id}")).ToArray();
        var remote = Enumerable.Range(0, feedCount)
            .Select(index => new MinifluxFeed(index + 101, $"https://miniflux.test/{index}", null,
                $"Feed {index}", categories[index % categoryCount])).ToArray();
        var initial = System.Diagnostics.Stopwatch.StartNew();
        provider.SyncStructure(account, categories, remote);
        output.WriteLine($"Initial synchronization of {feedCount} feeds: {initial.Elapsed.TotalMilliseconds:F2} ms.");
        var original = account.Folders.ToDictionary(folder => folder, folder => folder.Feeds.ToArray());
        var reversed = remote.AsEnumerable().Reverse().ToArray();
        int structureChanges = 0;
        account.AccountStructureChanged += (_, _) => structureChanges++;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        provider.SyncStructure(account, categories, reversed);
        output.WriteLine($"Refresh {feedCount} feeds in {categoryCount} categories: {elapsed.Elapsed.TotalMilliseconds:F2} ms, "
            + $"{(GC.GetAllocatedBytesForCurrentThread() - allocated) / 1048576d:F2} MiB allocated on the calling thread.");
        foreach (var (folder, feeds) in original) Assert.Equal(feeds, folder.Feeds);
        Assert.Equal(0, structureChanges);
        Assert.Empty(account.TopLevelFeeds);
    }

    [Fact]
    public void MetadataOnlyRefreshPreservesFeedIdentityAndLocalPreferences()
    {
        using var fixture = new MinifluxFixture();
        var account = fixture.CreateAccount();
        var provider = (MinifluxAccountDelegate)account.Delegate;
        var category = new MinifluxCategory(1, "Feeds");
        var remote = new MinifluxFeed(101, "https://miniflux.test/feed", "https://old.test/", "Old title", category);
        provider.SyncStructure(account, [category], [remote]);
        var feed = Assert.Single(Assert.Single(account.Folders).Feeds);
        feed.EditedName = "Local alias";
        feed.FolderRelationship = new() { ["legacy"] = "value" };
        feed.ReaderViewAlwaysEnabled = true;
        feed.NewArticleNotificationsEnabled = true;

        provider.SyncStructure(account, [category], [remote with { Title = "New title", SiteUrl = "https://new.test/" }]);

        Assert.Same(feed, Assert.Single(Assert.Single(account.Folders).Feeds));
        Assert.Equal("New title", feed.Name);
        Assert.Null(feed.EditedName);
        Assert.Null(feed.FolderRelationship);
        Assert.Equal(new Uri("https://new.test/"), new Uri(feed.HomePageUrl!));
        var stored = account.FeedSettingsDatabase.AllRows()[feed.Url];
        Assert.Equal("101", stored.ExternalID);
        Assert.Equal(feed.HomePageUrl, stored.HomePageUrl);
        Assert.True(stored.ReaderViewAlwaysEnabled);
        Assert.True(stored.NewArticleNotificationsEnabled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedFeedRestoreDoesNotAbortTheRestoredFolderOrLaterFeeds(bool timeout)
    {
        using var fixture = new MinifluxFixture();
        fixture.SetJson("/v1/categories", """{"id":9,"title":"Restored"}""", HttpMethod.Post);
        fixture.SetStatus("/v1/feeds/101", HttpStatusCode.ServiceUnavailable, HttpMethod.Put);
        fixture.SetStatus("/v1/feeds/102", HttpStatusCode.NoContent, HttpMethod.Put);
        using var responses = new HttpMessageInvoker(fixture.Handler, disposeHandler: false);
        using var http = new HttpClient(new Handler((request, ct) => timeout && request.RequestUri!.AbsolutePath == "/v1/feeds/101"
            ? Task.FromException<HttpResponseMessage>(new TaskCanceledException("The request timed out.", new TimeoutException()))
            : responses.SendAsync(request, ct)));
        var account = fixture.CreateAccount(http);
        var source = account.AddFolder("Existing subscriptions");
        source.ExternalID = "1";
        var unavailable = account.AddFeed("https://miniflux.test/unavailable", "Unavailable", source, "101");
        unavailable.ExternalID = "101";
        var available = account.AddFeed("https://miniflux.test/available", "Available", source, "102");
        available.ExternalID = "102";
        var restored = new Folder(account.AccountID, "Restored", 2);
        restored.Feeds.AddRange([unavailable, available]);

        await account.RestoreFolderAsync(restored);

        Assert.Contains(restored, account.Folders);
        Assert.Equal("9", restored.ExternalID);
        Assert.Same(available, Assert.Single(restored.Feeds));
        Assert.Same(unavailable, Assert.Single(source.Feeds));
        Assert.Equal(1, fixture.Handler.RequestCount("/v1/categories", HttpMethod.Post));
        Assert.Equal(1, fixture.Handler.RequestCount("/v1/feeds/102", HttpMethod.Put));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreflightTimeoutsAndMalformedPendingIdsDoNotPreventArticleRefresh(bool malformedID)
    {
        using var fixture = new MinifluxFixture();
        fixture.InitialResponses();
        using var responses = new HttpMessageInvoker(fixture.Handler, disposeHandler: false);
        using var http = new HttpClient(new Handler((request, ct) => request.Method == HttpMethod.Put
            ? Task.FromException<HttpResponseMessage>(new TaskCanceledException("The request timed out.", new TimeoutException()))
            : responses.SendAsync(request, ct)));
        var account = fixture.CreateAccount(http);
        string id = malformedID ? "not-a-server-id" : "5001";
        await account.SyncDatabase.InsertStatusesAsync([new(id, SyncStatus.SyncKey.Read, true)]);

        await account.RefreshAllAsync();

        Assert.NotNull(account.Settings.LastRefreshCompletedDate);
        Assert.True(fixture.Handler.RequestCount("/v1/entries?") > 0);
        Assert.Contains(id, await account.SyncDatabase.SelectPendingArticleIDsForKeyAsync(SyncStatus.SyncKey.Read));
    }

    [Fact]
    public async Task ExplicitPreflightCancellationStillStopsRefreshAndKeepsThePendingChange()
    {
        using var fixture = new MinifluxFixture();
        fixture.InitialResponses();
        using var cancellation = new CancellationTokenSource();
        using var responses = new HttpMessageInvoker(fixture.Handler, disposeHandler: false);
        using var http = new HttpClient(new Handler((request, ct) =>
        {
            if (request.Method != HttpMethod.Put) return responses.SendAsync(request, ct);
            cancellation.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(ct);
        }));
        var account = fixture.CreateAccount(http);
        await account.SyncDatabase.InsertStatusesAsync([new("5001", SyncStatus.SyncKey.Read, true)]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => account.RefreshAllAsync(ct: cancellation.Token));

        Assert.Null(account.Settings.LastRefreshCompletedDate);
        Assert.Equal(0, fixture.Handler.RequestCount("/v1/entries?"));
        Assert.Contains("5001", await account.SyncDatabase.SelectPendingArticleIDsForKeyAsync(SyncStatus.SyncKey.Read));
    }

    [Fact]
    public async Task OverlappingLegacySendsCannotToggleTheSameEntryTwice()
    {
        using var manager = new TestAccountManager();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int toggles = 0;
        using var http = new HttpClient(new Handler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(ct);
                return Json("""{"id":5001,"feed_id":101,"starred":false}""");
            }
            Interlocked.Increment(ref toggles);
            return new(HttpStatusCode.NoContent);
        }));
        var account = manager.CreateAccount(accountDelegate: new MinifluxAccountDelegate("https://miniflux.test", http: http));
        await account.SyncDatabase.InsertStatusesAsync([new("5001", SyncStatus.SyncKey.Starred, true)]);
        var first = account.Delegate.SendArticleStatusAsync(account);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = account.Delegate.SendArticleStatusAsync(account);
        release.TrySetResult();
        await Task.WhenAll(first, second);
        Assert.Equal(1, toggles);
        Assert.Equal(0, await account.SyncDatabase.SelectPendingCountAsync());
    }

    [Fact]
    public async Task FailedStatusChunksDoNotBlockLaterChunksOrArticleRefresh()
    {
        using var manager = new TestAccountManager();
        int calls = 0;
        using var http = new HttpClient(new Handler((request, _) =>
            Task.FromResult(new HttpResponseMessage(Interlocked.Increment(ref calls) == 1 ? HttpStatusCode.InternalServerError : HttpStatusCode.NoContent))));
        var account = manager.CreateAccount(accountDelegate: new MinifluxAccountDelegate("https://miniflux.test", http: http));
        await account.SyncDatabase.InsertStatusesAsync(Enumerable.Range(1, 1001).Select(id => new SyncStatus(id.ToString(), SyncStatus.SyncKey.Read, true)));
        await Assert.ThrowsAsync<ArticleStatusSyncException>(() => account.SendArticleStatusAsync());
        Assert.Equal(2, calls);
        Assert.Equal(1000, await account.SyncDatabase.SelectPendingCountAsync());

        using var fixture = new MinifluxFixture();
        fixture.InitialResponses();
        var refreshing = fixture.CreateAccount();
        fixture.SetStatus("/v1/entries", HttpStatusCode.InternalServerError, HttpMethod.Put);
        await refreshing.SyncDatabase.InsertStatusesAsync([new("5001", SyncStatus.SyncKey.Read, true)]);
        await refreshing.RefreshAllAsync();
        Assert.NotNull(refreshing.Settings.LastRefreshCompletedDate);
        Assert.Contains("5001", await refreshing.SyncDatabase.SelectPendingArticleIDsForKeyAsync(SyncStatus.SyncKey.Read));
    }

    [Fact]
    public async Task MissingBackfillIsBoundedAndConfirmedDeletionsAreNotRequestedForever()
    {
        using var fixture = new MinifluxFixture();
        fixture.InitialResponses();
        fixture.SetJson("/v1/entries?", """{"total":0,"entries":[]}""");
        fixture.SetJson("/v1/entries/ids", JsonSerializer.Serialize(new { total = 300, entry_ids = Enumerable.Range(9001, 300).ToArray() }));
        fixture.SetStatus("/v1/entries/", HttpStatusCode.NotFound);
        var account = fixture.CreateAccount();
        await account.RefreshAllAsync();
        Assert.Equal(250, fixture.Handler.RequestCount("/v1/entries/9"));
        Assert.Equal(1, fixture.Handler.RequestCount("/v1/entries/9300"));
        Assert.Equal(0, fixture.Handler.RequestCount("/v1/entries/9001"));
        Assert.Equal(50, (await account.Database.FetchMissingArticleIDsAsync(DateTime.MinValue)).Count);
        await account.RefreshAllAsync();
        Assert.Equal(300, fixture.Handler.RequestCount("/v1/entries/9"));
        Assert.Equal(1, fixture.Handler.RequestCount("/v1/entries/9300"));
        Assert.Empty(await account.Database.FetchMissingArticleIDsAsync(DateTime.MinValue));
    }

    [Fact]
    public async Task RoutineSyncReportsActualStatusChangesAndUsesClockSkew()
    {
        using var fixture = new MinifluxFixture();
        fixture.InitialResponses();
        var account = fixture.CreateAccount();
        await account.RefreshAllAsync();
        await account.SyncArticleStatusAsync();
        var since = new DateTime(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);
        account.Settings.LastArticleFetchStartTime = since;
        Assert.False(await account.SyncArticleStatusAsync());
        var expected = new DateTimeOffset(since.AddMinutes(-5)).ToUnixTimeSeconds();
        Assert.True(fixture.Handler.RequestCount("changed_after=" + expected) > 0);
        Assert.Equal(2, fixture.Handler.RequestCount("/v1/entries/ids"));
    }

    [Fact]
    public async Task ImportResetsTheArticleWindowWithoutDownloadingAllHistory()
    {
        using var fixture = new MinifluxFixture();
        fixture.InitialResponses();
        fixture.SetStatus("/v1/import", HttpStatusCode.NoContent, HttpMethod.Post);
        var account = fixture.CreateAccount();
        account.Settings.LastArticleFetchStartTime = DateTime.UtcNow.AddDays(-1);
        account.Settings.LastRefreshCompletedDate = DateTime.UtcNow.AddDays(-1);
        await account.ImportOpmlAsync(new("https://miniflux.test/import.opml", "<opml version=\"1.0\"><body /></opml>"u8.ToArray()));
        Assert.Equal(1, fixture.Handler.RequestCount("/v1/import", HttpMethod.Post));
        Assert.Equal(0, fixture.Handler.RequestCount("changed_after"));
        Assert.Equal(1, fixture.Handler.RequestCount("published_after"));
    }

    [Fact]
    public async Task ReauthorizationReplacesAuthenticationModeAndCleansThePreviousScope()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This regression exercises DPAPI.");
        using var fixture = new MinifluxFixture();
        var account = fixture.CreateAccount();
        account.StoreCredentials(new(CredentialsType.MinifluxAPIToken, "admin", "initial-token"));
        var oldServer = AccountCredentials.ServerFor(AccountType.Miniflux, account.Server);
        var basic = new Credentials(CredentialsType.MinifluxBasic, "admin", "password");
        await account.ReauthorizeAsync(new MinifluxAccountDelegate(account.Server, basic, fixture.Http), [basic]);
        Assert.Null(account.RetrieveCredentials(CredentialsType.MinifluxAPIToken));
        Assert.Equal(basic, account.RetrieveCredentials(CredentialsType.MinifluxBasic));
        var moved = new Credentials(CredentialsType.MinifluxAPIToken, "other", "replacement-token");
        await account.ReauthorizeAsync(new MinifluxAccountDelegate("https://miniflux.test/work", moved, fixture.Http), [moved]);
        Assert.Null(CredentialsManager.Retrieve(CredentialsType.MinifluxBasic, oldServer, "admin"));
        Assert.Null(CredentialsManager.Retrieve(CredentialsType.MinifluxAPIToken, oldServer, "admin"));
        Assert.Equal(moved, account.RetrieveCredentials(CredentialsType.MinifluxAPIToken));
        Assert.Equal("https://miniflux.test/work", account.Server);
    }

    [Fact]
    public async Task FactoryRestoresNativeMinifluxSubscriptionsStatusesAndPendingSends()
    {
        using var manager = new TestAccountManager();
        var account = manager.CreateAccount(accountDelegate: new MinifluxAccountDelegate("https://miniflux.test/work"));
        var folder = account.AddFolder("Native category");
        folder.ExternalID = "7";
        var feed = account.AddFeed("https://example.test/rss", "Saved subscription", folder, "101");
        feed.ExternalID = "101";
        account.SaveChanges();
        await account.Database.UpdateArticlesAsync([new Article(account.AccountID, "5001", "101", "5001", "Saved article",
            "<p>Saved body</p>", null, null, "https://example.test/article", null, null, null, DateTime.UtcNow, null, null, null,
            new("5001", true, true, DateTime.UtcNow))]);
        await account.SyncDatabase.InsertStatusesAsync([new("5001", SyncStatus.SyncKey.Starred, false, Selected: true)]);
        var reopened = manager.Reopen(account, AccountDelegateFactory.Resolve(AccountType.Miniflux, account.AccountID, server: account.Server));
        Assert.IsType<MinifluxAccountDelegate>(reopened.Delegate);
        Assert.Equal("7", Assert.Single(reopened.Folders).ExternalID);
        Assert.Equal("101", Assert.Single(reopened.FlattenedFeeds()).FeedID);
        var restored = Assert.Single(await reopened.Database.FetchArticlesAsync("101"));
        Assert.True(restored.Status.Read);
        Assert.True(restored.Status.Starred);
        Assert.Equal("5001", Assert.Single(await reopened.SyncDatabase.SelectForProcessingAsync()).ArticleID);
    }
}
