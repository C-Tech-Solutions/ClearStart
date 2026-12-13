using System.Runtime.InteropServices;

namespace ClearStart;

/// <summary>
/// Asks Windows which app a window or a shortcut belongs to: the app ID that Explorer's own taskbar puts a window on a
/// pin by. Unlike the window's own properties, it knows an ID a program gives itself rather than its windows (as
/// Electron apps such as Discord do), an ID a program shares with the program that started it (as Steam's windows do,
/// which a helper program draws), and the ID Windows works out for a program that names none.
///
/// The resolver is Windows' own object in appresolver.dll. It has no documented interface; the layout used here is
/// the one Windows has had since Windows 8, and tools such as System Informer use it the same way. Anything that goes
/// wrong gives null, and the caller goes by what it knew before.
/// </summary>
internal static class AppResolver
{
    private static readonly Guid ResolverClass = new("660B90C8-73A9-4B58-8CAE-355B7F55341B");
    private static readonly Guid ResolverInterface = new("DE25675A-72DE-44B4-9373-05170450C140");
    private static readonly Guid ClassFactoryInterface = new("00000001-0000-0000-C000-000000000046");
    private static readonly Guid ShellItemInterface = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    // The resolver's methods, by their place in its table (after IUnknown's three).
    private const int GetAppIDForShortcutSlot = 3;
    private const int GetAppIDForWindowSlot = 5;
    private const int GetBestShortcutAndAppIDForAppPathSlot = 9;

    // Each thread gets an object of its own: it is made straight from the DLL, outside COM's apartments, so nothing
    // would carry a call from one thread to another's object. Pins are worked out on worker threads, windows on the
    // UI thread.
    [ThreadStatic] private static IntPtr _resolver;

    // Whether this thread has COM started: the resolver uses COM objects of its own, and a worker thread that has not
    // touched COM yet has not. The UI thread's own apartment stays as it is.
    [ThreadStatic] private static bool _comStarted;

    // Set once the resolver could not be made at all, so it is not tried again for every window.
    private static volatile bool _unavailable;

    /// <summary>The app ID Windows' taskbar groups this window by, or null.</summary>
    public static string? ForWindow(IntPtr window)
    {
        if (window == IntPtr.Zero) return null;
        return Ask(resolver =>
        {
            var call = Method<GetAppIDForWindow>(resolver, GetAppIDForWindowSlot);
            return call(resolver, window, out IntPtr id, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) >= 0 ? Take(id) : Free(id);
        });
    }

    /// <summary>The app ID of the app a shortcut (.lnk) starts, as the taskbar sees it, or null.</summary>
    public static string? ForShortcut(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        return Ask(resolver =>
        {
            Guid iid = ShellItemInterface;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out IntPtr item) != 0 || item == IntPtr.Zero)
                return null;
            try
            {
                var call = Method<GetAppIDForShortcut>(resolver, GetAppIDForShortcutSlot);
                return call(resolver, item, out IntPtr id) >= 0 ? Take(id) : Free(id);
            }
            finally
            {
                Marshal.Release(item);
            }
        });
    }

    /// <summary>The app ID of a program file (.exe), as the taskbar sees it, or null.</summary>
    public static string? ForProgram(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        return Ask(resolver =>
        {
            var call = Method<GetBestShortcutAndAppIDForAppPath>(resolver, GetBestShortcutAndAppIDForAppPathSlot);
            return call(resolver, path, IntPtr.Zero, out IntPtr id) >= 0 ? Take(id) : Free(id);
        });
    }

    private static string? Ask(Func<IntPtr, string?> question)
    {
        if (_unavailable) return null;
        try
        {
            IntPtr resolver = Resolver();
            if (resolver == IntPtr.Zero) return null;
            string? id = question(resolver);
            return string.IsNullOrWhiteSpace(id) ? null : id;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not ask Windows which app this is: " + ex.Message);
            return null;
        }
    }

    private static IntPtr Resolver()
    {
        if (_resolver != IntPtr.Zero) return _resolver;
        if (!_comStarted)
        {
            // S_OK or S_FALSE start it here or find it started; RPC_E_CHANGED_MODE means a single-threaded apartment
            // already runs here (the UI thread). It stays started for as long as the thread lives.
            _ = CoInitializeEx(IntPtr.Zero, COINIT_MULTITHREADED);
            _comStarted = true;
        }
        IntPtr resolver = Create();
        if (resolver == IntPtr.Zero)
        {
            if (!_unavailable) Log.Warn("Windows' app resolver is not available; apps are matched to pins by their program files");
            _unavailable = true;
        }
        _resolver = resolver;
        return resolver;
    }

    private static IntPtr Create()
    {
        IntPtr module = LoadLibraryEx("appresolver.dll", IntPtr.Zero, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (module == IntPtr.Zero) return IntPtr.Zero;
        IntPtr entry = GetProcAddress(module, "DllGetClassObject");
        if (entry == IntPtr.Zero) return IntPtr.Zero;

        var getClassObject = Marshal.GetDelegateForFunctionPointer<DllGetClassObject>(entry);
        Guid clsid = ResolverClass;
        Guid factoryIid = ClassFactoryInterface;
        if (getClassObject(ref clsid, ref factoryIid, out IntPtr factory) < 0 || factory == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            var createInstance = Method<CreateInstance>(factory, 3);
            Guid iid = ResolverInterface;
            return createInstance(factory, IntPtr.Zero, ref iid, out IntPtr resolver) >= 0 ? resolver : IntPtr.Zero;
        }
        finally
        {
            Marshal.Release(factory);
        }
    }

    private static T Method<T>(IntPtr obj, int slot) where T : Delegate
    {
        IntPtr table = Marshal.ReadIntPtr(obj);
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, slot * IntPtr.Size));
    }

    private static string? Take(IntPtr text)
    {
        if (text == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUni(text);
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    private static string? Free(IntPtr text)
    {
        if (text != IntPtr.Zero) Marshal.FreeCoTaskMem(text);
        return null;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DllGetClassObject(ref Guid clsid, ref Guid iid, out IntPtr factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateInstance(IntPtr self, IntPtr outer, ref Guid iid, out IntPtr instance);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAppIDForShortcut(IntPtr self, IntPtr shellItem, out IntPtr appId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAppIDForWindow(IntPtr self, IntPtr window, out IntPtr appId, IntPtr pinningPrevented,
        IntPtr explicitAppId, IntPtr embeddedShortcutValid);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int GetBestShortcutAndAppIDForAppPath(IntPtr self, string path, IntPtr shortcut, out IntPtr appId);

    private const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x00000800;
    private const uint COINIT_MULTITHREADED = 0x0;

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string name, IntPtr file, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, out IntPtr item);
}
