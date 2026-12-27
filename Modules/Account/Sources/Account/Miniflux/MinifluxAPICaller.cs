using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WinNewsWire.Account;
using WinNewsWire.Secrets;

namespace WinNewsWire.Miniflux;

public sealed class MinifluxAPICaller : IDisposable
{
    public const int EntriesPageSize = 500;
    public const int EntryIDsPageSize = 10000;
    public const int StatusChunkSize = 1000;
    private static readonly MinifluxVersion MinimumVersion = new(2, 0, 49);
    private static readonly MinifluxVersion BatchVersion = new(2, 3, 2);
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly object _gate = new();
    private CancellationTokenSource _network = new();
    private bool _suspended, _disposed;
    private readonly Uri? _endpoint;

    public Credentials? Credentials { get; set; }
    public AccountSettings? AccountSettings { get; set; }
    public Uri? Endpoint => AccountSettings?.EndpointUrl ?? _endpoint;
    public string? Server => Endpoint is { } endpoint ? Miniflux.CredentialServer(endpoint) : null;
    public bool SupportsBatchUpdates => MinifluxVersion.Parse(AccountSettings?.DetectedServerVersion)?.CompareTo(BatchVersion) >= 0;

    public MinifluxAPICaller(string? endpoint = null, Credentials? credentials = null, HttpClient? http = null)
    {
        if (endpoint is not null)
            _endpoint = Miniflux.NormalizedEndpointUrl(endpoint) ?? throw new ArgumentException("Enter a valid Miniflux HTTP or HTTPS server URL.", nameof(endpoint));
        Credentials = credentials;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
    }

    public void Suspend()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _suspended = true;
            _network.Cancel();
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_suspended) return;
            _network.Dispose();
            _network = new();
            _suspended = false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _network.Cancel();
            _network.Dispose();
            Credentials = null;
            AccountSettings = null;
            if (_ownsHttp) _http.Dispose();
        }
    }

    public async Task<Credentials?> ValidateCredentialsAsync(CancellationToken ct = default)
    {
        var credentials = Credentials ?? throw new CredentialsException("Enter your Miniflux credentials.");
        MinifluxUser user;
        try { user = await GetAsync<MinifluxUser>("me", ct: ct); }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Unauthorized) { return null; }
        if (string.IsNullOrWhiteSpace(user.Username)) throw new InvalidDataException("Miniflux returned no username.");
        MinifluxVersionResponse version;
        try { version = await GetAsync<MinifluxVersionResponse>("version", ct: ct); }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("Miniflux 2.0.49 or later is required.", error);
        }
        if (MinifluxVersion.Parse(version.Version) is { } parsed && parsed.CompareTo(MinimumVersion) < 0)
            throw new InvalidOperationException($"Miniflux 2.0.49 or later is required. This server is running {version.Version}.");
        return Credentials = credentials.Username.Length == 0 ? credentials with { Username = user.Username } : credentials;
    }

    public async Task DetectServerVersionAsync(CancellationToken ct = default)
    {
        try
        {
            var version = await GetAsync<MinifluxVersionResponse>("version", ct: ct);
            if (AccountSettings is { } settings) settings.DetectedServerVersion = version.Version;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException)
        {
            Trace.TraceWarning($"Miniflux version detection failed; retaining the previous server version: {error.Message}");
        }
    }

    public Task<IReadOnlyList<MinifluxCategory>> RetrieveCategoriesAsync(CancellationToken ct = default)
        => GetAsync<IReadOnlyList<MinifluxCategory>>("categories", ct: ct);
    public Task<MinifluxCategory> CreateCategoryAsync(string title, CancellationToken ct = default)
        => SendJsonAsync<MinifluxCategory>(HttpMethod.Post, "categories", new { title }, ct);
    public Task RenameCategoryAsync(long id, string title, CancellationToken ct = default)
        => SendAsync(HttpMethod.Put, $"categories/{ID(id)}", JsonContent.Create(new { title }), ct);
    public Task DeleteCategoryAsync(long id, CancellationToken ct = default)
        => SendAsync(HttpMethod.Delete, $"categories/{ID(id)}", null, ct);
    public Task<IReadOnlyList<MinifluxFeed>> RetrieveFeedsAsync(CancellationToken ct = default)
        => GetAsync<IReadOnlyList<MinifluxFeed>>("feeds", ct: ct);
    public Task<MinifluxFeed> RetrieveFeedAsync(long id, CancellationToken ct = default)
        => GetAsync<MinifluxFeed>($"feeds/{ID(id)}", ct: ct);
    public async Task<long> CreateFeedAsync(string url, long categoryID, CancellationToken ct = default)
        => (await SendJsonAsync<MinifluxCreateFeedResponse>(HttpMethod.Post, "feeds", new { feed_url = url, category_id = categoryID }, ct)).FeedID;
    public Task RenameFeedAsync(long id, string title, CancellationToken ct = default)
        => SendAsync(HttpMethod.Put, $"feeds/{ID(id)}", JsonContent.Create(new { title }), ct);
    public Task MoveFeedAsync(long id, long categoryID, CancellationToken ct = default)
        => SendAsync(HttpMethod.Put, $"feeds/{ID(id)}", JsonContent.Create(new { category_id = categoryID }), ct);
    public Task DeleteFeedAsync(long id, CancellationToken ct = default)
        => SendAsync(HttpMethod.Delete, $"feeds/{ID(id)}", null, ct);

    public Task<MinifluxEntriesResponse> RetrieveEntriesAsync(int offset, DateTime? changedAfter = null,
        DateTime? publishedAfter = null, CancellationToken ct = default)
    {
        var query = EntriesQuery(offset);
        if (changedAfter is { } changed) query += "&changed_after=" + UnixTime(changed);
        if (publishedAfter is { } published) query += "&published_after=" + UnixTime(published);
        return GetAsync<MinifluxEntriesResponse>("entries", query, ct);
    }

    public Task<MinifluxEntriesResponse> RetrieveFeedEntriesAsync(long id, int offset, CancellationToken ct = default)
        => GetAsync<MinifluxEntriesResponse>($"feeds/{ID(id)}/entries", EntriesQuery(offset), ct);

    public async Task<MinifluxEntry?> RetrieveEntryAsync(long id, CancellationToken ct = default)
    {
        try { return await GetAsync<MinifluxEntry>($"entries/{ID(id)}", ct: ct); }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound) { return null; }
    }

    public Task<HashSet<long>> RetrieveUnreadEntryIDsAsync(CancellationToken ct = default) => RetrieveEntryIDsAsync("status=unread", ct);
    public Task<HashSet<long>> RetrieveStarredEntryIDsAsync(CancellationToken ct = default) => RetrieveEntryIDsAsync("starred=true", ct);

    private async Task<HashSet<long>> RetrieveEntryIDsAsync(string filter, CancellationToken ct)
    {
        if (!SupportsBatchUpdates)
        {
            var ids = new HashSet<long>();
            long after = 0;
            while (true)
            {
                var response = await GetAsync<MinifluxEntriesResponse>("entries",
                    $"{filter}&order=id&direction=asc&limit={EntriesPageSize}&after_entry_id={ID(after)}", ct);
                if (response.Entries.Count == 0) return ids;
                var last = response.Entries.Max(entry => entry.EntryID);
                if (last <= after) throw new InvalidDataException("Miniflux entry paging did not advance.");
                ids.UnionWith(response.Entries.Select(entry => entry.EntryID));
                if (response.Entries.Count >= response.Total) return ids;
                after = last;
            }
        }
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var ids = new HashSet<long>();
            int offset = 0;
            int? total = null;
            while (true)
            {
                var response = await GetAsync<MinifluxEntryIDsResponse>("entries/ids",
                    $"{filter}&limit={EntryIDsPageSize}&offset={offset.ToString(CultureInfo.InvariantCulture)}", ct);
                if (total is not null && total != response.Total) break;
                total = response.Total;
                ids.UnionWith(response.EntryIDs);
                offset += response.EntryIDs.Count;
                if (response.EntryIDs.Count == 0 || offset >= response.Total) return ids;
            }
        }
        throw new InvalidOperationException("Miniflux entries kept changing during sync. Try refreshing again.");
    }

    public Task UpdateReadAsync(IReadOnlyList<long> ids, bool read, CancellationToken ct = default)
        => ids.Count == 0 ? Task.CompletedTask
            : SendAsync(HttpMethod.Put, "entries", JsonContent.Create(new { entry_ids = ids, status = read ? "read" : "unread" }), ct);

    public async Task UpdateStarredAsync(IReadOnlyList<long> ids, bool starred, CancellationToken ct = default)
    {
        if (ids.Count == 0) return;
        if (SupportsBatchUpdates)
        {
            await SendAsync(HttpMethod.Put, "entries", JsonContent.Create(new { entry_ids = ids, starred }), ct);
            return;
        }
        // Older servers only offer a non-atomic toggle. Never guess an unknown state.
        foreach (var id in ids)
        {
            var entry = await RetrieveEntryAsync(id, ct);
            if (entry?.Starred is { } current && current != starred)
                await SendAsync(HttpMethod.Put, $"entries/{ID(id)}/bookmark", null, ct);
        }
    }

    public Task ImportOpmlAsync(byte[] data, CancellationToken ct = default)
    {
        var body = new ByteArrayContent(data);
        body.Headers.ContentType = new("text/xml") { CharSet = "utf-8" };
        return SendAsync(HttpMethod.Post, "import", body, ct);
    }

    private static string ID(long id) => id.ToString(CultureInfo.InvariantCulture);
    private static string UnixTime(DateTime date) => new DateTimeOffset(date.ToUniversalTime()).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
    private static string EntriesQuery(int offset) => $"order=id&direction=asc&limit={EntriesPageSize}&offset={offset.ToString(CultureInfo.InvariantCulture)}";
    private Task<T> GetAsync<T>(string path, string? query = null, CancellationToken ct = default)
        => SendCoreAsync(HttpMethod.Get, path + (query is null ? "" : "?" + query), null,
            async response => await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct)
                ?? throw new InvalidDataException("Miniflux returned no response data."), ct);
    private Task<T> SendJsonAsync<T>(HttpMethod method, string path, object body, CancellationToken ct)
        => SendCoreAsync(method, path, JsonContent.Create(body),
            async response => await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct)
                ?? throw new InvalidDataException("Miniflux returned no response data."), ct);
    private Task SendAsync(HttpMethod method, string path, HttpContent? body, CancellationToken ct)
        => SendCoreAsync(method, path, body, _ => Task.FromResult(true), ct);

    private async Task<T> SendCoreAsync<T>(HttpMethod method, string path, HttpContent? body,
        Func<HttpResponseMessage, Task<T>> read, CancellationToken ct)
    {
        using var content = body;
        CancellationTokenSource cancellation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_suspended) throw new InvalidOperationException("Miniflux network activity is suspended.");
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, _network.Token);
        }
        using (cancellation)
        {
            var endpoint = Endpoint ?? throw new CredentialsException("Enter the Miniflux server URL.");
            using var request = new HttpRequestMessage(method, new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/v1/" + path)) { Content = content };
            request.Headers.UserAgent.ParseAdd("WinNewsWire/1.0");
            if (Credentials is { } credentials)
            {
                if (credentials.Type == CredentialsType.MinifluxAPIToken)
                    request.Headers.Add("X-Auth-Token", credentials.Secret);
                else if (credentials.Type == CredentialsType.MinifluxBasic)
                    request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.Username}:{credentials.Secret}")));
                else throw new CredentialsException("Miniflux requires an API token or username and password.");
            }
            using var response = await _http.SendAsync(request, cancellation.Token);
            if (!response.IsSuccessStatusCode)
            {
                var message = $"Miniflux returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";
                if (path == "feeds" && method == HttpMethod.Post)
                {
                    var text = await response.Content.ReadAsStringAsync(cancellation.Token);
                    try
                    {
                        using var json = JsonDocument.Parse(text);
                        if (json.RootElement.TryGetProperty("error_message", out var error) && error.ValueKind == JsonValueKind.String)
                            message = error.GetString() ?? message;
                    }
                    catch (JsonException) { Trace.TraceWarning("Miniflux returned a non-JSON subscription error."); }
                }
                throw new HttpRequestException(message, null, response.StatusCode);
            }
            return await read(response);
        }
    }
}
