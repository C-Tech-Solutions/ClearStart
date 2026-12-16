// Test doubles keep the actual PinStore code away from COM, disk, user settings and shell integration.
namespace ManagedShell.ShellFolders
{
    internal sealed class ShellItem : IDisposable
    {
        public static readonly List<string> Created = new();
        public static int LargeReads, ExtraLargeReads, IdListReads, IconsAskedBeforeIdList;
        private bool _idListRead;
        public ShellItem(string path) { DisplayName = path; Created.Add(path); }
        public bool Loaded => true;
        public string DisplayName { get; }
        public IntPtr AbsolutePidl { get { IdListReads++; _idListRead = true; return IntPtr.Zero; } }
        public object? LargeIcon { get { LargeReads++; if (!_idListRead) IconsAskedBeforeIdList++; return null; } }
        public object? ExtraLargeIcon { get { ExtraLargeReads++; return null; } }
        public void Dispose() { }
    }
}

namespace ClearStart
{
    internal static class Settings
    {
        public static readonly Config Current = new();
        public static void Save() { }
    }
    internal sealed class Config
    {
        public PinSettings Taskbar { get; } = new();
        public PinSettings StartMenu { get; } = new();
    }
    public enum TileSize { Medium, Small, Wide, Large }
    public sealed class TilePlace
    {
        public double Column { get; set; }
        public double Row { get; set; }
    }
    internal sealed class PinSettings
    {
        public List<string>? Pinned { get; set; }
        public List<PinFolderEntry>? PinFolders { get; set; }
        public Dictionary<string, TileSize>? TileSizes { get; set; }
        public Dictionary<string, TilePlace?>? TilePlaces { get; set; }
        public bool PinsPerMonitor { get; set; }
        public void FitStartPins(IReadOnlyCollection<string> pinned, IEnumerable<IReadOnlyCollection<string>> folders) { }
        public void ShowStartPinsEverywhere(IReadOnlyCollection<string> pins) { }
    }
    internal sealed class PinFolderEntry
    {
        public string Name { get; set; } = "";
        public List<string> Items { get; set; } = new();
        public TileSize Size { get; set; }
        public TilePlace? Place { get; set; }
    }
    // A shortcut points at itself and gives no app ID, unless a check says otherwise.
    internal static class ShellLink
    {
        public static readonly Dictionary<string, string?> Targets = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, string> AppIds = new(StringComparer.OrdinalIgnoreCase);
        public static string? TargetOf(string path) => Targets.TryGetValue(path, out var target) ? target : path;
        public static string? AppIdOf(string path) => AppIds.TryGetValue(path, out var id) ? id : null;
    }
    // Stands in for Windows' app resolver: it knows only what a check tells it.
    internal static class AppResolver
    {
        public static readonly Dictionary<string, string> Shortcuts = new(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, string> Programs = new(StringComparer.OrdinalIgnoreCase);
        public static string? ForShortcut(string path) => Shortcuts.TryGetValue(path, out var id) ? id : null;
        public static string? ForProgram(string path) => Programs.TryGetValue(path, out var id) ? id : null;
    }
    internal static class WindowsTaskbarPins { public static List<string> Read() => new(); }
    internal static class AppCatalog
    {
        public const string AppsFolderPrefix = "apps:";
        /// <summary>The program files of apps-list entries, as Windows' known folders would give them.</summary>
        public static readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase);
        public static string? FileOf(string path) =>
            path.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase) ? Files.GetValueOrDefault(path) : path;
    }
    internal static class Log
    {
        public static void Info(string message) { }
        public static void Warn(string message) { }
    }
}
