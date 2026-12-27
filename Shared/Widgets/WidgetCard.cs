using System.Globalization;
using System.Text.Json;
using WinNewsWire.Core;

namespace WinNewsWire.AppShared.Widgets;

public enum WidgetCardSize { Small, Medium, Large }

public sealed record WidgetCard(string Template, string Data, bool IsPlaceholder)
{
    private static readonly string Globe = Icon("Globe");
    private static readonly string Divider = Icon("Divider");
    private static readonly string Refresh = Icon("Refresh");
    private static readonly string[] Feeds = ["Unread", "Today", "Starred"];
    private static readonly Dictionary<string, string> Icons = Feeds.Append("Summary").ToDictionary(kind => kind, Icon);

    public static WidgetCard Create(string kind, WidgetCardSize size, WidgetSnapshot? snapshot,
        WidgetOptions? options = null, double textScale = 1, string? accountsDirectory = null)
    {
        options = kind == "Today" ? options ?? new() : new();
        string name = AppStrings.Get("Widget" + kind);
        string icon = Icons[kind];
        string url = FeedUrl(kind);
        if (snapshot is null)
            return new(EmptyTemplate, JsonSerializer.Serialize(new
            {
                name, icon, url = FeedUrl("Summary"), message = AppStrings.Get("WidgetOpenApp")
            }), true);

        if (kind == "Summary")
            return new(SummaryTemplate, JsonSerializer.Serialize(new
            {
                feeds = Feeds.Select(feed => new
                {
                    name = AppStrings.Get("Widget" + feed), icon = Icons[feed], url = FeedUrl(feed),
                    textSize = textScale >= 1.75 ? "small" : "default",
                    count = feed switch
                    {
                        "Unread" when snapshot.Display != UnreadCountDisplay.Count =>
                            snapshot.Display.TextFor(snapshot.Unread.Total) ?? "",
                        "Unread" => snapshot.Unread.Total.ToString("N0"),
                        "Today" => snapshot.Today.Total.ToString("N0"),
                        _ => snapshot.Starred.Total.ToString("N0")
                    }
                })
            }), false);

        var feed = kind switch
        {
            "Unread" => snapshot.Unread,
            "Today" => snapshot.SelectedFeed(options, accountsDirectory),
            "Starred" => snapshot.Starred,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var subscription = options.IsToday ? null : snapshot.Subscriptions.FirstOrDefault(source => source.Key == options.Source);
        string message = "";
        if (!options.IsToday)
        {
            name = subscription is null ? AppStrings.Get("Feed") : PlainText(subscription.Name);
            icon = feed?.Articles.FirstOrDefault()?.Icon is { Length: > 0 } png ? DataUri(png) : Globe;
            url = subscription is null ? FeedUrl("Summary") : "winnewswire://showfeed?account="
                + Uri.EscapeDataString(subscription.AccountID) + "&feed=" + Uri.EscapeDataString(subscription.FeedID);
        }
        if (feed is null)
        {
            message = AppStrings.Get("WidgetFeedUnavailable");
            feed = new(0, []);
        }
        else if (feed.Articles.Length == 0)
            message = AppStrings.Get(options.UnreadOnly ? "WidgetUnreadEmpty"
                : options.IsToday ? "Widget" + kind + "Empty" : "WidgetFeedEmpty");

        bool compact = size == WidgetCardSize.Small;
        int normalRows = size switch { WidgetCardSize.Large => WidgetSnapshot.MaxArticles, WidgetCardSize.Medium => 5, _ => 2 };
        int limit = Math.Max(1, (int)Math.Floor(normalRows / Math.Max(1, textScale)));
        string count = kind switch
        {
            _ when feed.Total == 0 => "",
            "Today" when options.UnreadOnly => snapshot.Display == UnreadCountDisplay.Count
                ? string.Format(CultureInfo.CurrentCulture, AppStrings.Get("StatusBarUnread"), feed.Total)
                : snapshot.Display.TextFor(feed.Total) ?? "",
            "Today" when feed.UnreadCount > 0 && snapshot.Display == UnreadCountDisplay.Count =>
                string.Format(CultureInfo.CurrentCulture, AppStrings.Get("WidgetTodayCount"), feed.Total, feed.UnreadCount),
            "Today" => feed.Total.ToString("N0"),
            _ when feed.Total <= limit => "",
            "Unread" => snapshot.Display.TextFor(feed.Total) ?? "",
            _ => feed.Total.ToString("N0")
        };
        var articles = feed.Articles.Take(limit).Select((article, index) => new
        {
            title = PlainText(article.Title),
            feed = PlainText(article.Feed),
            date = Timestamp(article.Date),
            icon = article.Icon is { Length: > 0 } png ? DataUri(png) : Globe,
            spacing = index == 0 ? "small" : size == WidgetCardSize.Small ? "medium" : "default",
            details = !compact,
            url = url + (subscription is null ? "?account=" + Uri.EscapeDataString(article.AccountID) : "")
                + "&id=" + Uri.EscapeDataString(article.ArticleID)
        });
        return new(ArticlesTemplate, JsonSerializer.Serialize(new
        {
            name, icon, count, url, articles, message, divider = Divider, refresh = Refresh,
            refreshLabel = AppStrings.Get("Refresh"),
            settings = kind == "Today" ? Settings(snapshot.Subscriptions, options) : null
        }), false);
    }

    private static object Settings(WidgetSubscription[] subscriptions, WidgetOptions options)
    {
        var duplicateNames = subscriptions.GroupBy(feed => feed.Name, StringComparer.CurrentCultureIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var choices = subscriptions.OrderBy(feed => feed.Name, LocalizedStandardComparer.Shared)
            .ThenBy(feed => feed.AccountName, LocalizedStandardComparer.Shared)
            .Select(feed => new
            {
                title = duplicateNames.Contains(feed.Name)
                    ? string.Format(CultureInfo.CurrentCulture, AppStrings.Get("WidgetFeedAccount"), feed.Name, feed.AccountName)
                    : feed.Name,
                value = feed.Key
            }).Prepend(new { title = AppStrings.Get("WidgetToday"), value = "today" });
        return new
        {
            choices, source = subscriptions.Any(feed => feed.Key == options.Source) ? options.Source : "today",
            unreadOnly = options.UnreadOnly ? "true" : "false", feedLabel = AppStrings.Get("Feed"),
            toggleLabel = AppStrings.Get("WidgetUnreadOnly"), save = AppStrings.Get("WidgetSave"), cancel = AppStrings.Get("Cancel")
        };
    }

    public static Uri? OpenTarget(string data)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<JsonElement>(data);
            if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("url", out var url)
                || url.ValueKind != JsonValueKind.String || !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri)
                || uri.Scheme != "winnewswire" || uri.Fragment.Length != 0) return null;
            return AppActivationRequest.FromUri(uri).Kind is AppActivationKind.ShowMainWindow or AppActivationKind.ShowToday
                or AppActivationKind.ShowUnread or AppActivationKind.ShowStarred or AppActivationKind.ShowFeed ? uri : null;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or FormatException) { return null; }
    }

    private static string FeedUrl(string kind) => kind == "Summary" ? "winnewswire://open" : "winnewswire://show" + kind.ToLowerInvariant();

    private static string Timestamp(DateTime date)
    {
        var local = date.ToLocalTime();
        return $"{local:MMM d, yyyy} {local:t}";
    }

    // TextBlock interprets Markdown. A publisher's headline must not introduce links over the article action.
    private static string PlainText(string text) => text.ReplaceLineEndings(" ").Replace("\\", "\\\\")
        .Replace("[", "\\[").Replace("*", "\\*").Replace("_", "\\_").Replace("`", "\\`").Replace("<", "\\<");

    private static string DataUri(byte[] data) => "data:image/png;base64," + Convert.ToBase64String(data);
    private static string Icon(string name)
    {
        using var stream = typeof(WidgetCard).Assembly.GetManifestResourceStream(typeof(WidgetCard), $"Icons.{name}.png")
            ?? throw new InvalidOperationException($"The {name} widget icon is missing.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return DataUri(bytes.ToArray());
    }

    private const string ArticlesTemplate = """
        {
          "type": "AdaptiveCard", "version": "1.5", "header": "WinNewsWire",
          "body": [
            {
              "type": "Container", "$when": "${!$host.isSettingsPayload}", "spacing": "none", "items": [
                { "type": "Container", "minHeight": "4px", "spacing": "none", "items": [] },
                {
                  "type": "ColumnSet", "minHeight": "22px", "spacing": "none", "columns": [
                    {
                      "type": "Column", "width": "stretch", "verticalContentAlignment": "center",
                      "selectAction": { "type": "Action.Execute", "verb": "open", "data": { "url": "${url}" }, "title": "${name}" },
                      "items": [
                        { "type": "ColumnSet", "columns": [
                          { "type": "Column", "width": "auto", "verticalContentAlignment": "center", "items": [
                            { "type": "Image", "url": "${icon}", "width": "16px", "height": "16px", "altText": "" }
                          ] },
                          { "type": "Column", "width": "stretch", "spacing": "small", "items": [
                            { "type": "TextBlock", "text": "${name}", "weight": "bolder", "maxLines": 1 }
                          ] },
                          { "type": "Column", "width": "auto", "verticalContentAlignment": "center", "items": [
                            { "type": "TextBlock", "text": "${count}", "size": "small", "weight": "bolder", "isSubtle": true }
                          ] }
                        ] }
                      ]
                    },
                    {
                      "type": "Column", "width": "24px", "spacing": "small", "verticalContentAlignment": "center",
                      "selectAction": { "type": "Action.Execute", "verb": "refresh", "title": "${refreshLabel}", "tooltip": "${refreshLabel}" },
                      "items": [
                        { "type": "Image", "url": "${refresh}", "altText": "${refreshLabel}", "width": "17px", "height": "17px", "horizontalAlignment": "center" }
                      ]
                    }
                  ]
                },
                { "type": "Image", "size": "stretch", "height": "1px", "url": "${divider}", "altText": "", "spacing": "none" },
                {
                  "$data": "${articles}", "type": "ColumnSet", "spacing": "${spacing}",
                  "selectAction": { "type": "Action.Execute", "verb": "open", "data": { "url": "${url}" }, "title": "${title}", "tooltip": "${title} · ${date}" },
                  "columns": [
                    { "type": "Column", "width": "auto", "items": [
                      { "type": "Image", "url": "${icon}", "width": "16px", "height": "16px", "altText": "" }
                    ] },
                    { "type": "Column", "width": "stretch", "spacing": "small", "items": [
                      { "type": "TextBlock", "text": "${title}", "weight": "bolder", "wrap": false, "maxLines": 1 },
                      { "type": "ColumnSet", "$when": "${details}", "spacing": "none", "columns": [
                        { "type": "Column", "width": "stretch", "items": [
                          { "type": "TextBlock", "text": "${feed}", "size": "small", "isSubtle": true, "wrap": false, "maxLines": 1 }
                        ] },
                        { "type": "Column", "width": "auto", "items": [
                          { "type": "TextBlock", "text": "${date}", "size": "small", "isSubtle": true, "horizontalAlignment": "right" }
                        ] }
                      ] }
                    ] }
                  ]
                },
                { "type": "TextBlock", "$when": "${message != ''}", "text": "${message}", "wrap": true, "horizontalAlignment": "center", "size": "small", "isSubtle": true }
              ]
            },
            {
              "type": "Container", "$when": "${$host.isSettingsPayload}", "items": [
                { "type": "Input.ChoiceSet", "id": "source", "style": "compact", "label": "${settings.feedLabel}",
                  "value": "${settings.source}", "choices": [ { "$data": "${settings.choices}", "title": "${title}", "value": "${value}" } ] },
                { "type": "Input.Toggle", "id": "unreadOnly", "title": "${settings.toggleLabel}", "value": "${settings.unreadOnly}" },
                { "type": "ActionSet", "actions": [
                  { "type": "Action.Execute", "title": "${settings.save}", "verb": "save", "style": "positive" },
                  { "type": "Action.Execute", "title": "${settings.cancel}", "verb": "exitCustomization", "associatedInputs": "none" }
                ] }
              ]
            }
          ]
        }
        """;

    private const string SummaryTemplate = """
        {
          "type": "AdaptiveCard", "version": "1.5", "header": "WinNewsWire",
          "verticalContentAlignment": "center",
          "body": [
            {
              "$data": "${feeds}", "type": "ColumnSet", "spacing": "small",
              "selectAction": { "type": "Action.Execute", "verb": "open", "data": { "url": "${url}" }, "title": "${name}" },
              "columns": [
                { "type": "Column", "width": "auto", "verticalContentAlignment": "center", "items": [
                  { "type": "Image", "url": "${icon}", "width": "14px", "height": "14px", "altText": "" }
                ] },
                { "type": "Column", "width": "stretch", "items": [
                  { "type": "TextBlock", "text": "${name}", "size": "${textSize}", "maxLines": 1 }
                ] },
                { "type": "Column", "width": "auto", "items": [
                  { "type": "TextBlock", "text": "${count}", "size": "${textSize}", "weight": "bolder", "horizontalAlignment": "right" }
                ] }
              ]
            }
          ]
        }
        """;

    private const string EmptyTemplate = """
        {
          "type": "AdaptiveCard", "version": "1.5", "header": "WinNewsWire",
          "verticalContentAlignment": "center",
          "selectAction": { "type": "Action.Execute", "verb": "open", "data": { "url": "${url}" }, "title": "${name}" },
          "body": [
            { "type": "Image", "url": "${icon}", "width": "30px", "height": "30px", "horizontalAlignment": "center", "altText": "" },
            { "type": "TextBlock", "text": "${name}", "weight": "bolder", "horizontalAlignment": "center", "spacing": "small" },
            { "type": "TextBlock", "text": "${message}", "size": "small", "isSubtle": true, "horizontalAlignment": "center", "spacing": "small", "wrap": true }
          ]
        }
        """;
}
