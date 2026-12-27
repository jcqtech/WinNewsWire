#if PARITY_PROBE
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using WinNewsWire.Account;
using WinNewsWire.AppShared;
using WinNewsWire.AppShared.ArticleThemes;
using WinNewsWire.Articles;
using WinNewsWire.Core;
using WinNewsWire.Dialogs.AccountSheets;
using WinNewsWire.Helpers;
using WinNewsWire.Miniflux;
using WinNewsWire.Secrets;

namespace WinNewsWire.Diagnostics;

internal static partial class ParityProbe
{
    private sealed record MinifluxRestartState(string AccountID, string FeedID, string Endpoint, bool Read, bool Starred);

    private static ContentDialog? UpstreamDialog(MainWindow window)
        => VisualTreeHelper.GetOpenPopupsForXamlRoot(window.ProbeContent.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>().FirstOrDefault();

    private static T MinifluxControl<T>(ContentDialog dialog, string name) where T : FrameworkElement
        => Descendants(dialog).OfType<T>().Single(control => AutomationProperties.GetName(control) == name);

    private static async Task<object?> RunUpstreamCheckAsync(MainWindow window, string name, Func<Task<object?>> work)
    {
        try { return await work(); }
        catch
        {
            try
            {
                var dialog = UpstreamDialog(window);
                File.WriteAllText(Path.Combine(OutputDirectory, name + "-failure-ui.json"), JsonSerializer.Serialize(new
                {
                    Dialog = dialog?.Title, dialog?.IsLoaded,
                    Labels = dialog is null ? [] : Descendants(dialog).OfType<TextBlock>().Select(text => text.Text).ToArray(),
                    Fields = dialog is null ? [] : Descendants(dialog).OfType<TextBox>().Select(field => new
                        { Name = AutomationProperties.GetName(field), field.Text, field.IsLoaded }).ToArray(),
                    PasswordLengths = dialog is null ? [] : Descendants(dialog).OfType<PasswordBox>().Select(field => field.Password.Length).ToArray(),
                    Buttons = dialog is null ? [] : Descendants(dialog).OfType<Button>().Select(button => new
                        { button.Name, button.IsEnabled, button.IsLoaded }).ToArray(),
                    window.ProbeContent.ViewModel.StatusMessage
                }, new JsonSerializerOptions { WriteIndented = true }));
                await SaveUpstreamDocumentAsync(window.ProbeContent, name + "-failure-document.json");
                await SaveWindowScreenshotAsync(window, name + "-failure");
            }
            catch (Exception captureError) { App.LogException("Capture upstream probe failure", captureError); }
            UpstreamDialog(window)?.Hide();
            await WaitForRenderedFramesAsync();
            throw;
        }
    }

    private static async Task SaveUpstreamDocumentAsync(MainContent content, string name)
    {
        File.WriteAllText(Path.Combine(OutputDirectory, name), await content.ProbeWebView.ExecuteScriptAsync("""
            ({html:document.documentElement.outerHTML, errors:window.__upstreamErrors,
              fonts:Array.from(document.querySelectorAll('.articleBody,.nnw-enclosure-caption,.articleTitle h1,header td'))
                .map(element=>({class:element.className,font:getComputedStyle(element).fontSize,inline:element.style.fontSize}))})
            """));
    }

    private static async Task<ContentDialog> ReadyUpstreamDialogAsync(MainWindow window, string title)
    {
        await WaitFor(() => Task.FromResult(UpstreamDialog(window) is { IsLoaded: true } dialog && dialog.Title as string == title
            && Descendants(dialog).OfType<Button>().Any(button => button.Name == "PrimaryButton" && button.IsLoaded && button.IsEnabled)),
            title + " dialog controls");
        await WaitForRenderedFramesAsync();
        return UpstreamDialog(window)!;
    }

    private static async Task<object?> CheckMinifluxApplicationAsync(MainWindow window)
    {
        using var state = new MinifluxServerState();
        await using var server = new FixtureServer(respond: state.Respond);
        state.Url = server.Url;
        var content = window.ProbeContent;
        var model = content.ViewModel;
        int originalAccounts = AccountManager.Shared.Accounts.Count;
        var adding = AccountTypePickerDialog.ShowAsync(content.XamlRoot);
        var picker = await ReadyUpstreamDialogAsync(window, "Add Account");
        var list = Descendants(picker).OfType<ListView>().Single();
        list.SelectedItem = list.Items.OfType<ListViewItem>().Single(item =>
            item.Tag is AccountTypePickerDialog.AccountOption { Type: AccountType.Miniflux });
        InvokeDialogButton(picker, "PrimaryButton");
        var dialog = await ReadyUpstreamDialogAsync(window, "Miniflux");
        var mode = MinifluxControl<ComboBox>(dialog, "Miniflux Authentication Mode");
        Require(mode.SelectedIndex == 0 && (mode.SelectedItem as ComboBoxItem)?.Content as string == "Password",
            "The new Miniflux sheet did not default to password authentication.");
        MinifluxControl<TextBox>(dialog, "Miniflux Server URL").Text = server.Url + "/v1/";
        MinifluxControl<TextBox>(dialog, "Miniflux Username").Text = "fixture";
        MinifluxControl<PasswordBox>(dialog, "Miniflux Secret").Password = "wrong-password";
        InvokeDialogButton(dialog, "PrimaryButton");
        await WaitFor(() => Task.FromResult(adding.IsCompleted || UpstreamDialog(window) is { IsLoaded: true } errorDialog
            && Descendants(errorDialog).OfType<TextBlock>().Any(text => text.Text.Contains("Could not sign in", StringComparison.Ordinal))),
            "Rejected Miniflux credentials");
        Require(!adding.IsCompleted, "Rejected credentials ended the account picker instead of keeping the form open: " + adding.Status);
        Require(AccountManager.Shared.Accounts.Count == originalAccounts, "Rejected credentials created an account.");
        dialog = await ReadyUpstreamDialogAsync(window, "Miniflux");
        MinifluxControl<PasswordBox>(dialog, "Miniflux Secret").Password = "probe-password";
        InvokeDialogButton(dialog, "PrimaryButton");
        var account = await adding.WaitAsync(TimeSpan.FromSeconds(30))
            ?? throw new InvalidOperationException("The Miniflux sheet returned no account.");
        Require(account.Delegate is MinifluxAccountDelegate && account.Type == AccountType.Miniflux && account.CredentialUsername == "fixture",
            "The picker did not create a native Miniflux account.");
        await WaitFor(() => Task.FromResult(account.Settings.LastRefreshCompletedDate is not null && account.FlattenedFeeds().Any()),
            "Automatic Miniflux refresh after setup");
        Require(account.Folders.Count == 2 && !account.TopLevelFeeds.Any(), "Miniflux categories were not placed in the sidebar.");
        var feed = account.FlattenedFeeds().Single();
        Require(feed.ExternalID == "101", "The Miniflux server feed ID was not preserved.");
        await SelectUpstreamFeedAsync(window, account, feed);
        var article = model.ArticleItems.Single(item => item.Id == "5001");
        model.SelectedArticle = article;
        await WaitFor(async () => content.ProbeArticleReady && await ScriptBool(content,
            "document.getElementById('miniflux-native-body') !== null"), "Miniflux article in WebView2");
        await model.MarkArticlesAsync([article], ArticleStatus.Key.Read, true);
        await model.MarkArticlesAsync([article], ArticleStatus.Key.Starred, true);
        await account.SendArticleStatusAsync();
        Require(state.Read && state.Starred, "Native article actions were not sent to Miniflux.");
        state.Read = false;
        state.Starred = false;
        await account.RefreshArticleStatusAsync();
        var stored = (await account.Database.FetchArticlesAsync(feed.FeedID)).Single(item => item.ArticleID == "5001");
        Require(!stored.Status.Read && !stored.Status.Starred, "Another device's statuses were not pulled into the live account.");

        var folder = await account.CreateFolderAsync("Native folder");
        await account.MoveFeedAsync(feed, account.Folders.Single(item => item.Feeds.Contains(feed)), folder);
        await account.RenameFolderAsync(folder, "Renamed category");
        await account.RenameFeedAsync(feed, "Renamed subscription");
        await account.RefreshAllAsync();
        Require(folder.Feeds.Single().Name == "Renamed subscription" && folder.Name == "Renamed category",
            "Remote folder/feed mutations did not survive refresh.");
        int feedDeletes = state.Requests.Count(request => request.StartsWith("DELETE /v1/feeds/", StringComparison.Ordinal));
        await account.RemoveFolderAsync(folder);
        Require(!account.FlattenedFeeds().Any()
            && state.Requests.Count(request => request.StartsWith("DELETE /v1/feeds/", StringComparison.Ordinal)) == feedDeletes,
            "Removing a category issued redundant feed deletes or left subscribed feeds behind.");
        await account.RestoreFolderAsync(folder);
        await account.Delegate.WaitForPendingWorkAsync();
        feed = folder.Feeds.Single();
        Require(feed.ExternalID != "101" && account.Folders.Contains(folder) && !account.TopLevelFeeds.Any(),
            "Undo did not recreate the category before restoring its feed.");
        await account.ImportOpmlAsync(new(server.Url + "/import.opml",
            "<opml version=\"1.0\"><body /></opml>"u8.ToArray()));
        Require(state.Requests.Contains("POST /v1/import"), "Miniflux OPML import did not use its native endpoint.");

        var oldScope = "Miniflux:" + WinNewsWire.Miniflux.Miniflux.CredentialServer(new Uri(account.Server!));
        var previousRefresh = account.Settings.LastRefreshCompletedDate;
        var reconnecting = AccountTypePickerDialog.ReauthorizeAsync(content.XamlRoot, account);
        dialog = await ReadyUpstreamDialogAsync(window, "Reconnect Miniflux");
        mode = MinifluxControl<ComboBox>(dialog, "Miniflux Authentication Mode");
        mode.SelectedIndex = 1;
        Require(MinifluxControl<TextBox>(dialog, "Miniflux Username").Visibility == Visibility.Collapsed,
            "Token mode still required a username.");
        MinifluxControl<TextBox>(dialog, "Miniflux Server URL").Text = server.Url + "/work/v1/";
        MinifluxControl<PasswordBox>(dialog, "Miniflux Secret").Password = "probe-token";
        InvokeDialogButton(dialog, "PrimaryButton");
        Require(ReferenceEquals(await reconnecting.WaitAsync(TimeSpan.FromSeconds(30)), account),
            "Reconnection replaced the account identity.");
        Require(account.Server == server.Url + "/work"
            && CredentialsManager.Retrieve(CredentialsType.MinifluxBasic, oldScope, "fixture") is null,
            "Changing the endpoint did not clean the old credential scope.");
        await WaitFor(() => Task.FromResult(account.Settings.LastRefreshCompletedDate > previousRefresh),
            "Automatic Miniflux refresh after reconnect");
        await SelectUpstreamFeedAsync(window, account, feed);
        article = model.ArticleItems.Single(item => item.Id == "5001");
        model.SelectedArticle = article;
        await model.MarkArticlesAsync([article], ArticleStatus.Key.Read, true);
        await model.MarkArticlesAsync([article], ArticleStatus.Key.Starred, true);
        await account.SendArticleStatusAsync();
        await WaitFor(() => Task.FromResult(content.ProbeArticleReady), "Final Miniflux reader");
        await SaveWindowScreenshotAsync(window, "miniflux-native");
        File.WriteAllText(Path.Combine(OutputDirectory, "miniflux-restart-state.json"),
            JsonSerializer.Serialize(new MinifluxRestartState(account.AccountID, feed.FeedID, account.Server!, true, true)));
        return new { PasswordAndToken = true, AutomaticSetupRefresh = true, RejectedCredentialsCreatedNoAccount = true, RemoteStatusRoundTrip = true,
            Categories = true, RenameMoveDeleteUndo = true, Import = true, CredentialScopeChanged = true, Requests = state.Requests.Count };
    }

    private static async Task SelectUpstreamFeedAsync(MainWindow window, Account.Account account, Feed feed)
    {
        var model = window.ProbeContent.ViewModel;
        model.IsReaderMode = false;
        model.BuildSidebar();
        await model.ProbeDrainViewUpdatesAsync();
        model.SelectedSidebarItem = model.FindSidebarItemForFeed(account.AccountID, feed.FeedID);
        await model.FilterArticlesAsync();
        await model.WaitForCurrentTimelineAsync(CancellationToken.None);
    }

    private static async Task<object?> CheckMinifluxRestartAsync(MainWindow window)
    {
        var expected = JsonSerializer.Deserialize<MinifluxRestartState>(
            File.ReadAllText(Path.Combine(OutputDirectory, "miniflux-restart-state.json")))!;
        var account = AccountManager.Shared.Accounts.Single(item => item.AccountID == expected.AccountID);
        Require(account.Delegate is MinifluxAccountDelegate { API.Credentials.Type: CredentialsType.MinifluxAPIToken }
            && account.CredentialUsername == "fixture" && account.Server == expected.Endpoint,
            "A fresh app process did not rehydrate the native provider and protected token.");
        var feed = account.FlattenedFeeds().Single(item => item.FeedID == expected.FeedID);
        Require(account.Folders.Any(folder => folder.Name == "Renamed category" && folder.Feeds.Contains(feed)),
            "Restart lost the restored server category.");
        var article = (await account.Database.FetchArticlesAsync(feed.FeedID)).Single(item => item.ArticleID == "5001");
        Require(article.Status.Read == expected.Read && article.Status.Starred == expected.Starred,
            "Restart lost Miniflux read/star state.");
        window.Activate();
        await WaitFor(() => Task.FromResult(window.ProbeContent.ProbeWebViewReady), "Restarted WebView2");
        await SelectUpstreamFeedAsync(window, account, feed);
        window.ProbeContent.ViewModel.SelectedArticle = window.ProbeContent.ViewModel.ArticleItems.Single(item => item.Id == "5001");
        await WaitFor(async () => window.ProbeContent.ProbeArticleReady
            && await ScriptBool(window.ProbeContent, "document.getElementById('miniflux-native-body') !== null"), "Offline cached Miniflux article");
        await SaveWindowScreenshotAsync(window, "miniflux-restarted");
        return new { FreshProcess = true, ProtectedToken = true, CachedArticleRenderedWithoutServer = true, Category = feed.NameForDisplay };
    }

    private static async Task<object?> CheckUpstreamReaderAsync(MainWindow window, string serverUrl)
    {
        var content = window.ProbeContent;
        var model = content.ViewModel;
        var defaults = AppDefaults.Shared;
        var manager = ArticleThemesManager.Shared;
        string oldTheme = manager.CurrentTheme.Name;
        int oldSize = defaults.ArticleTextSizeRaw;
        bool oldScripts = defaults.ArticleContentJavascriptEnabled;
        var errorScript = await content.ProbeWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
            "window.__upstreamErrors=[]; window.addEventListener('error',event=>window.__upstreamErrors.push(event.message));");
        try
        {
            var account = AccountManager.Shared.DefaultAccount;
            var feed = account.AddFeed(serverUrl + "/upstream-reader", "Upstream theme fixture");
            feed.HomePageUrl = "https://techcrunch.com/";
            feed.IconUrl = feed.FaviconUrl = serverUrl + "/icon.png";
            var audio = Attachment.Create(null, serverUrl + "/episode.mp3", "audio/mpeg", null, 54919661, 6849)!;
            var body = "<p id='upstream-reader-body'>Upstream reader fixture.</p><img id='auto-sizes' src='" + serverUrl
                + "/icon.png' sizes='auto, (max-width: 600px) 100vw, 800px'>"
                + string.Concat(Enumerable.Repeat("<p>Reader text and stable layout for the upstream theme update.</p>", 20));
            var article = new Article(account.AccountID, "upstream-reader", feed.FeedID, "upstream-reader",
                "Upstream reader", body, null, null, serverUrl + "/article", null, null, null,
                DateTime.UtcNow, null, null, [audio], new("upstream-reader", true, false, DateTime.UtcNow));
            await account.Database.UpdateArticlesAsync([article]);
            defaults.ArticleContentJavascriptEnabled = true;
            manager.SelectByName("Tiqoe Dark");
            await SelectUpstreamFeedAsync(window, account, feed);
            model.SelectedArticle = model.ArticleItems.Single(item => item.Id == "upstream-reader");
            var measurements = new List<JsonElement>();
            for (int size = 0; size <= 4; size++)
            {
                defaults.ArticleTextSizeRaw = size;
                string sizeClass = AppShared.ArticleRendering.ArticleRenderer.TextSizeClass((AppShared.ArticleRendering.ArticleTextSize)size);
                try
                {
                    await WaitFor(async () => content.ProbeArticleReady
                        && await ScriptBool(content, "document.querySelector('.articleBody')?.classList.contains(" + JsonSerializer.Serialize(sizeClass) + ")")
                        && await ScriptBool(content, """
                        (() => {
                            const body = document.querySelector('.articleBody');
                            const caption = document.querySelector('.nnw-enclosure-caption');
                            return !!body && !!caption && document.getElementById('upstream-reader-body') !== null
                                && Math.abs(parseFloat(getComputedStyle(body).fontSize) - 2 - parseFloat(getComputedStyle(caption).fontSize)) < 0.1;
                        })()
                        """), "Tiqoe dynamic captions at size " + size);
                }
                catch (TimeoutException)
                {
                    await SaveUpstreamDocumentAsync(content, "tiqoe-timeout-document.json");
                    throw;
                }
                using var measurement = JsonDocument.Parse(await content.ProbeWebView.ExecuteScriptAsync("""
                    (() => {
                        const font = selector => parseFloat(getComputedStyle(document.querySelector(selector)).fontSize);
                        return { body:font('.articleBody'), caption:font('.nnw-enclosure-caption'), title:font('.articleTitle h1'),
                            header:font('header .headerTable td'), sizes:document.getElementById('auto-sizes').sizes,
                            audioLink:document.querySelector('.nnw-enclosure-caption a')?.getAttribute('href') };
                    })()
                    """));
                var value = measurement.RootElement;
                double text = value.GetProperty("body").GetDouble();
                Require(Math.Abs(value.GetProperty("title").GetDouble() - text - 12) < 0.1
                    && Math.Abs(value.GetProperty("header").GetDouble() - text + 4) < 0.1,
                    "Tiqoe title/header sizes did not follow the desktop body size.");
                Require(!value.GetProperty("sizes").GetString()!.StartsWith("auto", StringComparison.Ordinal)
                    && value.GetProperty("audioLink").GetString() == serverUrl + "/episode.mp3",
                    "Tiqoe lost the TechCrunch sizes fix or the linked audio filename.");
                measurements.Add(value.Clone());
            }
            Require(measurements.Select(value => value.GetProperty("body").GetDouble()).Zip(
                measurements.Skip(1).Select(value => value.GetProperty("body").GetDouble()), (first, second) => second > first).All(increasing => increasing),
                "The five reader text sizes did not increase.");
            await SaveWindowScreenshotAsync(window, "tiqoe-upstream");
            foreach (string theme in new[] { "Default", "Gray", "Plum", "Verdana Revival" })
            {
                manager.SelectByName(theme);
                await WaitFor(async () => content.ProbeArticleReady && await ScriptBool(content,
                    "getComputedStyle(document.querySelector('.nnw-enclosure-caption a')).textDecorationLine.includes('underline')"),
                    "Audio filename underline in " + theme);
            }
            manager.SelectByName("Tiqoe Dark");
            feed.HomePageUrl = "https://blog.the-ebook-reader.com/";
            model.RefreshArticleHtml();
            await WaitFor(async () => content.ProbeArticleReady && await ScriptBool(content,
                "getComputedStyle(document.querySelector('.nnw-primary-media')).display === 'none'"), "Ebook reader empty media suppression");
            Require(content.ProbeWebView.CoreWebView2.Settings.AreDevToolsEnabled, "The article web view is not inspectable.");
            return new { FiveTextSizes = measurements, AudioLinksUnderlinedInFourThemes = true, EbookMediaSuppressed = true, Inspectable = true };
        }
        finally
        {
            manager.SelectByName(oldTheme);
            defaults.ArticleTextSizeRaw = oldSize;
            defaults.ArticleContentJavascriptEnabled = oldScripts;
            content.ProbeWebView.CoreWebView2.RemoveScriptToExecuteOnDocumentCreated(errorScript);
        }
    }

    private static async Task<object?> CheckUpstreamStylesheetOrderingAsync(MainWindow window, string serverUrl)
    {
        var content = window.ProbeContent;
        var model = content.ViewModel;
        var original = window.CaptureState();
        string originalTheme = ArticleThemesManager.Shared.CurrentTheme.Name;
        bool originalScripts = AppDefaults.Shared.ArticleContentJavascriptEnabled;
        var account = AccountManager.Shared.DefaultAccount;
        var feed = account.AddFeed(serverUrl + "/stylesheet-ordering", "Stylesheet ordering");
        TaskCompletionSource? release = null;
        try
        {
            model.SelectedArticle = null;
            ArticleThemesManager.Shared.SelectByName("Gray");
            var article = new Article(account.AccountID, "stylesheet-ordering", feed.FeedID, "stylesheet-ordering",
                "Stylesheet ordering", "<p>Article text.</p><iframe id='hidden-ad' src='" + serverUrl + "/doubleclick/tracker'></iframe>",
                null, null, serverUrl + "/article", null, null, null, DateTime.UtcNow, null, null, null,
                new("stylesheet-ordering", true, false, DateTime.UtcNow));
            await account.Database.UpdateArticlesAsync([article]);
            await SelectUpstreamFeedAsync(window, account, feed);
            foreach (var (scripts, failure) in new[] { (true, false), (false, false), (true, true) })
            {
                model.SelectedArticle = null;
                AppDefaults.Shared.ArticleContentJavascriptEnabled = scripts;
                var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var response = release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                content.ProbeBeforeThemeStylesheetResponse = async () =>
                {
                    requested.TrySetResult();
                    await response.Task;
                    if (failure) throw new IOException("Expected stylesheet failure in the isolated reader probe.");
                };
                model.SelectedArticle = model.ArticleItems.Single(item => item.Id == article.ArticleID);
                await requested.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await WaitFor(() => ScriptBool(content,
                    "document.readyState !== 'loading' && document.getElementById('hidden-ad') !== null"),
                    "Reader DOM before its delayed stylesheet");
                response.TrySetResult();
                await WaitFor(() => ScriptBool(content, "window.__wnwArticleProcessed === true"),
                    $"Reader cleanup after the stylesheet settles (scripts={scripts}, failure={failure})");
                if (!failure)
                {
                    await WaitFor(() => ScriptBool(content, "getComputedStyle(document.getElementById('hidden-ad')).display === 'none'"),
                        "The loaded stylesheet hides advertising frames");
                    Require(await ScriptBool(content, "document.getElementById('hidden-ad').closest('.iframeWrap') === null"),
                        "Cleanup before the theme stylesheet left a blank wrapper around a hidden advertising frame.");
                }
            }
            return new { DelayedStylesheet = true, HiddenFrameHasNoWrapper = true,
                PublisherScriptsDisabled = true, FailedStylesheetDoesNotBlockCleanup = true };
        }
        finally
        {
            release?.TrySetResult();
            content.ProbeBeforeThemeStylesheetResponse = null;
            AppDefaults.Shared.ArticleContentJavascriptEnabled = originalScripts;
            ArticleThemesManager.Shared.SelectByName(originalTheme);
            account.RemoveFeed(feed);
            model.BuildSidebar();
            await content.RestoreStateAsync(original);
        }
    }

    private static async Task<object?> CheckUpstreamCommandsAsync(MainWindow window, string serverUrl)
    {
        var content = window.ProbeContent;
        var model = content.ViewModel;
        string originalTheme = ArticleThemesManager.Shared.CurrentTheme.Name;
        var openedFolders = new List<string>();
        var openedUrls = new List<Uri>();
        var browserRequests = new List<Web.BrowserLaunchRequest>();
        MainWindow? other = null;
        ThemeNavigation.ProbeOpenFolder = path => { openedFolders.Add(path); return Task.FromResult(true); };
        ThemeNavigation.ProbeOpenGallery = url => { openedUrls.Add(url); return Task.FromResult(true); };
        Browser.ProbeLaunch = browserRequests.Add;
        try
        {
            var button = (Button)content.FindName("StatusBarThemeButton");
            var menu = (MenuFlyout)button.Flyout;
            foreach (var label in new[] { "OpenThemesFolder", "OpenThemesGallery" })
            {
                int previousCommands = openedFolders.Count + openedUrls.Count;
                menu.ShowAt(button);
                await WaitFor(() => Task.FromResult(menu.Items.OfType<MenuFlyoutItem>().Any(item => item.Text == AppStrings.Get(label) && item.IsLoaded)),
                    "Theme command " + label);
                var command = menu.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == AppStrings.Get(label));
                var peer = FrameworkElementAutomationPeer.FromElement(command) ?? FrameworkElementAutomationPeer.CreatePeerForElement(command);
                ((IInvokeProvider)peer!.GetPattern(PatternInterface.Invoke)).Invoke();
                await WaitFor(() => Task.FromResult(openedFolders.Count + openedUrls.Count > previousCommands), "Invoked theme command " + label);
                await WaitFor(() => Task.FromResult(!menu.IsOpen && menu.Items.All(item => !item.IsLoaded)), "Closed theme command menu");
                await WaitForRenderedFramesAsync();
            }
            await WaitFor(() => Task.FromResult(openedFolders.Count == 1 && openedUrls.Count == 1), "Theme command destinations");
            Require(openedFolders.Single() == ArticleThemesManager.Shared.FolderPath
                && openedUrls.Single().AbsoluteUri == HelpUrl.ThemesGallery
                && ArticleThemesManager.Shared.CurrentTheme.Name == originalTheme, "Theme commands changed the selected theme or opened a wrong destination.");

            var account = AccountManager.Shared.DefaultAccount;
            var feed = account.AddFeed(serverUrl + "/double-click-fixture", "Double-click fixture");
            var articles = Enumerable.Range(0, 2).Select(index => new Article(account.AccountID, "double-click-" + index, feed.FeedID,
                "double-click-" + index, "Double-click " + index, "<p>Double-click body</p>", null, null,
                serverUrl + "/double-click-" + index, null, null, null, DateTime.UtcNow.AddMinutes(-index), null, null, null,
                new ArticleStatus("double-click-" + index, false, false, DateTime.UtcNow))).ToArray();
            await account.Database.UpdateArticlesAsync(articles);
            await SelectUpstreamFeedAsync(window, account, feed);
            var target = model.ArticleItems.Single(item => item.Id == "double-click-1");
            model.SelectedArticle = target;
            var list = (ListView)content.FindName("ArticleListView");
            list.ScrollIntoView(target);
            await WaitFor(() => Task.FromResult(content.ProbeArticleReady
                && list.ContainerFromItem(target) is ListViewItem { IsLoaded: true }), "Selected double-click target");
            other = App.OpenMainWindow();
            await other.ContentInitialization;
            await other.Restoration;
            await WaitFor(() => Task.FromResult(other.ProbeContent.ProbeWebViewReady), "Inactive source window");
            var bounds = window.CaptureState().Bounds;
            other.AppWindow.MoveAndResize(MainWindow.ClampToDisplay(bounds with
                { X = bounds.X + bounds.Width - 650, Width = 650, Height = 550 }));
            other.Activate();
            var foreground = WinRT.Interop.WindowNative.GetWindowHandle(other);
            SetForegroundWindow(foreground);
            await WaitFor(() => Task.FromResult(GetForegroundWindow() == foreground), "Owned foreground window before the inactive double-click");
            await account.MarkAsync([target.Id], ArticleStatus.Key.Read, false);
            await WaitFor(() => Task.FromResult(!target.IsRead && ReferenceEquals(model.SelectedArticle, target)),
                "The selected double-click target remains unread");
            var row = (ListViewItem)list.ContainerFromItem(target);
            var element = Descendants(row).OfType<FrameworkElement>().First(item => item.Name == "TimelineRowContent");
            var statusGate = typeof(Account.Account).GetProperty("StatusMutationGate",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(account) as SemaphoreSlim
                ?? throw new InvalidOperationException("The account status-mutation gate is unavailable.");
            await statusGate.WaitAsync();
            try
            {
                await ClickElementAsync(element, () => browserRequests.Any(request => request.Url.AbsoluteUri == target.Link),
                    "Double-click opens while status storage is busy", horizontalFraction: 0.3, clickCount: 2, activateWindow: false);
            }
            finally { statusGate.Release(); }
            await WaitFor(() => Task.FromResult(target.IsRead), "Double-click read status after storage is available");
            var indicators = Descendants(row).OfType<Grid>().Single(item => item.Name == "TimelineStatusIndicators");
            Require(Descendants(indicators).OfType<Ellipse>().Single().Visibility == Visibility.Collapsed,
                "A selected read row retained its unread indicator.");
            return new { ThemeCommandsPreserveSelection = true, InactiveDoubleClickMarksRead = true, OpensBeforeStatusStorageCompletes = true,
                ReadIndicatorRemoved = true, ExternalBrowserWasIntercepted = true };
        }
        finally
        {
            if (other is not null) await App.CloseMainWindowAsync(other);
            Browser.ProbeLaunch = null;
            ThemeNavigation.ProbeOpenFolder = null;
            ThemeNavigation.ProbeOpenGallery = null;
            window.Activate();
        }
    }

    private sealed class MinifluxServerState : IDisposable
    {
        private sealed record Subscription(long ID, string Url, string Title, long CategoryID);
        private readonly object _gate = new();
        private readonly List<string> _requests = [];
        private readonly Dictionary<long, string> _categories = new() { [1] = "All", [2] = "Tech" };
        private readonly Dictionary<long, Subscription> _feeds = new();
        private long _nextCategory = 3, _nextFeed = 102;
        public string Url { get; set; } = "";
        public bool Read { get; set; }
        public bool Starred { get; set; }
        public IReadOnlyList<string> Requests { get { lock (_gate) return _requests.ToArray(); } }
        private bool _initialized;
        private static FixtureResponse Json(object value, int status = 200) => new(JsonSerializer.SerializeToUtf8Bytes(value), StatusCode: status);

        public FixtureResponse? Respond(string method, string target, IReadOnlyDictionary<string, string> headers, string body)
        {
            lock (_gate) return RespondCore(method, target, headers, body);
        }

        public void Dispose()
            => File.WriteAllText(Path.Combine(OutputDirectory, "miniflux-http-requests.json"), JsonSerializer.Serialize(Requests));

        private FixtureResponse? RespondCore(string method, string target, IReadOnlyDictionary<string, string> headers, string body)
        {
            if (!_initialized)
            {
                _feeds[101] = new(101, Url + "/miniflux-native-feed.xml", "Native Miniflux", 1);
                _initialized = true;
            }
            var uri = new Uri(Url + target);
            var path = uri.AbsolutePath;
            if (path == "/miniflux-native-feed.xml")
                return new(Encoding.UTF8.GetBytes("<rss version=\"2.0\"><channel><title>Native Miniflux</title><link>" + Url
                    + "</link><item><guid isPermaLink=\"false\">fixture</guid><title>Fixture article</title>"
                    + "<description>Fixture article body.</description></item></channel></rss>"), "application/rss+xml");
            if (path.StartsWith("/work/v1/", StringComparison.Ordinal)) path = path[5..];
            if (!path.StartsWith("/v1/", StringComparison.Ordinal)) return null;
            _requests.Add(method + " " + path);
            bool authorized = headers.GetValueOrDefault("X-Auth-Token") == "probe-token"
                || headers.GetValueOrDefault("Authorization") == "Basic " + Convert.ToBase64String("fixture:probe-password"u8.ToArray());
            if (!authorized) return Json(new { error_message = "Unauthorized" }, 401);
            if (path == "/v1/me") return Json(new { username = "fixture" });
            if (path == "/v1/version") return Json(new { version = "2.3.2" });
            using var document = body.Length > 0 && path != "/v1/import" ? JsonDocument.Parse(body) : null;
            var payload = document?.RootElement ?? default;
            if (path == "/v1/categories")
            {
                if (method == "POST")
                {
                    long id = _nextCategory++;
                    _categories[id] = payload.GetProperty("title").GetString()!;
                    return Json(new { id, title = _categories[id] }, 201);
                }
                return Json(_categories.Select(pair => new { id = pair.Key, title = pair.Value }).ToArray());
            }
            if (path.StartsWith("/v1/categories/", StringComparison.Ordinal))
            {
                long id = long.Parse(path.Split('/')[3], CultureInfo.InvariantCulture);
                if (method == "DELETE")
                {
                    _categories.Remove(id);
                    foreach (var feedID in _feeds.Values.Where(feed => feed.CategoryID == id).Select(feed => feed.ID).ToArray()) _feeds.Remove(feedID);
                }
                else _categories[id] = payload.GetProperty("title").GetString()!;
                return new([], StatusCode: 204);
            }
            object FeedJson(Subscription feed) => new { id = feed.ID, feed_url = feed.Url, site_url = Url,
                title = feed.Title, category = new { id = feed.CategoryID, title = _categories[feed.CategoryID] } };
            if (path == "/v1/feeds")
            {
                if (method == "POST")
                {
                    long id = _nextFeed++;
                    _feeds[id] = new(id, payload.GetProperty("feed_url").GetString()!, "Restored feed", payload.GetProperty("category_id").GetInt64());
                    return Json(new { feed_id = id }, 201);
                }
                return Json(_feeds.Values.Select(FeedJson).ToArray());
            }
            if (path.StartsWith("/v1/feeds/", StringComparison.Ordinal) && !path.EndsWith("/entries", StringComparison.Ordinal))
            {
                long id = long.Parse(path.Split('/')[3], CultureInfo.InvariantCulture);
                if (method == "GET") return Json(FeedJson(_feeds[id]));
                if (method == "DELETE") _feeds.Remove(id);
                else _feeds[id] = _feeds[id] with
                {
                    Title = payload.TryGetProperty("title", out var title) ? title.GetString()! : _feeds[id].Title,
                    CategoryID = payload.TryGetProperty("category_id", out var category) ? category.GetInt64() : _feeds[id].CategoryID
                };
                return new([], StatusCode: 204);
            }
            if (path == "/v1/entries" && method == "PUT")
            {
                if (payload.GetProperty("entry_ids").EnumerateArray().Any(id => id.GetInt64() == 5001))
                {
                    if (payload.TryGetProperty("status", out var status)) Read = status.GetString() == "read";
                    if (payload.TryGetProperty("starred", out var starred)) Starred = starred.GetBoolean();
                }
                return new([], StatusCode: 204);
            }
            if (path == "/v1/entries/ids")
            {
                var ids = (uri.Query.Contains("starred=true", StringComparison.Ordinal) ? Starred : !Read) ? new long[] { 5001 } : [];
                return Json(new { total = ids.Length, entry_ids = ids });
            }
            if (path == "/v1/entries" || path.EndsWith("/entries", StringComparison.Ordinal))
            {
                var feed = _feeds.Values.FirstOrDefault();
                var entries = feed is null ? Array.Empty<object>() : new object[]
                {
                    new { id = 5001, feed_id = feed.ID, title = "Native Miniflux article", url = Url + "/article",
                        content = "<div id='miniflux-native-body'><p>Native Miniflux article.</p></div>",
                        published_at = DateTime.UtcNow.ToString("O"), status = Read ? "read" : "unread", starred = Starred },
                    new { id = 5002, feed_id = feed.ID, title = "Second Miniflux article", url = Url + "/article",
                        content = "<p>Second article.</p>", published_at = DateTime.UtcNow.AddMinutes(-1).ToString("O"), status = "read", starred = false }
                };
                return Json(new { total = entries.Length, entries });
            }
            if (path == "/v1/import") return new([], StatusCode: 204);
            return Json(new { error_message = "Not found" }, 404);
        }
    }
}
#endif
