using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinNewsWire.Parsers;

namespace WinNewsWire.Miniflux;

public sealed record MinifluxCategory(
    [property: JsonPropertyName("id"), JsonRequired] long CategoryID,
    string Title)
{
    [JsonPropertyName("title"), JsonRequired]
    public string Title { get; init; } = Title ?? throw new JsonException("Miniflux category title is missing.");
}

[JsonConverter(typeof(MinifluxFeedConverter))]
public sealed record MinifluxFeed(long FeedID, string FeedUrl, string? SiteUrl, string? Title, MinifluxCategory? Category);

public enum MinifluxEntryStatus { Read, Unread, Removed }

[JsonConverter(typeof(MinifluxEntryConverter))]
public sealed record MinifluxEntry(long EntryID, long FeedID, string? Title, string? Url, string? Author,
    string? ContentHtml, string? DatePublished, IReadOnlyList<MinifluxEnclosure>? Enclosures,
    MinifluxEntryStatus? Status, bool? Starred)
{
    public DateTime? ParsedDatePublished => DatePublished is { } date ? DateParser.Parse(date) : null;
    public IReadOnlyList<ParsedAttachment>? Attachments
    {
        get
        {
            var attachments = Enclosures?.Select(enclosure => enclosure.ParsedAttachment).OfType<ParsedAttachment>().ToArray();
            return attachments is { Length: > 0 } ? attachments : null;
        }
    }
    public string? ImageUrl => Enclosures?.FirstOrDefault(enclosure => enclosure.IsImage)?.Url;
}

[JsonConverter(typeof(MinifluxEnclosureConverter))]
public sealed record MinifluxEnclosure(string? Url, string? MimeType, long? Size)
{
    public bool IsImage => MimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true;
    public ParsedAttachment? ParsedAttachment => Url is { } url
        ? new(url, MimeType, null, Size is > 0 ? Size : null, null) : null;
}

public sealed record MinifluxEntriesResponse(
    [property: JsonPropertyName("total"), JsonRequired] int Total,
    IReadOnlyList<MinifluxEntry> Entries)
{
    [JsonPropertyName("entries"), JsonRequired]
    public IReadOnlyList<MinifluxEntry> Entries { get; init; } = Entries ?? throw new JsonException("Miniflux entries are missing.");
}

public sealed record MinifluxEntryIDsResponse(
    [property: JsonPropertyName("total"), JsonRequired] int Total,
    IReadOnlyList<long> EntryIDs)
{
    [JsonPropertyName("entry_ids"), JsonRequired]
    public IReadOnlyList<long> EntryIDs { get; init; } = EntryIDs ?? throw new JsonException("Miniflux entry IDs are missing.");
}

public sealed record MinifluxVersionResponse(string Version)
{
    [JsonPropertyName("version"), JsonRequired]
    public string Version { get; init; } = Version ?? throw new JsonException("Miniflux version is missing.");
}
public sealed record MinifluxUser([property: JsonPropertyName("username"), JsonRequired] string Username);
public sealed record MinifluxCreateFeedResponse([property: JsonPropertyName("feed_id"), JsonRequired] long FeedID);

internal static class MinifluxJson
{
    public static T Required<T>(JsonElement value, string name, JsonSerializerOptions options)
        => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property)
            ? property.Deserialize<T>(options) ?? throw new JsonException($"Miniflux {name} must not be null.")
            : throw new JsonException($"Miniflux {name} is missing.");

    public static T? Optional<T>(JsonElement value, string name, JsonSerializerOptions options)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new JsonException("Miniflux response must contain an object.");
        if (!value.TryGetProperty(name, out var property) || property.ValueKind == JsonValueKind.Null) return default;
        try { return property.Deserialize<T>(options); }
        catch (JsonException)
        {
            Trace.TraceWarning($"Miniflux ignored malformed optional field {name}.");
            return default;
        }
    }
}

internal sealed class MinifluxFeedConverter : JsonConverter<MinifluxFeed>
{
    public override bool HandleNull => true;
    public override MinifluxFeed Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var value = document.RootElement;
        return new(MinifluxJson.Required<long>(value, "id", options), MinifluxJson.Required<string>(value, "feed_url", options),
            MinifluxJson.Optional<string>(value, "site_url", options), MinifluxJson.Optional<string>(value, "title", options),
            MinifluxJson.Optional<MinifluxCategory>(value, "category", options));
    }
    public override void Write(Utf8JsonWriter writer, MinifluxFeed value, JsonSerializerOptions options)
        => throw new NotSupportedException("Miniflux feed responses are read-only.");
}

internal sealed class MinifluxEntryConverter : JsonConverter<MinifluxEntry>
{
    public override bool HandleNull => true;
    public override MinifluxEntry Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var value = document.RootElement;
        var status = MinifluxJson.Optional<string>(value, "status", options) switch
        {
            "read" => MinifluxEntryStatus.Read,
            "unread" => MinifluxEntryStatus.Unread,
            "removed" => MinifluxEntryStatus.Removed,
            _ => (MinifluxEntryStatus?)null
        };
        return new(MinifluxJson.Required<long>(value, "id", options), MinifluxJson.Required<long>(value, "feed_id", options),
            MinifluxJson.Optional<string>(value, "title", options), MinifluxJson.Optional<string>(value, "url", options),
            MinifluxJson.Optional<string>(value, "author", options), MinifluxJson.Optional<string>(value, "content", options),
            MinifluxJson.Optional<string>(value, "published_at", options),
            MinifluxJson.Optional<List<MinifluxEnclosure>>(value, "enclosures", options), status,
            MinifluxJson.Optional<bool?>(value, "starred", options));
    }
    public override void Write(Utf8JsonWriter writer, MinifluxEntry value, JsonSerializerOptions options)
        => throw new NotSupportedException("Miniflux entry responses are read-only.");
}

internal sealed class MinifluxEnclosureConverter : JsonConverter<MinifluxEnclosure>
{
    public override bool HandleNull => true;
    public override MinifluxEnclosure Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var value = document.RootElement;
        return new(MinifluxJson.Optional<string>(value, "url", options), MinifluxJson.Optional<string>(value, "mime_type", options),
            MinifluxJson.Optional<long?>(value, "size", options));
    }
    public override void Write(Utf8JsonWriter writer, MinifluxEnclosure value, JsonSerializerOptions options)
        => throw new NotSupportedException("Miniflux enclosure responses are read-only.");
}
