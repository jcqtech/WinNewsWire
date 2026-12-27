using WinNewsWire.Articles;
using WinNewsWire.Parsers;

namespace WinNewsWire.Account;

public sealed partial class Account
{
    internal void CreateMissingFeedSettings(IEnumerable<(string Url, FeedSettingsDatabase.Row Settings)> rows)
    {
        var missing = rows.DistinctBy(row => row.Url, StringComparer.Ordinal)
            .Where(row => !_feedSettingsByUrl.ContainsKey(row.Url)).ToArray();
        if (missing.Length == 0) return;
        FeedSettingsDatabase.InsertRows(missing);
        foreach (var (url, row) in missing)
            _feedSettingsByUrl[url] = new FeedSettings(url, row, FeedSettingsDatabase);
    }

    internal void ClearFeedSettings(Feed feed) => ClearFeedSettings([feed]);

    internal void ClearFeedSettings(IEnumerable<Feed> feeds)
    {
        var urls = feeds.Select(feed => feed.Url).Distinct(StringComparer.Ordinal).ToArray();
        if (urls.Length == 0) return;
        FeedSettingsDatabase.DeleteSettings(urls);
        foreach (var url in urls) _feedSettingsByUrl.Remove(url);
    }

    internal static void UpdateFeedMetadata(Feed feed, ParsedFeed parsed)
    {
        if (!string.IsNullOrEmpty(parsed.Title)) feed.Name = parsed.Title;
        if (feed.HomePageUrl is null) feed.HomePageUrl = parsed.HomePageUrl;
        if (!string.IsNullOrEmpty(parsed.IconUrl)) feed.IconUrl = parsed.IconUrl;
        if (!string.IsNullOrEmpty(parsed.FaviconUrl)) feed.FaviconUrl = parsed.FaviconUrl;
        if (parsed.Authors is { } authors)
            feed.Authors = authors.Select(author => Author.Create(null, author.Name, author.Url, author.AvatarUrl, author.EmailAddress)).OfType<Author>().ToHashSet();
        feed.OnDisplayNameChanged();
    }
}
