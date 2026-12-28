# Early startup

[Back to the README](../README.md)

How ClearStart starts when you sign in. Its loader takes Explorer's place as the program Windows
starts, and starts Explorer and ClearStart together, so that the Windows taskbar does not show
first. It is not a choice of its own: with **Start with Windows** on, this is how ClearStart
starts, wherever it can. Up to 0.21.0 it was an experimental option.

Where it cannot, a [sign-in task](getting-started.md#start-with-windows) starts ClearStart instead,
and the Windows taskbar can show for a moment first:

- on an ARM64 PC, or when the loader or the guard is missing from ClearStart's folder;
- when a policy, or another program, already sets what Windows starts in Explorer's place.
  ClearStart leaves that as it is.

The text under the switch, and the log, say which one is in use and why.

## How it starts

With Start with Windows on, the current user's
`HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\Shell` holds the fully quoted
`ClearStart.Loader.exe --shell` command. It needs no administrator rights. A copy that an earlier
version set to start by the sign-in task or the Startup list, or that had early startup unticked in
Setup, is moved to it by its first live run, once its bars are up. The sign-in after that is the first
early one. An entry that somebody switched off in Windows' own lists stays off, and so does one of
another copy of ClearStart.

The loader starts ClearStart suspended, then starts the system Explorer with
`ClearStart.ExplorerGuard.dll` inserted before Explorer's entry point using Microsoft Detours.
After the guard acknowledges loading, it resumes ClearStart. The DLL prevents Explorer's native
taskbar windows from becoming visible; the rest of Explorer remains the desktop and file manager.

Explorer's `ShellDesktopSwitchEvent` signal is forwarded after ClearStart reports that its bars
have rendered and docked. The signal is deferred on a worker, so Explorer can still answer docking requests.
The intended result is ClearStart's bars on the first visible desktop after sign-in. Windows boot,
lock and sign-in screens are unchanged. This depends on Windows internals, and does not establish that
every first frame is clean on every Windows build: on one PC the log has the Windows taskbar showing
once, for up to two seconds, within seconds of a start.

On that PC the bars were on screen 5 to 7 seconds after sign-in with 0.21.0 and later builds. Started
by the sign-in task they took 24 to 27 seconds, and the Windows taskbar showed for about 15 of them.
ClearStart gives a newly started Explorer three seconds before its shell services start beside it, which
keeps Win+arrow snapping working. Icon loading and animation do not delay the ready signal.

## Recovery

A failure gives you Windows' own desktop and taskbar for that session. ClearStart starts early
again at the next sign-in, by itself. You can also start it by hand before then.

- **ClearStart does not come up at sign-in.** The loader waits up to 10 seconds for the guard, then
  up to 30 seconds for the bars. The guard has its own 30-second startup deadline.
- **ClearStart crashes, is ended by force, or stops answering later on.** Once ready, ClearStart
  updates a heartbeat on its UI thread every two seconds. Fifteen seconds without UI progress
  triggers recovery; sleep and hibernation time are excluded. A slow or overloaded UI can therefore
  deliberately fall back to Windows for the rest of the session.
- **It fails at two sign-ins in a row.** Waiting for it every time would hold each sign-in up. So the
  third starts plain Explorer at once, and ClearStart beside it without the guard. The loader watches it
  there too: a ClearStart that has no bars up after 60 seconds, or crashes, is ended and the Windows
  taskbar shown again. As soon as a ClearStart has its bars up, whichever way it was started, the next
  sign-in is early again. The
  loader keeps the count in `HKCU\Software\ClearStart`, `UnfinishedStarts`; a start cut short by a
  hang or a power cut counts too.
- **Safe Mode.** The loader starts plain Explorer and nothing else.

Up to 0.21.0, any one of these failures turned early startup off for good, and nothing on screen said
so. On one PC on December 23, 2026, it went off within seconds of a graphics driver reset. From then on the
Windows taskbar showed at every sign-in until early startup was turned on again by hand.

App exit/crash, a startup failure, a heartbeat timeout, or loader death turns off suppression and
releases a deferred desktop-ready signal. ClearStart stops hiding the native bars when it sees
the release. The monitor allows its own ClearStart child five seconds to exit after a failure,
or 30 seconds when it is closing normally, then terminates that exact process if stuck. It
restores the saved auto-hide setting and shows the Windows bars.
If the guarded Explorer has exited, the loader starts plain Explorer once. It never injects into
an already running Explorer or hunts for processes by name.

When Explorer is ended or crashes, Windows starts the user's shell command again, which is the
loader's. What happens then depends on what started the ClearStart that is running:

- **The loader did, at this sign-in.** The loader takes that Explorer closing for a failure: ClearStart
  closes, and Windows' own desktop comes back for the session.
- **Something else did,** an update or you by hand. The loader sees that ClearStart is running and
  starts plain Explorer for it. ClearStart docks its bars again, and keeps the taskbar hidden from
  outside Explorer, [see-through](taskbar.md#moving-and-resizing) between showing and hiding, until the
  next sign-in. Up to 0.21.0 the loader took this for a failed start and turned early startup off.

For the same reason, ClearStart does not restart the Explorer the loader started while the loader
runs. A Windows taskbar on the top or a side goes on the bottom before that Explorer starts
instead: when ClearStart has the taskbar's own edges on record, the loader puts the bottom edge in
Windows' record just before it starts Explorer, which reads the edge as it starts. On a Windows 11
that has the taskbar's position in Settings, that is the setting itself (`TaskbarLocation`), which
Explorer goes by; the loader changes it only where Windows already has it. Turning Start with Windows
on writes the edges down, so the first sign-in through the loader has the taskbar on the bottom
too, and so does closing ClearStart after it has put the taskbar back. When a start fails, the loader
puts the edges back as they were before it starts plain Explorer.

A taskbar found on another edge beside the loader's Explorer anyway is moved by that setting,
which needs no restart. On a Windows without the setting it stays there for that session, with
its strip of the screen empty, and goes on the bottom at the next sign-in. The ClearStart the
loader started writes down which Explorer the loader started, so a copy started by hand while the
loader still runs leaves it alone too. Closing ClearStart puts the taskbar back by the setting;
without it, the taskbar stays on the bottom while the loader runs, and ClearStart starts again at the
next sign-in anyway. Uninstalling closes ClearStart and puts the taskbar back on its own edges: by the
setting, or by waiting for the loader to go and restarting Explorer.

The DLL stays loaded, inert, until Explorer exits; restarting ClearStart in the same session uses the
ordinary hiding guard. An update restarts ClearStart, so from an update until the next sign-in
Windows can show its taskbar for a moment again, when the monitors wake for one. The ClearStart the
loader started leaves the taskbar solid, because the loader shows it by itself when that copy fails.

ClearStart writes down, in `early-startup-on.txt` in `%LOCALAPPDATA%\ClearStart`, that its entry is
there. Switching Start with Windows off removes both. If the entry goes and the record stays, something
else took it away, such as a loader of 0.21.0 that was still running during an update, and a running
ClearStart puts it back. It never puts its entry over another shell value.

## If no desktop appears

The recovery above is the loader's work, so it cannot help when the loader itself cannot start.
Windows then has nothing to start in Explorer's place, and the screen can stay empty after sign-in.
That can happen when ClearStart's folder was deleted or moved without uninstalling, or when a virus
scanner takes `ClearStart.Loader.exe` away or blocks it. A running ClearStart that finds the loader
gone, as its bars come up or as it closes, sets Windows to start its own shell. A loader that goes at
any other time, or is there but blocked, is not covered.

To get a desktop back:

1. Press **Ctrl+Alt+Delete**, open **Task Manager**, choose **Run new task**, and run `explorer.exe`.
2. Switch **Start with Windows** off in ClearStart's settings, or run
   `ClearStart.exe --start-with-windows off`, or uninstall ClearStart.
3. If ClearStart is gone, run this in a terminal and sign out and in:

   ```powershell
   Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name Shell
   ```

Switch Start with Windows off before you move or delete ClearStart's folder by hand. Uninstalling
does it for you, and stops before removing a file if it cannot. Setup can replace the loader and guard
while they are in use: it renames them, puts copies in their place, and deletes the renamed files at a
later install or uninstall, once nothing has them open. An update replaces them the same way.

## Build only

Requires Visual Studio 2022 C++ desktop build tools, Windows SDK, CMake 3.24+, .NET 10 and network
access for the pinned Detours source and .NET restore. From the repository root:

```powershell
dotnet build src/ClearStart.csproj -c Release
native/build.ps1
```

The second command compiles the native targets, runs their checks, and publishes a self-contained
ReadyToRun app to `artifacts/early-startup`, then stages the loader, guard and Detours license beside
it, with the
[Windows-key helper](start-menu.md#the-windows-key-over-apps-running-as-administrator). It runs
none of the staged binaries and writes no startup settings. These local candidates are unsigned.

To put them in an installer, pass that folder to the installer build. With `-Sign`, which needs the
folder, the loader, guard and helper are signed with the rest of the app:

```powershell
installer/build-installer.ps1 -Sign -NativeDir artifacts/early-startup
```

The installer's asset name, AppId and application version are unchanged. A copy built with
`dotnet build` alone has no loader in its folder, so it starts by the sign-in task.

## Validation on a real PC

Sign-ins and one recovery have been run on one PC, with the loader of 0.21.0 and earlier. The changes
after 0.21.0 (staying on after a failure, resting after two failed sign-ins, Safe Mode, and a loader
started beside a running ClearStart) have been checked on made-up values only. Use an isolated Windows
11 x64 test account or VM with a recovery snapshot, after approval, for these:

1. Sign in and cold restart, with one and multiple monitors. Verify that the first desktop frame
   has ClearStart bars, with no native taskbar frame. Check tray, desktop and File Explorer.
2. Resize and move bars between all edges. Open a fullscreen app, press Windows, and verify the
   menu and bars rise together and return behind the app when the menu closes.
3. Exit ClearStart and verify native bars and their original auto-hide setting return on every
   monitor. Restart ClearStart normally and exit again.
4. End ClearStart by force hours into a session. Verify that the Windows bars return, and that the
   next sign-in is early again.
5. At separate sign-ins, test a missing guard, a missing app, a failed guard load, app crash before
   readiness, app crash after readiness, a UI stall exceeding 15 awake seconds, and loader exit.
   Verify a usable Windows desktop each time, and an early start at the next sign-in once the cause is gone.
6. Make the app fail before readiness at two sign-ins in a row. Verify that the third brings up plain
   Explorer without a wait, with ClearStart beside it, and that the fourth is early. Then let it hang at
   the third too, and verify that the Windows taskbar comes back.
7. End Explorer beside a ClearStart the loader started, and beside one started by hand.
8. Sign in in Safe Mode. Verify Windows' own desktop.
9. Test sleep/resume and hibernation, and a cancelled sign-out. Confirm recovery never kills an unrelated
   ClearStart copy and ordinary Explorer is available after failure.
10. Update from 0.21.0 with early startup on, with it off and Start with Windows on, and with both off.
    Verify how the next sign-in starts each time.
11. Uninstall, then sign out and in. Verify normal Windows startup.
