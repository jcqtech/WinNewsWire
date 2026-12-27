using System.Text.Json;
using System.Text.Json.Serialization;
using WinNewsWire.Core;

namespace WinNewsWire.AppShared.Widgets;

public sealed record WidgetSubscription(string AccountID, string FeedID, string Name, string AccountName)
{
    // The dropdown value is stable across renames/reordering and doesn't expose a subscription URL.
    [JsonIgnore]
    public string Key { get; } = JsonSerializer.Serialize(new[] { AccountID, FeedID }).Sha256Hex();
}

public sealed record WidgetOptions(string Source = "today", bool UnreadOnly = false)
{
    [JsonIgnore]
    public bool IsToday => Source == "today";

    public static WidgetOptions FromState(string? state)
    {
        if (string.IsNullOrEmpty(state)) return new();
        try
        {
            var saved = JsonSerializer.Deserialize<WidgetOptions>(state);
            if (saved is { Source: "today" } || saved is { Source.Length: 64 } && saved.Source.All(Uri.IsHexDigit))
                return saved;
        }
        catch (JsonException) { }
        return new();
    }

    public static WidgetOptions? FromInputs(string data, IEnumerable<WidgetSubscription> subscriptions)
    {
        try
        {
            var fields = JsonSerializer.Deserialize<JsonElement>(data);
            if (fields.ValueKind != JsonValueKind.Object
                || !fields.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.String
                || !fields.TryGetProperty("unreadOnly", out var unread)) return null;
            var key = source.GetString();
            if (key is null || key != "today" && !subscriptions.Any(feed => feed.Key == key)) return null;
            return bool.TryParse(unread.ToString(), out var flag) ? new(key, flag) : null;
        }
        catch (JsonException) { return null; }
    }
}
