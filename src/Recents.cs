using System.IO;
using ManagedShell.ShellFolders;
using Microsoft.Win32;

namespace ClearStart;

/// <summary>
/// What the start menu shows above All apps while nothing is typed: the apps last opened from the menu, which
/// ClearStart keeps in its settings, and the files last opened, from the list of recent items Windows keeps for
/// File Explorer's Recent and the jump lists. Each has its own switch.
/// </summary>
internal static class Recents
{
    /// <summary>How many of each the menu shows unless the settings ask for another number.</summary>
    public const int ShownAtFirst = 4;

    /// <summary>
    /// How many apps are kept: as many as the menu can be asked to show, so that with fewer shown one uninstalled leaves
    /// its place to the next.
    /// </summary>
    public const int Kept = 12;

    /// <summary>The most of each the menu can be asked to show.</summary>
    public const int MostShown = Kept;

    /// <summary>
    /// How many of Windows' recent items are looked at, newest first: some are folders, and some are gone since, and
    /// each gives its place to the next.
    /// </summary>
    private const int Tried = MostShown * 3;

    /// <summary>
    /// Puts an app opened from the menu first among the recent ones, once, and lets the oldest go past
    /// <see cref="Kept"/>. False when nothing changed: it was first already.
    /// </summary>
    /// <param name="key">The app as a pin of it stores it.</param>
    public static bool Remember(StartMenuSettings settings, string key)
    {
        var apps = settings.RecentApps ??= new List<string>();
        if (apps.Count > 0 && string.Equals(apps[0], key, StringComparison.OrdinalIgnoreCase)) return false;
        apps.RemoveAll(app => string.Equals(app, key, StringComparison.OrdinalIgnoreCase));
        apps.Insert(0, key);
        if (apps.Count > Kept) apps.RemoveRange(Kept, apps.Count - Kept);
        return true;
    }

    /// <summary>
    /// The recent apps to show, newest first: those still in the list of apps, no more than <paramref name="count"/>.
    /// An app opened from a pin of a file of its own (a program from a folder, a shortcut) is not in the list, and is
    /// not shown.
    /// </summary>
    public static List<ShellItem> Apps(IReadOnlyList<string>? keys, IEnumerable<ShellItem> catalog, int count)
    {
        var apps = new List<ShellItem>();
        if (keys == null || keys.Count == 0) return apps;
        var byKey = new Dictionary<string, ShellItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in catalog)
        {
            if (AppCatalog.PinPath(app) is { } key) byKey.TryAdd(key, app);
        }
        foreach (string? key in keys)
        {
            if (apps.Count >= count) break;
            if (!string.IsNullOrEmpty(key) && byKey.TryGetValue(key, out var app) && !apps.Contains(app)) apps.Add(app);
        }
        return apps;
    }

    /// <summary>
    /// Whether Windows keeps its list of recent items: Settings › Personalization › Start › "Show recently opened items
    /// in Start, Jump Lists, and File Explorer". Off there, none are shown here either.
    /// </summary>
    public static bool WindowsKeepsThem()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            return key?.GetValue("Start_TrackDocs") is not int on || on != 0;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// The newest of Windows' recent items, newest first: where the shortcuts in the Recent folder point. Reads only
    /// the shortcuts, not what they point at. Not for the UI's thread.
    /// </summary>
    public static List<FoundFile> Files()
    {
        var found = new List<FoundFile>();
        if (!WindowsKeepsThem()) return found;
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        if (folder.Length == 0 || !Directory.Exists(folder)) return found;
        var links = new DirectoryInfo(folder).EnumerateFiles("*.lnk")
            .OrderByDescending(link => link.LastWriteTimeUtc)
            .Take(Tried);
        foreach (var link in links)
        {
            // Null for an item that is not a file or a folder on a disk: a place in Control Panel, say.
            if (ShellLink.TargetOf(link.FullName) is { } target && Path.IsPathFullyQualified(target))
            {
                found.Add(new FoundFile(target, false));
            }
        }
        return found;
    }

    /// <summary>
    /// The menu's rows for the newest recent files, no more than <paramref name="count"/>: each one once, folders left
    /// out, and one that is gone since leaving its row to the next. Windows is asked about each, and is slow to answer
    /// for one on a share that cannot be reached, so not for the UI's thread.
    /// </summary>
    public static List<FileResult> Rows(List<FoundFile>? found, int count)
    {
        var rows = new List<FileResult>();
        if (found == null) return rows;
        foreach (var file in found.DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (rows.Count >= count) break;
            if (file.IsFolder || Directory.Exists(file.Path)) continue;
            if (FileResult.Of(file) is { } row) rows.Add(row);
        }
        return rows;
    }
}
