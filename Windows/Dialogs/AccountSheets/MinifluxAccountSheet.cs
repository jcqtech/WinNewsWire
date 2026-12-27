using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using WinNewsWire.Account;
using WinNewsWire.AppRuntime;
using WinNewsWire.AppWindows;
using WinNewsWire.Miniflux;
using WinNewsWire.Secrets;

namespace WinNewsWire.Dialogs.AccountSheets;

public static class MinifluxAccountSheet
{
    private enum AuthenticationMode { ApiToken, UsernameAndPassword }

    public static async Task<Account.Account?> ShowAsync(XamlRoot root, Account.Account? existing = null)
    {
        var content = new StackPanel { Spacing = 8 };
        var name = AccountSheetHelpers.LabeledTextBox(content, "Display Name:", "Miniflux");
        var server = AccountSheetHelpers.LabeledTextBox(content, "Server URL:", "https://miniflux.example.com");
        var mode = new ComboBox { Header = "Sign in with", HorizontalAlignment = HorizontalAlignment.Stretch };
        mode.Items.Add(new ComboBoxItem { Content = "Password", Tag = AuthenticationMode.UsernameAndPassword });
        mode.Items.Add(new ComboBoxItem { Content = "API Token", Tag = AuthenticationMode.ApiToken });
        content.Children.Add(mode);
        var username = new TextBox { Header = "Username", MinWidth = 320 };
        var secret = new PasswordBox { MinWidth = 320 };
        var storageNote = new TextBlock { TextWrapping = TextWrapping.Wrap };
        content.Children.Add(username);
        content.Children.Add(secret);
        content.Children.Add(storageNote);
        content.Children.Add(new HyperlinkButton { Content = "Learn more about Miniflux", NavigateUri = new("https://miniflux.app/") });
        var progress = new ProgressRing { IsActive = false, Visibility = Visibility.Collapsed, Width = 24, Height = 24 };
        content.Children.Add(progress);
        var status = AccountSheetHelpers.AddStatus(content);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(server, "Miniflux Server URL");
        AutomationProperties.SetName(mode, "Miniflux Authentication Mode");
        AutomationProperties.SetName(username, "Miniflux Username");
        AutomationProperties.SetName(secret, "Miniflux Secret");
        if (existing is not null)
        {
            name.Text = existing.Name;
            name.IsReadOnly = true;
            server.Text = existing.Server ?? "";
            username.Text = existing.CredentialUsername ?? "";
        }
        bool IsTokenMode() => mode.SelectedItem is ComboBoxItem { Tag: AuthenticationMode.ApiToken };
        void UpdateMode()
        {
            var tokenMode = IsTokenMode();
            username.Visibility = tokenMode ? Visibility.Collapsed : Visibility.Visible;
            secret.Header = tokenMode ? "API Token" : "Password";
            secret.PlaceholderText = tokenMode ? "Miniflux API token" : "Miniflux password";
            secret.Password = "";
            storageNote.Text = tokenMode
                ? "Your API token is stored securely on this PC."
                : "Your username and password are stored securely on this PC.";
        }
        mode.SelectionChanged += (_, _) => UpdateMode();
        mode.SelectedIndex = existing?.Delegate is MinifluxAccountDelegate { API.Credentials.Type: CredentialsType.MinifluxAPIToken } ? 1 : 0;
        var dialog = new ContentDialog
        {
            Title = existing is null ? "Miniflux" : "Reconnect Miniflux",
            Content = new ScrollViewer { Content = content, MaxHeight = 600 },
            PrimaryButtonText = existing is null ? "Add" : "Reconnect",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root
        };
        using var cancellation = new CancellationTokenSource();
        Account.Account? connected = null;
        bool validating = false;
        dialog.CloseButtonClick += (_, _) => cancellation.Cancel();
        dialog.Closing += (_, _) => cancellation.Cancel();
        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            args.Cancel = true;
            if (validating) return;
            var deferral = args.GetDeferral();
            validating = true;
            dialog.IsPrimaryButtonEnabled = false;
            progress.Visibility = Visibility.Visible;
            progress.IsActive = true;
            status.Text = "";
            MinifluxAccountDelegate? candidate = null;
            try
            {
                if (Miniflux.Miniflux.NormalizedEndpointUrl(server.Text) is not { } endpoint)
                {
                    status.Text = "Enter an HTTP or HTTPS server URL without embedded credentials, a query, or a fragment.";
                    return;
                }
                var tokenMode = IsTokenMode();
                var secretText = tokenMode ? secret.Password.Trim() : secret.Password;
                if (secretText.Length == 0 || (!tokenMode && string.IsNullOrWhiteSpace(username.Text)))
                {
                    status.Text = tokenMode ? "Enter your API token." : "Enter your username and password.";
                    return;
                }
                var credentials = new Credentials(tokenMode ? CredentialsType.MinifluxAPIToken : CredentialsType.MinifluxBasic,
                    tokenMode ? "" : username.Text.Trim(), secretText);
                candidate = new MinifluxAccountDelegate(endpoint.AbsoluteUri, credentials);
                var validated = await candidate.API.ValidateCredentialsAsync(cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (validated is null)
                {
                    status.Text = "Could not sign in. Check your credentials and try again.";
                    return;
                }
                if (AppService.Shared.Accounts.DuplicateServiceAccount(AccountType.Miniflux, validated.Username, endpoint, existing))
                {
                    status.Text = "This Miniflux account has already been added.";
                    return;
                }
                var displayName = string.IsNullOrWhiteSpace(name.Text) ? "Miniflux" : name.Text.Trim();
                var committing = candidate;
                candidate = null;
                connected = await AccountSheetHelpers.CommitAsync(existing, displayName, committing, [validated], status, cancellation.Token);
                if (connected is not null)
                {
                    _ = AppService.Shared.RefreshAfterAccountSetupAsync(connected);
                    args.Cancel = false;
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error) when (AccountSheetHelpers.IsSetupError(error))
            {
                status.Text = error.Message;
            }
            finally
            {
                try { if (candidate is not null) await candidate.DisposeAsync(); }
                finally
                {
                    progress.IsActive = false;
                    progress.Visibility = Visibility.Collapsed;
                    validating = false;
                    dialog.IsPrimaryButtonEnabled = true;
                    deferral.Complete();
                }
            }
        };
        WindowThemeHelper.Apply(dialog);
        await dialog.ShowAsync();
        return connected;
    }
}
