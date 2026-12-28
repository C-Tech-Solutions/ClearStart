#include "Protocol.h"
#include "TaskbarEdge.h"
#include "StartCount.h"
#include "detours.h"
#include <objbase.h>
#include <vector>

static std::wstring modulePath, explorerPath;
// The taskbar values put on the bottom before Explorer starts (see TaskbarEdge.h), as they were.
static std::vector<TaskbarValue> changedEdges;
// Held by a running ClearStart (App.MutexName in src\App.xaml.cs).
constexpr wchar_t InstanceMutex[] = L"Local\\ClearStart.SingleInstance";

static bool Start(const std::wstring& path, DWORD flags, PROCESS_INFORMATION& process, LPCSTR dll = nullptr) {
    STARTUPINFOW info{};
    info.cb = sizeof(info);
    std::wstring command = L"\"" + path + L"\"";
    const std::wstring folder = path.substr(0, path.find_last_of(L'\\'));
    if (dll) {
        if (DetourCreateProcessWithDllExW(path.c_str(), command.data(), nullptr, nullptr, FALSE,
            flags, nullptr, folder.c_str(), &info, &process, dll, nullptr)) return true;
        // Detours closes its handles when injection fails.
        process = {};
        return false;
    }
    return CreateProcessW(path.c_str(), command.data(), nullptr, nullptr, FALSE, flags,
        nullptr, folder.c_str(), &info, &process) != FALSE;
}
static void CloseProcess(PROCESS_INFORMATION& process) {
    if (process.hThread) CloseHandle(process.hThread);
    if (process.hProcess) CloseHandle(process.hProcess);
    process = {};
}
static void NormalExplorer(DWORD waitSeconds = 10) {
    SetEnvironmentVariableW(TokenVariable, nullptr);
    SetEnvironmentVariableW(LoaderVariable, nullptr);
    if (GetShellWindow()) return;
    PROCESS_INFORMATION process{};
    if (!Start(explorerPath, 0, process)) return;
    // Until its desktop is there: a loader that Windows starts again meanwhile must find this one still at work, or the
    // shell in place, and not begin a sign-in of its own beside it. An Explorer that ends without one is not waited for.
    for (DWORD attempt = 0; attempt < waitSeconds * 10 && !GetShellWindow(); ++attempt)
        if (WaitForSingleObject(process.hProcess, 100) != WAIT_TIMEOUT) break;
    CloseProcess(process);
}
static std::string DllPath(const std::wstring& path) {
    // Detours' import path is ANSI. Use the short path if the install path cannot round-trip.
    auto convert = [](const std::wstring& input) {
        char output[32768]{};
        BOOL usedDefault = FALSE;
        const bool utf8 = GetACP() == CP_UTF8;
        int length = WideCharToMultiByte(CP_ACP, utf8 ? WC_ERR_INVALID_CHARS : WC_NO_BEST_FIT_CHARS, input.c_str(), -1,
            output, sizeof(output), nullptr, utf8 ? nullptr : &usedDefault);
        return length > 0 && !usedDefault ? std::string(output) : std::string();
    };
    std::string result = convert(path);
    if (!result.empty()) return result;
    wchar_t shortPath[32768]{};
    DWORD length = GetShortPathNameW(path.c_str(), shortPath, 32768);
    return length > 0 && length < 32768 ? convert(shortPath) : std::string();
}

// ClearStart could not be started: the taskbar goes back on its own edge, and plain Explorer starts, for this session.
// The next sign-in tries again (see StartCount.h).
static void FallBack() {
    PutTaskbarBack(HKEY_CURRENT_USER, changedEdges);
    NormalExplorer();
}

static std::wstring AppPath() {
    return modulePath.substr(0, modulePath.find_last_of(L'\\')) + L"\\ClearStart.exe";
}

static bool ClearStartRuns() {
    HANDLE instance = OpenMutexW(SYNCHRONIZE, FALSE, InstanceMutex);
    // One that may not be opened is there too: a copy started as administrator.
    if (!instance) return GetLastError() == ERROR_ACCESS_DENIED;
    CloseHandle(instance);
    return true;
}

// The running Explorer that has the desktop, or null. It is only waited on, never ended.
static HANDLE ShellProcess() {
    DWORD pid = 0;
    const HWND shell = GetShellWindow();
    if (!shell || !GetWindowThreadProcessId(shell, &pid)) return nullptr;
    return OpenProcess(SYNCHRONIZE, FALSE, pid);
}

// Starts Explorer and ClearStart, and watches both until one of them ends. guarded: ClearStart is up before Explorer's
// desktop shows, with the guard in Explorer. Otherwise plain Explorer has its desktop first, with nothing in it and
// nobody waiting, and ClearStart comes up beside it. It is watched there too: one that hides the Windows taskbar and
// then hangs or crashes is ended, and the taskbar shown again.
static int Run(bool guarded) {
    const std::wstring folder = modulePath.substr(0, modulePath.find_last_of(L'\\'));
    const std::wstring appPath = AppPath();
    const std::wstring guardPath = folder + L"\\ClearStart.ExplorerGuard.dll";
    const std::string guardAnsi = guarded ? DllPath(guardPath) : std::string();
    if (GetFileAttributesW(appPath.c_str()) == INVALID_FILE_ATTRIBUTES) {
        FallBack(); return 1;
    }
    if (guarded && (guardAnsi.empty() || GetFileAttributesW(guardPath.c_str()) == INVALID_FILE_ATTRIBUTES)) {
        // ClearStart itself can still run beside plain Explorer, and one that finds the guard gone sets Windows to start
        // it without the loader (src\EarlyStartup.cs).
        PutTaskbarBack(HKEY_CURRENT_USER, changedEdges);
        changedEdges.clear();
        return Run(false);
    }
    GUID id{};
    wchar_t guid[40]{};
    if (FAILED(CoCreateGuid(&id)) || !StringFromGUID2(id, guid, 40)) {
        FallBack(); return 1;
    }
    const std::wstring token(guid + 1, 36);
    HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0,
        sizeof(SharedState), ObjectName(token, L".State").c_str());
    auto* state = mapping ? static_cast<SharedState*>(MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(SharedState))) : nullptr;
    HANDLE attached = CreateEventW(nullptr, TRUE, FALSE, ObjectName(token, L".Attached").c_str());
    HANDLE ready = CreateEventW(nullptr, TRUE, FALSE, ObjectName(token, L".Ready").c_str());
    HANDLE release = CreateEventW(nullptr, TRUE, FALSE, ObjectName(token, L".Release").c_str());
    if (!state || !attached || !ready || !release) {
        FallBack(); return 1;
    }
    *state = {};
    state->version = 1;
    state->enabled = 1;
    PROCESS_INFORMATION application{}, explorer{};
    bool success = false, resumed = false;
    if (!guarded) {
        // Before the variables below are set: this Explorer takes no part in the handshake. On a busy PC its desktop can
        // take a while, and there is nothing else to do until then: ClearStart waits for it too.
        NormalExplorer(120);
        explorer.hProcess = ShellProcess();
    }
    SetEnvironmentVariableW(TokenVariable, token.c_str());
    SetEnvironmentVariableW(LoaderVariable, std::to_wstring(GetCurrentProcessId()).c_str());
    // Establish the exact app PID before Explorer can load the guard. The app waits suspended.
    // Without an Explorer to watch, ClearStart is not started: when that Explorer ended, nobody would start another.
    if ((guarded || explorer.hProcess) && Start(appPath, CREATE_SUSPENDED, application)) {
        state->appPid = application.dwProcessId;
        bool explorerReady = !guarded;
        if (guarded && Start(explorerPath, 0, explorer, guardAnsi.c_str())) {
            HANDLE loaded[] = { attached, explorer.hProcess };
            explorerReady = WaitForMultipleObjects(2, loaded, FALSE, 10000) == WAIT_OBJECT_0 && state->enabled;
        }
        if (explorerReady) {
            resumed = ResumeThread(application.hThread) != static_cast<DWORD>(-1);
            if (resumed) {
                HANDLE startup[] = { ready, application.hProcess, explorer.hProcess, release };
                success = WaitForMultipleObjects(4, startup, FALSE, guarded ? StartupTimeout : UnguardedStartupTimeout)
                    == WAIT_OBJECT_0;
            }
        }
    }
    SetEnvironmentVariableW(TokenVariable, nullptr);
    SetEnvironmentVariableW(LoaderVariable, nullptr);
    if (success) {
        FinishStart(HKEY_CURRENT_USER, ClearStartKey);
        HANDLE running[] = { release, application.hProcess, explorer.hProcess };
        while (WaitForMultipleObjects(3, running, FALSE, 1000) == WAIT_TIMEOUT) {
            if (HeartbeatExpired(state)) {
                success = false;
                break;
            }
        }
        DWORD code = 0;
        if (GetExitCodeProcess(application.hProcess, &code) && code != 0 && code != STILL_ACTIVE) success = false;
        if (WaitForSingleObject(explorer.hProcess, 0) == WAIT_OBJECT_0) success = false;
    }
    // Recovery rather than a normal Exit, so ClearStart gets the short time to stop (see Restore). Set before the
    // release below, which the guard's watchdog acts on too.
    if (!success) InterlockedExchange(&state->failed, 1);
    // No more suppression, even if the app cannot service its exit request.
    InterlockedExchange(&state->enabled, 0);
    SetEvent(release);
    if (!resumed && application.hProcess) TerminateProcess(application.hProcess, ERROR_PROCESS_ABORTED);
    Restore(state, release, application.hProcess);
    // A release from the guard can beat this process's watchdog. Recheck after the child has stopped,
    // so a managed fatal handler that released suppression before exiting is classified correctly too.
    if (state->failed) success = false;
    DWORD finalCode = 0;
    if (application.hProcess && GetExitCodeProcess(application.hProcess, &finalCode) && finalCode != 0) success = false;
    // A failure ends early startup for this session only. The shell entry stays, so the next sign-in starts ClearStart
    // early again; one that never got its bars up is counted (see StartCount.h).
    // If the guarded shell failed during startup or crashed later, start plain Explorer once.
    if (explorer.hProcess && WaitForSingleObject(explorer.hProcess, 0) == WAIT_TIMEOUT && !GetShellWindow()) {
        TerminateProcess(explorer.hProcess, ERROR_PROCESS_ABORTED);
        WaitForSingleObject(explorer.hProcess, 5000);
    }
    // ClearStart may not have put the taskbar back on its own edge (it never ran, crashed or was stopped). Writing the
    // same values again does no harm if it did. The next sign-in puts the taskbar on the bottom again.
    if (!success) PutTaskbarBack(HKEY_CURRENT_USER, changedEdges);
    NormalExplorer();
    // A newly started plain Explorer needs time to recreate its bars before we can restore auto-hide.
    if (!success) {
        for (int attempt = 0; attempt < 50 && !FindWindowW(L"Shell_TrayWnd", nullptr); ++attempt) Sleep(200);
        Restore(state, release, nullptr);
    }
    CloseProcess(application);
    CloseProcess(explorer);
    UnmapViewOfFile(state);
    CloseHandle(mapping); CloseHandle(attached); CloseHandle(ready); CloseHandle(release);
    return success ? 0 : 1;
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR command, int) {
    // Double-clicking this binary must not start or replace a running desktop.
    if (wcscmp(command, L"--shell") != 0 || GetShellWindow()) return 2;
    wchar_t path[32768]{}, windows[MAX_PATH]{};
    DWORD length = GetModuleFileNameW(nullptr, path, 32768);
    if (!length || length == 32768 || !GetWindowsDirectoryW(windows, MAX_PATH)) return 1;
    modulePath = path;
    explorerPath = std::wstring(windows) + L"\\explorer.exe";
    HANDLE single = CreateMutexW(nullptr, TRUE, L"Local\\ClearStart.EarlyLoader");
    if (!single || GetLastError() == ERROR_ALREADY_EXISTS) return 2;
    int result = 0;
    if (ClearStartRuns() || GetSystemMetrics(SM_CLEANBOOT) != 0) {
        // Explorer ended or crashed beside a ClearStart that this loader did not start, and Windows starts its shell
        // command again: that ClearStart carries on beside a plain Explorer. Or this is Safe Mode, the way in when
        // something at sign-in is broken: Windows' own desktop and nothing else.
        NormalExplorer();
    } else if (!BeginStart(HKEY_CURRENT_USER, ClearStartKey)) {
        // Early startup rests (see StartCount.h).
        try { result = Run(false); }
        catch (...) { FallBack(); result = 1; }
    } else {
        // Before any Explorer starts: it reads the taskbar's edge only then (see TaskbarEdge.h).
        PutTaskbarOnBottom(HKEY_CURRENT_USER, ExplorerKey, ClearStartRecordFile().c_str(), &changedEdges);
        try { result = Run(true); }
        catch (...) { FallBack(); result = 1; }
    }
    ReleaseMutex(single);
    CloseHandle(single);
    return result;
}
