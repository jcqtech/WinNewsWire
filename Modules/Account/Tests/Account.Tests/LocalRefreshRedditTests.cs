using System.Net;
using WinNewsWire.ActivityLog;
using Xunit;
using ActivityLogger = WinNewsWire.ActivityLog.ActivityLog;

namespace WinNewsWire.Account.Tests;

public sealed class LocalRefreshRedditTests
{
    [Theory]
    [InlineData("https://www.reddit.com/r/swift/.rss", true)]
    [InlineData("https://old.reddit.com/r/swift/.rss", true)]
    [InlineData("https://np.reddit.com/r/swift/.rss", true)]
    [InlineData("https://reddit.com/r/swift/.rss", true)]
    [InlineData("https://notreddit.com/feed", false)]
    [InlineData("https://reddit.com.evil.example/feed", false)]
    [InlineData("https://example.com/r/reddit.com", false)]
    public async Task RefreshSkipsRedditButNotLookalikesAndRetainsTheSubscription(string url, bool skipped)
    {
        using var manager = new TestAccountManager();
        var account = manager.CreateAccount();
        var feed = account.AddFeed(url, "Saved subscription");
        using var handler = new FeedHandler();
        using var http = new HttpClient(handler);
        using var refresher = new LocalAccountRefresher(account, http);
        await refresher.RefreshAllAsync(null, CancellationToken.None);
        Assert.Same(feed, Assert.Single(account.FlattenedFeeds()));
        Assert.Equal(skipped ? 0 : 1, handler.Requests);
        var activity = Assert.Single(ActivityLogger.Shared.CompletedActivities, item => item.Owner.Equals(account.ActivityOwner)
            && item.Kind.Identifier == "refreshFeedContent");
        if (skipped)
        {
            Assert.Contains("Reddit no longer offers RSS feeds", activity.CompletionMessage);
            Assert.Null(feed.LastCheckDate);
        }
        else
        {
            Assert.NotNull(feed.LastCheckDate);
            Assert.Single(await account.Database.FetchArticlesAsync(feed.FeedID));
        }
    }

    private sealed class FeedHandler : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent("<rss version=\"2.0\"><channel><title>Feed</title><link>https://example.test/</link>"
                    + "<item><guid isPermaLink=\"false\">one</guid><title>Article</title><link>https://example.test/article</link>"
                    + "<description>Article body</description></item></channel>")
            });
        }
    }
}
