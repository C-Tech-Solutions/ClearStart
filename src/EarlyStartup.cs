using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClearStart;

/// <summary>
/// How Windows starts ClearStart at sign-in: a small loader takes Explorer's place as the user's shell, and starts
/// Explorer and ClearStart together, so that the Windows taskbar is never shown. It is not a choice of its own. Start
/// with Windows is the switch (<see cref="AutoStart"/>), and early startup is how that works wherever it can
/// (<see cref="WhyNot"/>); the sign-in task is for where it cannot. See docs/early-startup.md.
/// </summary>
internal static class EarlyStartup
{
    private const string ShellKey = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";
    private const string PolicyKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    // The loader's count of sign-ins at which the bars never came up. Kept in step with native\StartCount.h.
    private const string CountKey = @"Software\ClearStart";
    private const string CountValue = "UnfinishedStarts";
    private const string LoaderName = "ClearStart.Loader.exe";
    private const string GuardName = "ClearStart.ExplorerGuard.dll";

    private static string Loader => Path.Combine(AppContext.BaseDirectory, LoaderName);
    private static string Command => $"\"{Loader}\" --shell";
    private static string? ReadShell()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ShellKey);
        return key?.GetValue("Shell", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }
    public static bool IsEnabled => string.Equals(ReadShell(), Command, StringComparison.OrdinalIgnoreCase);

    // This copy's shell command, written down while early startup is on for it. Switching Start with Windows off takes
    // the record away with the entry. An entry that goes while the record stays was not switched off by the user: a
    // loader of 0.21.0 or earlier removed it, as those did after any failure, or another program did (see KeepOn).
    private static string RecordFile => Path.Combine(Log.DataDirectory, "early-startup-on.txt");

    /// <summary>The copy of ClearStart that is started early at sign-in, this one or another, or null.</summary>
    public static string? Target
    {
        get
        {
            string? shell = ReadShell();
            const string suffix = "\\" + LoaderName + "\" --shell";
            if (shell == null || !shell.StartsWith('"') || !shell.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return null;
            return Path.Combine(shell[1..^suffix.Length], "ClearStart.exe");
        }
    }

    /// <summary>
    /// Why this copy cannot be started early on this PC, as the end of a sentence, or null when it can. A shell that
    /// somebody else set is left alone: it is not replaced, and no copy of it is kept to put back.
    /// </summary>
    public static string? WhyNot()
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64 || !Environment.Is64BitProcess)
            return "starting before Explorer needs a PC with an x64 processor";
        foreach (string name in new[] { LoaderName, GuardName })
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, name)))
                return $"{name} is not in ClearStart's folder";
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var policy = hive.OpenSubKey(PolicyKey);
            if (policy?.GetValue("Shell") != null) return "a policy on this PC sets the program Windows starts at sign-in";
        }
        if (ReadShell() is not null && !IsEnabled) return "another program is set to start in Explorer's place";
        using var machine = Registry.LocalMachine.OpenSubKey(ShellKey);
        if (!string.Equals(machine?.GetValue("Shell") as string, "explorer.exe", StringComparison.OrdinalIgnoreCase))
            return "this PC is set to start another program in Explorer's place";
        return null;
    }

    /// <summary>
    /// Makes the loader the user's shell from the next sign-in on. The current desktop is not changed. Called under the
    /// startup lock, by <see cref="AutoStart.StartThisCopy"/> once <see cref="WhyNot"/> has nothing against it.
    /// </summary>
    internal static void TurnOn()
    {
        using var key = Registry.CurrentUser.CreateSubKey(ShellKey, writable: true);
        key.SetValue("Shell", Command, RegistryValueKind.String);
        try
        {
            Remember(RecordFile, Command);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not write down that early startup is on, so ClearStart does not put it back if something else " +
                "takes it away: " + ex.Message);
        }
        // A taskbar on the top or a side goes on the bottom before the loader starts Explorer (see TaskbarEdge).
        TaskbarEdge.RecordForEarlyStartup();
    }

    /// <summary>Takes this copy's shell entry and its record away: Windows starts its own shell at the next sign-in.</summary>
    public static void TurnOff()
    {
        // The record goes first, so that a running ClearStart does not put the entry back meanwhile. The entry goes even
        // if the record cannot: one whose loader is about to be deleted would leave the next sign-in without a desktop.
        try
        {
            Forget(RecordFile, Command);
        }
        finally
        {
            RemoveEntry();
        }
    }

    private static void RemoveEntry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ShellKey, writable: true);
        if (!string.Equals(key?.GetValue("Shell") as string, Command, StringComparison.OrdinalIgnoreCase)) return;
        key!.DeleteValue("Shell", throwOnMissingValue: false);
        Log.Info("Early startup is off for this copy: Windows starts its own shell at the next sign-in");
    }

    /// <summary>
    /// This live copy has started, or Explorer has settled after it started again: sees to it that Windows starts this
    /// copy early, if it starts it at all (<see cref="StartupPlan.Next"/>). Asks Task Scheduler, so not for the window
    /// thread.
    /// </summary>
    public static void KeepOn()
    {
        try
        {
            AutoStart.ChangeStartup(() =>
            {
                string? whyNot = WhyNot();
                bool recorded = Recorded(RecordFile, Command);
                StartupPlan.Ordinary ordinary;
                if (whyNot != null && IsEnabled)
                {
                    // First, and whatever Task Scheduler answers: an entry whose loader is gone would leave the next
                    // sign-in without a desktop.
                    RemoveEntry();
                    recorded = true;
                    try
                    {
                        ordinary = AutoStart.ReadOrdinary();
                    }
                    catch (Exception ex)
                    {
                        AutoStart.StartFromRunKey();
                        Forget(RecordFile, Command);
                        Log.Warn($"Windows starts ClearStart after Explorer, from the Run key, because {whyNot} and the sign-in " +
                            "task could not be read: " + ex.Message);
                        return;
                    }
                }
                else
                {
                    ordinary = AutoStart.ReadOrdinary();
                }
                switch (StartupPlan.Next(ReadShell(), recorded, Command, ordinary, whyNot == null))
                {
                    case StartupPlan.Step.Remember:
                        Remember(RecordFile, Command);
                        break;
                    case StartupPlan.Step.Forget:
                        Forget(RecordFile, Command);
                        break;
                    case StartupPlan.Step.SetUp:
                        Log.Info("Setting Windows to start this copy " + (whyNot == null ? "before Explorer" : "after Explorer, because " + whyNot));
                        AutoStart.StartThisCopy();
                        break;
                    default:
                        // Where early startup cannot be used, the sign-in task is still sooner than the Run key.
                        if (whyNot != null) AutoStart.MoveToTask();
                        break;
                }
            });
        }
        catch (Exception ex)
        {
            Log.Warn("Could not check how Windows starts ClearStart at sign-in; the next start tries again: " + ex.Message);
        }
    }

    /// <summary>
    /// ClearStart is closing. Should its loader have gone from the folder meanwhile (a virus scanner took it, say),
    /// Windows would have no shell to start at the next sign-in, and that shows as an empty screen. So the entry goes,
    /// and Windows starts ClearStart from the Run key, which needs no other program to answer: at sign-out there is no
    /// time to wait for one.
    /// </summary>
    public static void CheckLoaderIsThere()
    {
        if (File.Exists(Loader) || !IsEnabled) return;
        AutoStart.ChangeStartup(() =>
        {
            if (File.Exists(Loader) || !IsEnabled) return;
            TurnOff();
            AutoStart.StartFromRunKey();
            Log.Warn($"{LoaderName} is not in ClearStart's folder any more. Windows starts its own shell at the next sign-in, " +
                "and ClearStart after it");
        });
    }

    /// <summary>
    /// Takes away the loader's count of sign-ins at which the bars never came up (native\StartCount.h): the bars are up,
    /// or the user has just asked for ClearStart at sign-in. Not for a start that brought up no bars. The loader does this
    /// itself for the ClearStart it started.
    /// </summary>
    internal static void ForgetUnfinishedStarts()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(CountKey, writable: true);
            if (key?.GetValue(CountValue) is not { } count) return;
            key.DeleteValue(CountValue, throwOnMissingValue: false);
            Log.Warn($"At the last sign-ins ClearStart's taskbars did not come up ({count} counted). The count starts again, so the " +
                "next sign-in starts ClearStart before Explorer");
        }
        catch (Exception ex)
        {
            Log.Warn("Could not take away the count of failed sign-ins: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ the record

    /// <summary>True if <paramref name="file"/> says early startup is on for the copy with this shell command.</summary>
    internal static bool Recorded(string file, string command) =>
        File.Exists(file) && string.Equals(File.ReadAllText(file).Trim(), command, StringComparison.OrdinalIgnoreCase);

    internal static void Remember(string file, string command)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, command);
    }

    /// <summary>Removes the record, unless it is another copy's.</summary>
    internal static void Forget(string file, string command)
    {
        if (Recorded(file, command)) File.Delete(file);
    }
}
