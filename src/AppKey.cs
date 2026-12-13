namespace ClearStart;

/// <summary>
/// The names under which a pin and a window are recognised as the same app: its program file, and the app IDs Windows
/// knows it by.
/// </summary>
internal static class AppKey
{
    public static string ForFile(string path) => "file:" + path;

    public static string ForAppId(string id) => "id:" + id;

    /// <summary>
    /// A window's keys, the one that tells most first, each once. Windows' own answer comes first: it is the ID
    /// Explorer's taskbar puts the window on a pin by, and it knows what the window itself may not say, such as an ID
    /// its program gave itself or shares with the program that started it. Then the program file, which is what most
    /// pins point at, and then the app ID the window or its Store package names.
    /// </summary>
    /// <param name="resolvedId">Windows' app ID for the window, if it gave one.</param>
    /// <param name="file">The window's program file; none for a Store app's frame.</param>
    /// <param name="ownId">The app ID the window names itself, or else that of the Store package its program is.</param>
    public static List<string> ForWindow(string? resolvedId, string? file, string? ownId)
    {
        var keys = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(resolvedId)) Add(keys, ForAppId(resolvedId));
        if (!string.IsNullOrWhiteSpace(file)) Add(keys, ForFile(file));
        if (!string.IsNullOrWhiteSpace(ownId)) Add(keys, ForAppId(ownId));
        return keys;
    }

    /// <summary>Adds a key unless the list has it already, in any case.</summary>
    public static void Add(List<string> keys, string key)
    {
        if (!keys.Contains(key, StringComparer.OrdinalIgnoreCase)) keys.Add(key);
    }
}

/// <summary>
/// Which button a window goes on: the pins first lay claim to every key of theirs, in their order, so the first pin
/// to name a key keeps it. A window then goes to whatever claims the first of its keys that anything claims, so its
/// most telling key decides before its looser ones.
/// </summary>
internal sealed class AppClaims<T> where T : class
{
    private readonly Dictionary<string, T> _owners = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Claims these keys for the owner, where nothing has claimed them yet.</summary>
    public void Claim(IEnumerable<string> keys, T owner)
    {
        foreach (string key in keys) _owners.TryAdd(key, owner);
    }

    /// <summary>What claims the first of these keys that anything claims, or null.</summary>
    public T? OwnerOf(IReadOnlyList<string> keys)
    {
        foreach (string key in keys)
        {
            if (_owners.TryGetValue(key, out var owner)) return owner;
        }
        return null;
    }
}

/// <summary>
/// Which button a window that no pin takes goes on. Windows' app ID decides, as on Explorer's taskbar: two apps that
/// share a program file but that Windows names apart (two web apps of one browser) get a button each. A window Windows
/// named no app for goes by its program file instead, onto the one button its program has; and a named window joins
/// the button of a window of its program that went unnamed, so a program's windows stay together when Windows could be
/// asked about only some of them.
/// </summary>
internal sealed class AppGroups<T> where T : class
{
    private readonly Dictionary<string, T> _byFirstKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<T>> _byFile = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<T> _known = new();
    private readonly HashSet<T> _unnamed = new();

    /// <summary>The button for a window with these keys (from <see cref="AppKey.ForWindow"/>), or null for a new one.</summary>
    public T? Find(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0) return null;
        if (_byFirstKey.TryGetValue(keys[0], out var group)) return group;
        if (FileOf(keys) is not { } file || !_byFile.TryGetValue(file, out var groups) || groups.Count != 1) return null;
        var only = groups[0];
        return !IsNamed(keys) || _unnamed.Contains(only) ? only : null;
    }

    /// <summary>Puts a window with these keys on this button, new or found.</summary>
    public void Add(IReadOnlyList<string> keys, T group)
    {
        if (keys.Count == 0) return;
        bool named = IsNamed(keys);
        if (_known.Add(group))
        {
            if (!named) _unnamed.Add(group);
        }
        else if (named)
        {
            _unnamed.Remove(group);
        }
        _byFirstKey.TryAdd(keys[0], group);
        if (FileOf(keys) is { } file)
        {
            if (!_byFile.TryGetValue(file, out var groups)) _byFile[file] = groups = new List<T>();
            if (!groups.Contains(group)) groups.Add(group);
        }
    }

    // A window's keys start with an app ID when Windows (or the window) named its app.
    private static bool IsNamed(IReadOnlyList<string> keys) => keys[0].StartsWith("id:", StringComparison.Ordinal);

    private static string? FileOf(IReadOnlyList<string> keys) =>
        keys.FirstOrDefault(key => key.StartsWith("file:", StringComparison.Ordinal));
}
