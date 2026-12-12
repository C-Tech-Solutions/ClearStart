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
    internal static class ShellLink
    {
        public static string? TargetOf(string path) => path;
        public static string? AppIdOf(string path) => null;
    }
    internal static class WindowsTaskbarPins { public static List<string> Read() => new(); }
    internal static class AppCatalog
    {
        public const string AppsFolderPrefix = "apps:";
        public static string? FileOf(string path) => path;
    }
    internal static class AppKey
    {
        public static string ForFile(string path) => "file:" + path;
        public static string ForAppId(string id) => "id:" + id;
    }
    internal static class Log
    {
        public static void Info(string message) { }
        public static void Warn(string message) { }
    }
}
