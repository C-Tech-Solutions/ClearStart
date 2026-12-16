using System.Runtime.InteropServices;

namespace ClearStart;

/// <summary>The shell properties a program sets on its windows, read the way Explorer's taskbar reads them.</summary>
internal static class WindowProperties
{
    /// <summary>
    /// The command line a window says it is started again with (PKEY_AppUserModel_RelaunchCommand), or null when it
    /// says none, Windows would not honour it, or the window cannot be asked. A program whose windows another program
    /// draws names itself here: Steam's windows come from steamwebhelper.exe and say they are started with steam.exe.
    /// </summary>
    public static string? RelaunchCommandOf(IntPtr window)
    {
        if (window == IntPtr.Zero) return null;
        IPropertyStore? store = null;
        try
        {
            Guid iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(window, ref iid, out store) != 0 || store == null) return null;
            // Windows' taskbar honours a relaunch command only from a window that names its own app ID and gives the
            // command a display name; a command without them is ignored there, so it is here too.
            if (StringOf(store, AppId) == null || StringOf(store, RelaunchDisplayName) == null) return null;
            return StringOf(store, RelaunchCommand);
        }
        catch
        {
            // A window that is gone, or a program that cannot be asked, simply says nothing.
            return null;
        }
        finally
        {
            if (store != null) Marshal.ReleaseComObject(store);
        }
    }

    // PKEY_AppUserModel_RelaunchCommand, _RelaunchDisplayNameResource and _ID.
    private const uint RelaunchCommand = 2;
    private const uint RelaunchDisplayName = 4;
    private const uint AppId = 5;

    private static string? StringOf(IPropertyStore store, uint pid)
    {
        var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = pid };
        if (store.GetValue(ref key, out var value) != 0) return null;
        try
        {
            string? text = value.vt == VT_LPWSTR && value.pointer != IntPtr.Zero ? Marshal.PtrToStringUni(value.pointer) : null;
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        finally
        {
            PropVariantClear(ref value);
        }
    }

    private const ushort VT_LPWSTR = 31;

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT value);

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int GetAt(uint index, out PROPERTYKEY key);

        [PreserveSig]
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);

        // SetValue and Commit are not used.
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    /// <summary>Only the string case is read; the two pointer-sized fields give the struct its real size.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort reserved1;
        public ushort reserved2;
        public ushort reserved3;
        public IntPtr pointer;
        public IntPtr more;
    }
}
