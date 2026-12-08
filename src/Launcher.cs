using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ManagedShell.Common.Helpers;
using ManagedShell.ShellFolders;

namespace ClearStart;

/// <summary>Starts apps, shortcuts, folders and shell locations.</summary>
internal static class Launcher
{
    private const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;
    private const uint SEE_MASK_FLAG_NO_UI = 0x00000400;
    private const uint SEE_MASK_HMONITOR = 0x00200000;
    private const int ERROR_CANCELLED = 1223;
    private const string RunDialog = "clearstart:run";

    /// <summary>
    /// Opens a shell item the way double-clicking it would. Works for anything the shell knows,
    /// including Store apps that have no file path.
    /// </summary>
    /// <param name="monitor">The monitor Windows is asked to open it on; apps that place their own windows may not.</param>
    public static bool Launch(ShellItem? item, bool elevated = false, IntPtr monitor = default)
    {
        if (item == null) return false;
        try
        {
            IntPtr pidl = item.AbsolutePidl;
            if (pidl != IntPtr.Zero)
            {
                var info = new Native.SHELLEXECUTEINFO
                {
                    cbSize = Marshal.SizeOf<Native.SHELLEXECUTEINFO>(),
                    fMask = SEE_MASK_INVOKEIDLIST | SEE_MASK_FLAG_NO_UI | (monitor != IntPtr.Zero ? SEE_MASK_HMONITOR : 0),
                    lpVerb = elevated ? "runas" : null,
                    lpIDList = pidl,
                    nShow = 1, // SW_SHOWNORMAL
                    hMonitor = monitor,
                };
                if (Native.ShellExecuteEx(ref info))
                {
                    Log.Info($"Asked Windows to open '{item.DisplayName}'");
                    return true;
                }

                int error = Marshal.GetLastWin32Error();
                if (error == ERROR_CANCELLED)
                {
                    // The elevation prompt was declined, or Windows calls the launch cancelled for its own reasons.
                    Log.Info($"Opening '{item.DisplayName}' was cancelled");
                    return false;
                }
                Log.Warn($"Shell launch of '{item.DisplayName}' failed (error {error}); trying its path");
            }

            return !string.IsNullOrEmpty(item.Path) && Run(item.Path, elevated: elevated);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not launch '{item.DisplayName}'", ex);
            return false;
        }
    }

    /// <summary>Opens anything the Run dialog accepts: a path, a shell: location, a URI or a program name.</summary>
    public static bool Run(string target, string? arguments = null, bool elevated = false)
    {
        try
        {
            if (target.Equals(RunDialog, StringComparison.OrdinalIgnoreCase))
            {
                ShellHelper.ShowRunDialog("Run",
                    "Type the name of a program, folder, document, or Internet resource, and Windows will open it for you.");
                Log.Info("Asked Windows for the Run dialog");
                return true;
            }

            var start = new ProcessStartInfo(Environment.ExpandEnvironmentVariables(target))
            {
                UseShellExecute = true,
                Arguments = arguments ?? "",
            };
            if (elevated) start.Verb = "runas";
            Process.Start(start)?.Dispose();
            // Windows took the request. Without this line the log could not tell a click that never got here
            // from one Windows accepted and then showed nothing for.
            Log.Info($"Asked Windows to open '{target}'");
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ERROR_CANCELLED)
        {
            // An administrator prompt answered No ends here, and so does anything else Windows calls cancelled.
            Log.Info($"Opening '{target}' was cancelled");
            return false;
        }
        catch (Exception ex)
        {
            Log.Error($"Could not start '{target}'", ex);
            return false;
        }
    }

    /// <summary>
    /// Opens it as <see cref="Run"/> does, for a caller that has no use for the answer, without making it wait.
    /// Windows takes half a second or more to answer for one of its settings pages (ms-settings:), and the bars
    /// and menus stood still for as long. The Run dialog is still asked for on the caller's thread.
    /// </summary>
    public static void Start(string target, string? arguments = null, bool elevated = false)
    {
        if (target.Equals(RunDialog, StringComparison.OrdinalIgnoreCase)) Run(target);
        else OnOwnThread(() => Run(target, arguments, elevated));
    }

    /// <summary>
    /// Starts it on a thread of its own: a single-threaded one, which the shell wants of whoever asks it to open
    /// something.
    /// </summary>
    internal static Thread OnOwnThread(Action open)
    {
        var thread = new Thread(() => open()) { IsBackground = true, Name = "ClearStart open" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread;
    }

    private static readonly char[] CommandSigns = ['\\', '/', ':'];

    /// <summary>
    /// Whether Windows can run what was typed as it is, the way <see cref="Run(string, string?, bool)"/> hands it
    /// over: a path or an address ("C:\Tools", "shell:startup", "ms-settings:display"), or the name of a program
    /// Windows finds by itself ("dxdiag", "services.msc"). This is asked while typing, so the folders of the PATH
    /// that are on the network are not looked in: one that does not answer would hold the typing up.
    /// </summary>
    public static bool IsCommand(string typed)
    {
        string text = Environment.ExpandEnvironmentVariables(typed.Trim());
        if (text.Length == 0) return false;
        if (text.IndexOfAny(CommandSigns) >= 0) return true;
        // With a space in it, it is words to search by: Windows would not find a program by it either.
        if (text.Length > 200 || text.Any(char.IsWhiteSpace)) return false;
        try
        {
            // Where Windows looks for a name: its own folders and those on the PATH, then the programs that gave
            // Windows their name (App Paths).
            string name = System.IO.Path.HasExtension(text) ? text : text + ".exe";
            if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return false;
            if (ProgramFolders().Any(folder => System.IO.File.Exists(System.IO.Path.Combine(folder, name)))) return true;
            foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                using var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name);
                if (key != null) return true;
            }
        }
        catch
        {
            // Not a name Windows can look for.
        }
        return false;
    }

    /// <summary>Windows' own folders, then the folders of the PATH that are on this PC.</summary>
    private static IEnumerable<string> ProgramFolders()
    {
        yield return Environment.SystemDirectory;
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            string folder = entry.Trim().Trim('"');
            if (IsOnThisPc(folder)) yield return folder;
        }
    }

    /// <summary>A folder with its drive, on a drive of this PC: not a share, and not a drive letter given to one.</summary>
    private static bool IsOnThisPc(string folder)
    {
        try
        {
            if (!System.IO.Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return false;
            }
            string? drive = System.IO.Path.GetPathRoot(folder);
            return drive != null && new System.IO.DriveInfo(drive).DriveType != System.IO.DriveType.Network;
        }
        catch
        {
            return false;
        }
    }

    public static void ShowInExplorer(string path)
    {
        try
        {
            Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"Could not show '{path}' in Explorer", ex);
        }
    }

    /// <summary>Whether <see cref="ShowProperties"/> can be offered for a target: a full path or a shell: location.</summary>
    public static bool HasProperties(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        string expanded = Environment.ExpandEnvironmentVariables(target.Trim());
        // The apps folder's items have no Properties window of their own.
        return (expanded.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                && !expanded.StartsWith("shell:AppsFolder", StringComparison.OrdinalIgnoreCase))
            || Path.IsPathFullyQualified(expanded);
    }

    /// <summary>
    /// Opens Windows' Properties window for a file, a folder or a shell: location, the one Explorer shows. A shortcut
    /// shows its own, with the Shortcut tab. The window stays open on its own.
    /// </summary>
    public static void ShowProperties(string target)
    {
        ShellItem? item = null;
        try
        {
            item = new ShellItem(Environment.ExpandEnvironmentVariables(target.Trim()));
            if (!item.Loaded || item.AbsolutePidl == IntPtr.Zero)
            {
                Log.Warn($"Could not show the properties of '{target}': not found");
                return;
            }
            var info = new Native.SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<Native.SHELLEXECUTEINFO>(),
                fMask = SEE_MASK_INVOKEIDLIST,
                lpVerb = "properties",
                lpIDList = item.AbsolutePidl,
                nShow = 1, // SW_SHOWNORMAL
            };
            if (!Native.ShellExecuteEx(ref info))
            {
                Log.Warn($"Could not show the properties of '{target}' (error {Marshal.GetLastWin32Error()})");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Could not show the properties of '{target}'", ex);
        }
        finally
        {
            item?.Dispose();
        }
    }

    public static void EditInNotepad(string path)
    {
        try
        {
            Process.Start("notepad.exe", $"\"{path}\"")?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"Could not open '{path}'", ex);
        }
    }
}
