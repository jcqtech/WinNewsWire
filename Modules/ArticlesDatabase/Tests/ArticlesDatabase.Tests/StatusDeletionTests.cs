using WinNewsWire.Articles;
using WinNewsWire.Parsers;
using Xunit;

namespace WinNewsWire.ArticlesDatabase.Tests;

public sealed class StatusDeletionTests
{
    [Fact]
    public async Task ArticleSavedAfterItsStatusIsDeletedGetsNewStatus()
    {
        using var database = new ArticlesDatabaseStore(":memory:", "test");
        var item = new ParsedItem("5001", "5001", "feed1", "https://example.com/5001", null,
            "Article 5001", null, "<p>Test</p>", null, null, null, null, null, DateTime.UtcNow, null, null, null, null);
        await database.UpdateAsync([item], "feed1");
        var original = Assert.Single(await database.FetchArticlesAsync("feed1")).Status;
        Assert.Equal(new HashSet<string> { "5001" }, await database.FetchStatusArticleIDsAsync(ArticleStatus.Key.Read, false));
        await database.DeleteSynchronizedArticlesAsync(["5001"]);
        await database.DeleteStatusesAsync(["5001"]);
        Assert.Empty(await database.FetchStatusArticleIDsAsync(ArticleStatus.Key.Read, false));
        await database.UpdateAsync([item], "feed1");
        Assert.Equal(new HashSet<string> { "5001" }, await database.FetchStatusArticleIDsAsync(ArticleStatus.Key.Read, false));
        Assert.NotSame(original, Assert.Single(await database.FetchArticlesAsync("feed1")).Status);
    }
}
