using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ClearStart;

/// <summary>
/// What a thread is waiting for, as Windows itself tells it (wait chain traversal). A thread that sent a message to
/// another program's window stands still until that program takes it, and this is the one way to see whose window
/// it was without stopping the thread. Asked only while the bars are not answering (see <see cref="UiWatch"/>).
/// </summary>
internal static class WaitChain
{
    // One entry of the chain is 280 bytes: its kind, its state, and then either a lock's name or a thread's ids.
    private const int NodeSize = 280;
    private const int MostNodes = 16;

    // WCT_OBJECT_TYPE.
    private const int CriticalSection = 1, SentMessage = 2, Mutex = 3, Alpc = 4, Com = 5, ThreadWait = 6, ProcessWait = 7, Thread = 8;

    // WCT_OBJECT_STATUS.
    private const int Blocked = 3;

    // Follow the chain into other processes, through their locks and COM calls too (WCTP_GETINFO_ALL_FLAGS).
    private const uint AllFlags = 0x7;

    /// <summary>The thread this is called on, by the number Windows knows it by.</summary>
    public static uint CurrentThread() => GetCurrentThreadId();

    /// <summary>
    /// What the thread is waiting for, in a few words, or null when it is not waiting (it is busy with work of its
    /// own) or Windows would not say. Another program is not named, only told apart from Explorer and from ClearStart.
    /// </summary>
    public static string? Of(uint threadId)
    {
        IntPtr session = IntPtr.Zero;
        try
        {
            session = OpenThreadWaitChainSession(0, IntPtr.Zero);
            if (session == IntPtr.Zero) return null;

            var nodes = new byte[NodeSize * MostNodes];
            int count = MostNodes;
            if (!GetThreadWaitChain(session, IntPtr.Zero, AllFlags, threadId, ref count, nodes, out _)) return null;
            count = Math.Min(count, MostNodes);
            // The first entry is the thread itself. Alone, or not blocked, it is waiting for nobody.
            if (count < 2 || BitConverter.ToInt32(nodes, 4) != Blocked) return null;

            int kind = BitConverter.ToInt32(nodes, NodeSize);
            // The thread that has what this one waits for comes next, when Windows knows it.
            uint owner = 0;
            for (int i = 2; i < count && owner == 0; i++)
            {
                if (BitConverter.ToInt32(nodes, i * NodeSize) == Thread) owner = BitConverter.ToUInt32(nodes, i * NodeSize + 8);
            }

            string what = kind switch
            {
                SentMessage => "a message it sent to be taken",
                CriticalSection or Mutex => "a lock",
                Alpc or Com => "a call to answer",
                ThreadWait => "a thread to end",
                ProcessWait => "a process to end",
                _ => $"something (kind {kind})",
            };
            return owner == 0 ? "waiting for " + what : $"waiting for {what} by {Whose(owner)}";
        }
        catch (Exception)
        {
            // Told by a thread that only watches: it must never be the one that fails.
            return null;
        }
        finally
        {
            if (session != IntPtr.Zero) CloseThreadWaitChainSession(session);
        }
    }

    private static string Whose(uint processId)
    {
        if (processId == (uint)Environment.ProcessId) return "ClearStart itself";
        try
        {
            using var process = Process.GetProcessById((int)processId);
            // The log is no place for which other programs somebody runs.
            return string.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase) ? "Explorer" : "another program";
        }
        catch (Exception)
        {
            return "another program";
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern IntPtr OpenThreadWaitChainSession(uint flags, IntPtr callback);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadWaitChain(IntPtr session, IntPtr context, uint flags, uint threadId,
        ref int nodeCount, [Out] byte[] nodes, [MarshalAs(UnmanagedType.Bool)] out bool isCycle);

    [DllImport("advapi32.dll")]
    private static extern void CloseThreadWaitChainSession(IntPtr session);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
