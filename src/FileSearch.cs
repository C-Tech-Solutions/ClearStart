using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using ManagedShell.Common.Helpers;
using ManagedShell.ShellFolders;

namespace ClearStart;

/// <summary>A file or folder Windows' search index knows.</summary>
/// <param name="Path">Its full path.</param>
/// <param name="IsFolder">A folder, not a file.</param>
internal sealed record FoundFile(string Path, bool IsFolder)
{
    /// <summary>Its name with the extension, as it is on disk.</summary>
    public string FileName => System.IO.Path.GetFileName(Path.TrimEnd('\\'));

    /// <summary>Something that runs, which can be run as administrator: a program, a script or a shortcut.</summary>
    public bool IsProgram => !IsFolder && FileSearch.Programs.Contains(System.IO.Path.GetExtension(Path));
}

/// <summary>A file or folder among the start menu's search results: what was found, as Windows shows it.</summary>
internal sealed class FileResult : IDisposable
{
    private FileResult(FoundFile found, ShellItem item)
    {
        Item = item;
        Path = found.Path;
        FileName = found.FileName;
        IsFolder = found.IsFolder;
        IsProgram = found.IsProgram;
        // As File Explorer names it: without the extension where those are hidden.
        Name = string.IsNullOrEmpty(item.DisplayName) ? FileName : item.DisplayName;
        Where = FileSearch.Where(found.Path);
    }

    /// <summary>What opens it, and has its icon.</summary>
    public ShellItem Item { get; }

    public string Path { get; }

    public string FileName { get; }

    public string Name { get; }

    /// <summary>The folder it is in, for the line under its name.</summary>
    public string Where { get; }

    public bool IsFolder { get; }

    public bool IsProgram { get; }

    /// <summary>
    /// Null when Windows cannot show it: deleted or moved since the index last looked. Asks Windows about the file,
    /// so not for the UI's thread.
    /// </summary>
    public static FileResult? Of(FoundFile found)
    {
        ShellItem? item = null;
        try
        {
            item = new ShellItem(found.Path);
            if (item.Loaded) return new FileResult(found, item);
        }
        catch
        {
            // Not there any more.
        }
        item?.Dispose();
        return null;
    }

    /// <summary>
    /// Lets go of what Windows holds for it, on the thread that reads the icons. That thread does one thing at a time,
    /// so an icon still being read for this row is read first: let go of at once, the file could be taken away from
    /// under that read.
    /// </summary>
    public void Dispose() =>
        Task.Factory.StartNew(Item.Dispose, CancellationToken.None, TaskCreationOptions.None, IconHelper.IconScheduler);
}

/// <summary>
/// Finds files and folders by name the way Windows' own Start menu does: by asking the index Windows keeps of the
/// user's files (Documents, Downloads, the desktop, and whatever else Windows is set to index). The index answers in
/// a fraction of a second. What is not indexed is not found, and with Windows Search switched off nothing is.
/// </summary>
internal static class FileSearch
{
    /// <summary>How many files and folders the start menu shows.</summary>
    public const int Shown = 8;

    /// <summary>
    /// How many of the best are tried for the menu's rows: one that is gone since the index last looked gives its
    /// place to the next.
    /// </summary>
    public const int Tried = Shown * 4;

    /// <summary>
    /// How many the index is asked for. Its own order is poor, so the best are picked from more; and its first rows
    /// can be ones that are not shown (hidden files such as desktop.ini, the Start menu's own shortcuts), which
    /// must not use up what is asked for. Asking for this many takes the index hardly longer than for a few.
    /// </summary>
    private const int Asked = 300;

    /// <summary>The longest the index is waited for, in seconds.</summary>
    private const int Wait = 5;

    private const int MostWords = 6;
    private const int LongestWord = 40;

    internal static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".lnk", ".msc",
    };

    // FILE_ATTRIBUTE_HIDDEN, _SYSTEM and _DIRECTORY.
    private const long Hidden = 0x2, SystemFile = 0x4, Directory = 0x10;

    private static bool _failed;

    /// <summary>
    /// The words a search goes by: the runs of letters and digits in what was typed. Nothing else of it reaches the
    /// index, so nothing typed can change what the index is asked.
    /// </summary>
    internal static List<string> Words(string query)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        void End()
        {
            if (word.Length > 0 && words.Count < MostWords) words.Add(word.ToString());
            word.Clear();
        }
        // By whole letters: one that takes two chars has neither of them a letter by itself.
        foreach (Rune letter in query.EnumerateRunes())
        {
            if (!Rune.IsLetterOrDigit(letter)) End();
            else if (word.Length + letter.Utf16SequenceLength <= LongestWord) word.Append(letter.ToString());
        }
        End();
        return words;
    }

    private static readonly char[] CommandSigns = ['\\', '/', ':'];

    /// <summary>
    /// Whether what was typed is looked for among the files: from two letters or digits on, as one would bring up
    /// half the disk, and not when it is a path or an address ("C:\Tools", "shell:startup", "ms-settings:display"),
    /// which is typed to be run.
    /// </summary>
    internal static bool Enough(string query) =>
        query.IndexOfAny(CommandSigns) < 0 && Words(query).Sum(word => word.EnumerateRunes().Count()) >= 2;

    /// <summary>
    /// What the index is asked: the files and folders whose name has a word starting with each word typed. Null when
    /// there is not enough to search by.
    /// </summary>
    internal static string? Sql(string query, int most)
    {
        if (!Enough(query)) return null;
        string words = string.Join(" AND ", Words(query).Select(word => $"\"{word}*\""));
        return $"SELECT TOP {most} System.ItemUrl, System.FileAttributes FROM SystemIndex " +
            $"WHERE scope='file:' AND CONTAINS(System.FileName, '{words}') ORDER BY System.Search.Rank DESC";
    }

    /// <summary>
    /// The files and folders the index has for what was typed, in the index's order. Null when the index gave no
    /// answer (Windows Search is off, or it took too long). Takes a moment, so not for the UI's thread.
    /// </summary>
    public static List<FoundFile>? Find(string query)
    {
        string? sql = Sql(query, Asked);
        if (sql == null) return new List<FoundFile>();

        object? connection = null;
        object? rows = null;
        try
        {
            var type = Type.GetTypeFromProgID("ADODB.Connection")
                ?? throw new InvalidOperationException("Windows' data access is not there");
            connection = Activator.CreateInstance(type)
                ?? throw new InvalidOperationException("Windows' data access did not start");
            Set(connection, "ConnectionTimeout", Wait);
            Set(connection, "CommandTimeout", Wait);
            Call(connection, "Open", "Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            rows = Call(connection, "Execute", sql)
                ?? throw new InvalidOperationException("the index gave nothing back");

            var found = new List<FoundFile>();
            // Asked for all at once: one call, where reading row by row is three for each.
            if (Get(rows, "EOF") is false && Call(rows, "GetRows") is object[,] cells)
            {
                for (int row = cells.GetLowerBound(1); row <= cells.GetUpperBound(1); row++)
                {
                    int first = cells.GetLowerBound(0);
                    string? path = PathOf(cells[first, row] as string);
                    long attributes = cells[first + 1, row] is IConvertible number and not DBNull
                        ? number.ToInt64(null) : 0;
                    if (path == null || (attributes & (Hidden | SystemFile)) != 0) continue;
                    found.Add(new FoundFile(path, (attributes & Directory) != 0));
                }
            }
            if (_failed) Log.Info("Windows' search index answers again: files are found");
            _failed = false;
            return found;
        }
        catch (Exception ex)
        {
            // Said once, not for every letter typed.
            if (!_failed) Log.Warn("Files are not found: Windows' search index gave no answer (" + Reason(ex) + ")");
            _failed = true;
            return null;
        }
        finally
        {
            Close(rows);
            Close(connection);
        }
    }

    /// <summary>The path in an address the index gives: "file:C:/Users/…" or "file://server/share/…".</summary>
    internal static string? PathOf(string? url)
    {
        const string file = "file:";
        if (url == null || !url.StartsWith(file, StringComparison.OrdinalIgnoreCase)) return null;
        string path = url[file.Length..].Replace('/', '\\');
        return System.IO.Path.IsPathFullyQualified(path) ? path : null;
    }

    /// <summary>
    /// The best of what was found, best first. A name that starts with what was typed comes before one that has it
    /// further in, and among those a program before a folder, and a folder before any other file. What is in
    /// <paramref name="leaveOut"/> folders is dropped: the Start menu's shortcuts are in the list of apps already.
    /// </summary>
    internal static List<FoundFile> Best(IEnumerable<FoundFile> found, string query, int most, IEnumerable<string>? leaveOut = null)
    {
        var skipped = (leaveOut ?? Array.Empty<string>())
            .Where(folder => !string.IsNullOrEmpty(folder))
            .Select(folder => folder.TrimEnd('\\') + "\\")
            .ToList();
        string typed = query.Trim();
        return found
            .Where(file => !skipped.Any(folder => file.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Select(file => (File: file, Rank: RankOf(file, typed)))
            .OrderBy(match => match.Rank <= 1 ? 0 : match.Rank <= 4 ? 1 : 2)
            .ThenBy(match => match.File.IsProgram ? 0 : match.File.IsFolder ? 1 : 2)
            .ThenBy(match => match.Rank)
            .ThenBy(match => match.File.FileName, StringComparer.CurrentCultureIgnoreCase)
            .Take(most)
            .Select(match => match.File)
            .ToList();
    }

    /// <summary>
    /// The start menu's rows for what the index found: the best of it, as many as the menu shows, one that is gone
    /// since the index last looked leaving its row to the next. Windows is asked about each file, and is slow to
    /// answer for one on a share that cannot be reached, so not for the UI's thread.
    /// </summary>
    internal static List<FileResult> Rows(List<FoundFile>? found, string query)
    {
        var rows = new List<FileResult>();
        if (found == null) return rows;
        foreach (var file in Best(found, query, Tried, AppFolders()))
        {
            if (rows.Count == Shown) break;
            if (FileResult.Of(file) is { } row) rows.Add(row);
        }
        return rows;
    }

    /// <summary>
    /// How well a file's name matches, as <see cref="StartMenuView.Rank"/> has it for the name without its extension,
    /// or for the whole name when that is what was typed or begins with it ("tool.exe" typed for Tool.exe); 7 to 9
    /// when the name matches further in and only with its extension; 10 when the words typed are in it apart.
    /// </summary>
    private static int RankOf(FoundFile file, string typed)
    {
        string name = file.FileName;
        string bare = file.IsFolder ? name : System.IO.Path.GetFileNameWithoutExtension(name);
        int rank = StartMenuView.Rank(bare, typed);
        if (rank >= 0) return rank;
        rank = StartMenuView.Rank(name, typed);
        return rank < 0 ? 10 : rank <= 1 ? rank : 5 + rank;
    }

    /// <summary>Whether a file found for something typed before still goes with what is typed now.</summary>
    internal static bool StillMatches(string fileName, string query)
    {
        var words = Words(query);
        return words.Count > 0 && words.All(word => fileName.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Where a file is, for the line under its name: its folder, from the user's own folder on when it is in there
    /// ("Downloads"), and in full otherwise ("D:\Tools").
    /// </summary>
    internal static string Where(string path, string? home = null)
    {
        string folder = System.IO.Path.GetDirectoryName(path.TrimEnd('\\')) ?? "";
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        home = home.TrimEnd('\\');
        if (home.Length == 0) return folder;
        if (folder.Equals(home, StringComparison.OrdinalIgnoreCase)) return System.IO.Path.GetFileName(home);
        return folder.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase) ? folder[(home.Length + 1)..] : folder;
    }

    /// <summary>The folders whose shortcuts are in the list of apps already: the Start menu's, the user's and everyone's.</summary>
    internal static string[] AppFolders() => new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
    };

    private static string Reason(Exception ex) =>
        (ex is TargetInvocationException { InnerException: { } inner } ? inner : ex).Message.Trim();

    private static object? Get(object target, string name) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null);

    private static void Set(object target, string name, object value) =>
        target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, new[] { value });

    private static object? Call(object target, string name, params object[] arguments) =>
        target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, arguments);

    /// <summary>Closes a connection or its rows if open (state 1), and lets go of it.</summary>
    private static void Close(object? target)
    {
        if (target == null) return;
        try
        {
            if (Get(target, "State") is IConvertible state && (state.ToInt32(null) & 1) != 0) Call(target, "Close");
        }
        catch
        {
            // Closed or broken already.
        }
        try
        {
            Marshal.FinalReleaseComObject(target);
        }
        catch
        {
            // Not a COM object any more.
        }
    }
}
