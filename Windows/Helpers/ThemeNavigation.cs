using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using WinNewsWire.AppShared;
using WinNewsWire.AppShared.ArticleThemes;

namespace WinNewsWire.Helpers;

internal static class ThemeNavigation
{
#if PARITY_PROBE
    internal static Func<string, Task<bool>>? ProbeOpenFolder { get; set; }
    internal static Func<Uri, Task<bool>>? ProbeOpenGallery { get; set; }
#endif
    internal static bool IsNavigationError(Exception error)
        => error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or COMException;

    internal static async Task OpenFolderAsync()
    {
        var path = ArticleThemesManager.Shared.FolderPath;
        Directory.CreateDirectory(path);
        bool opened;
#if PARITY_PROBE
        if (ProbeOpenFolder is { } open) opened = await open(path);
        else
#endif
            opened = await Windows.System.Launcher.LaunchFolderAsync(await Windows.Storage.StorageFolder.GetFolderFromPathAsync(path));
        if (!opened) throw new InvalidOperationException(AppStrings.Get("ThemeFolderOpenFailed"));
    }

    internal static async Task OpenGalleryAsync()
    {
        var url = new Uri(HelpUrl.ThemesGallery);
        bool opened;
#if PARITY_PROBE
        if (ProbeOpenGallery is { } open) opened = await open(url);
        else
#endif
            opened = await Windows.System.Launcher.LaunchUriAsync(url);
        if (!opened) throw new InvalidOperationException(AppStrings.Get("ThemeGalleryOpenFailed"));
    }
}
