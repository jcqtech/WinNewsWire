using System.Net;
using System.Text;
using WinNewsWire.Miniflux;
using WinNewsWire.Web;

namespace WinNewsWire.Account.Tests.Miniflux;

internal sealed class MinifluxFixture : IDisposable
{
    private readonly TestAccountManager _manager = new();
    public TestingHttpMessageHandler Handler { get; } = new();
    public HttpClient Http { get; }
    public MinifluxFixture() => Http = new(Handler, disposeHandler: false);
    public Account CreateAccount(HttpClient? http = null)
        => _manager.CreateAccount(accountDelegate: new MinifluxAccountDelegate("https://miniflux.test", http: http ?? Http));
    public void SetJson(string path, string json, HttpMethod? method = null)
        => Handler.SetResponse(new(Data: Encoding.UTF8.GetBytes(json)), path, method);
    public void SetStatus(string path, HttpStatusCode status, HttpMethod? method = null)
        => Handler.SetResponse(new(status), path, method);
    public void SetFixture(string path, string name)
        => Handler.SetResponse(new(Data: File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "JSON", name))), path);
    public void InitialResponses(bool oldVersion = false)
    {
        SetFixture("/v1/version", oldVersion ? "miniflux_version_old.json" : "miniflux_version.json");
        SetFixture("/v1/categories", "miniflux_categories_initial.json");
        SetFixture("/v1/feeds", "miniflux_feeds_initial.json");
        if (!oldVersion) SetFixture("/v1/entries/ids", "miniflux_entry_ids.json");
        SetFixture("/v1/entries?", "miniflux_entries_page1.json");
    }
    public void Dispose()
    {
        _manager.Dispose();
        Http.Dispose();
        Handler.Dispose();
    }
}
