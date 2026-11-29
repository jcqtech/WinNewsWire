#if PARITY_PROBE
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinNewsWire.Account;
using WinNewsWire.Core;

namespace WinNewsWire.Diagnostics;

internal static partial class ParityProbe
{
    private static async Task<object?> CheckFeedActivationAsync(MainWindow window, string serverUrl)
    {
        var model = window.ProbeContent.ViewModel;
        var account = AccountManager.Shared.DefaultAccount;
        if (model.SelectedArticle is null)
        {
            var feed = account.FlattenedFeeds().Single();
            model.SetSelectedSidebarItems([model.FindSidebarItemForFeed(account.AccountID, feed.FeedID)!]);
            await model.FilterArticlesAsync();
            model.SelectedArticle = model.ArticleItems.First();
            await WaitFor(() => Task.FromResult(window.ProbeContent.ProbeArticleReady), "Selected article before extension activation");
        }
        var before = account.FlattenedFeeds().Select(feed => feed.Url).Order().ToArray();
        var selected = model.SelectedArticle;
        var status = model.StatusMessage;
        var accountDefault = AppDefaults.Shared.GetValue<string?>(AppDefaults.Key.AddFeedAccountID);
        var folderDefault = AppDefaults.Shared.GetValue<string?>(AppDefaults.Key.AddFeedFolderName);
        var cases = new List<string>();
        foreach (var scheme in new[] { "x-winnewswire-feed:", "feed:", "feeds:" })
        {
            for (int repeat = 0; repeat < 4; repeat++)
            {
                string target = serverUrl + "/cancelled-extension?x=a%26b&repeat=" + repeat + "#fragment";
                var request = AppActivationRequest.FromUri(new Uri(scheme + target));
                var activation = window.HandleActivationAsync(request);
                ContentDialog? dialog = null;
                try
                {
                    await WaitFor(() => Task.FromResult((dialog = BugbashDialog(window))?.IsLoaded == true),
                        "Extension protocol subscription dialog");
                    var input = Descendants(dialog).OfType<TextBox>()
                        .Single(control => AutomationProperties.GetName(control) == "Feed or website URL");
                    Require(input.Text == target, "Protocol activation lost URL query escaping or the fragment.");
                    if (repeat == 1) input.Text = "";
                    if (repeat >= 2)
                    {
                        var choice = Descendants(dialog).OfType<ComboBox>()
                            .Single(control => AutomationProperties.GetName(control) == "Account");
                        choice.SelectedIndex = -1;
                        Require(!dialog!.IsPrimaryButtonEnabled, "An absent account left Add enabled.");
                        if (repeat == 3) choice.SelectedIndex = 0;
                    }
                    InvokeDialogButton(dialog!, "CloseButton");
                    await activation.WaitAsync(TimeSpan.FromSeconds(20));
                }
                finally
                {
                    (dialog ?? BugbashDialog(window))?.Hide();
                    await activation.WaitAsync(TimeSpan.FromSeconds(20));
                }
                await WaitFor(() => Task.FromResult(BugbashDialog(window) is null), "Canceled extension dialog removal");
                Require(before.SequenceEqual(account.FlattenedFeeds().Select(feed => feed.Url).Order()),
                    "Canceling a browser subscription changed subscriptions.");
                Require(model.StatusMessage == status, "Canceling a browser subscription reported an error or changed status.");
                Require(ReferenceEquals(model.SelectedArticle, selected), "Canceling a browser subscription replaced the selected article.");
                Require(AppDefaults.Shared.GetValue<string?>(AppDefaults.Key.AddFeedAccountID) == accountDefault
                    && AppDefaults.Shared.GetValue<string?>(AppDefaults.Key.AddFeedFolderName) == folderDefault,
                    "Canceling a browser subscription changed destination preferences.");
                Require(!model.IsLoading, "Canceled browser subscription left the window busy.");
                cases.Add(scheme + repeat);
            }
        }
        return new { Cases = cases, ProtocolActivation = true, NativeCancel = true,
            BrowserPromptNotSimulated = true };
    }
}
#endif
