using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Windows.Widgets;
using Microsoft.Windows.Widgets.Providers;
using Windows.ApplicationModel;
using Windows.System;
using Windows.UI.ViewManagement;
using WinNewsWire.AppShared.Widgets;

namespace WinNewsWire.Widgets;

internal sealed partial class WidgetProvider : IWidgetProvider
{
    internal WidgetProvider() => WidgetServer.AddRef();
    ~WidgetProvider() => WidgetServer.Release();

    public void CreateWidget(WidgetContext widgetContext)
    {
        Update(widgetContext);
        Signal(WidgetPublisher.PinEventName);
    }

    public void Activate(WidgetContext widgetContext) => Update(widgetContext);
    public void OnWidgetContextChanged(WidgetContextChangedArgs args) => Update(args.WidgetContext);
    public void Deactivate(string widgetId) { }
    public void DeleteWidget(string widgetId, string customState) { }

    public void OnActionInvoked(WidgetActionInvokedArgs args)
    {
        var context = args.WidgetContext;
        switch (args.Verb)
        {
            case "open" when WidgetCard.OpenTarget(args.Data) is { } target:
                _ = OpenReaderAsync(target);
                break;
            case "refresh":
                Update(context);
                _ = RefreshAsync(WidgetPublisher.RefreshEventName, PinnedWidgets);
                break;
            case "save" when context.DefinitionId == "Today":
                var snapshot = WidgetSnapshot.Load();
                if (snapshot is not null && WidgetOptions.FromInputs(args.Data, snapshot.Subscriptions) is { } options)
                    Update(context, snapshot, saved: options);
                break;
            case "exitCustomization":
                Update(context);
                break;
        }
    }

    private static bool Signal(string name)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var signal)) return false;
            using (signal) return signal.Set();
        }
        catch (UnauthorizedAccessException error) { App.LogException("Notify reader of widget action", error); return false; }
    }

    internal static async Task RefreshAsync(string eventName, Func<Action<WidgetSnapshot>?> pinnedWidgets)
    {
        if (Signal(eventName)) return;
        WidgetServer.AddRef();
        try
        {
            await Task.Run(() => WidgetRefreshGate.WithClosedReaderAsync(eventName, async ct =>
            {
                if (Signal(eventName)) return;
                await WidgetRefresh.RefreshClosedAsync(snapshot => pinnedWidgets()?.Invoke(snapshot), ct);
            }));
        }
        catch (Exception error) { App.LogException("Reload widget in background", error); }
        finally { WidgetServer.Release(); }
    }

    private static async Task OpenReaderAsync(Uri target)
    {
        WidgetServer.AddRef();
        try
        {
            var options = new LauncherOptions { TargetApplicationPackageFamilyName = Package.Current.Id.FamilyName };
            if (!await Launcher.LaunchUriAsync(target, options))
                App.LogException("Open widget", null, "The WinNewsWire protocol could not be launched.");
        }
        catch (Exception error) { App.LogException("Open widget", error); }
        finally { WidgetServer.Release(); }
    }

    internal static Action<WidgetSnapshot>? PinnedWidgets()
    {
        if (WidgetManager.GetDefault().GetWidgetIds().Length == 0) return null;
        return snapshot =>
        {
            // A settings change or resize may have arrived during snapshot capture.
            foreach (var info in WidgetManager.GetDefault().GetWidgetInfos())
                Update(info.WidgetContext, snapshot, info);
        };
    }

    private static void Update(WidgetContext context, WidgetSnapshot? snapshot = null, WidgetInfo? previous = null,
        WidgetOptions? saved = null)
    {
        try
        {
            var kind = context.DefinitionId;
            if (kind is not ("Summary" or "Unread" or "Today" or "Starred")) return;
            var manager = WidgetManager.GetDefault();
            var options = saved ?? WidgetOptions.FromState((previous ?? manager.GetWidgetInfo(context.Id))?.CustomState);
            var size = context.Size switch
            {
                WidgetSize.Large => WidgetCardSize.Large,
                WidgetSize.Small => WidgetCardSize.Small,
                _ => WidgetCardSize.Medium
            };
            var card = WidgetCard.Create(kind, size, snapshot ?? WidgetSnapshot.Load(), options, new UISettings().TextScaleFactor);
            if (saved is null && previous?.Template == card.Template && previous.Data == card.Data) return;
            var request = new WidgetUpdateRequestOptions(context.Id)
            {
                Template = card.Template, Data = card.Data, IsPlaceholderContent = card.IsPlaceholder
            };
            if (saved is not null) request.CustomState = JsonSerializer.Serialize(saved);
            manager.UpdateWidget(request);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException
            or UnauthorizedAccessException or System.IO.IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            App.LogException("Update widget", error);
        }
    }
}
