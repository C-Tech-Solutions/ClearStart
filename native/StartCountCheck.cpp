// Checks the loader's count of unfinished sign-in starts (StartCount.h) under a test key of its own. ClearStart's own
// count is not read or written. Built beside the loader, never shipped.
#include "StartCount.h"
#include <cstdio>

static const wchar_t TestKey[] = L"Software\\ClearStart.StartCountCheck";
static int failures = 0;

static void Expect(bool ok, const char* what) {
    std::printf("%s: %s\n", ok ? "ok  " : "FAIL", what);
    if (!ok) ++failures;
}

static DWORD Count() { return UnfinishedStarts(HKEY_CURRENT_USER, TestKey); }
static bool Begin() { return BeginStart(HKEY_CURRENT_USER, TestKey); }
static void Finish() { FinishStart(HKEY_CURRENT_USER, TestKey); }

int wmain() {
    RegDeleteTreeW(HKEY_CURRENT_USER, TestKey);
    Expect(Count() == 0, "no key: nothing is counted");
    Finish();
    Expect(Count() == 0, "no key: finishing is no error");

    Expect(Begin() && Count() == 1, "a start is counted before it begins");
    Finish();
    Expect(Count() == 0, "a start whose bars came up is not counted");

    Expect(Begin(), "one failed sign-in: early startup tries");
    Expect(Begin() && Count() == 2, "after one failed sign-in: early startup tries again");
    Expect(!Begin(), "after two in a row: early startup rests");
    Expect(!Begin() && Count() == 2, "resting: the count stays as it is until ClearStart has come up");
    Finish();
    Expect(Begin() && Count() == 1, "ClearStart came up: early startup is back");
    Finish();
    Expect(Begin(), "a failed sign-in");
    Expect(Begin(), "the next one");
    Finish();
    Expect(Begin() && Begin(), "a good sign-in between two failed ones starts the count again");

    // Not a count: read as none, and written over.
    RegDeleteTreeW(HKEY_CURRENT_USER, TestKey);
    RegSetKeyValueW(HKEY_CURRENT_USER, TestKey, UnfinishedStartsValue, REG_SZ, L"two", 8);
    Expect(Count() == 0, "a value that is no number is no count");
    Expect(Begin() && Count() == 1, "a value that is no number is written over");

    RegDeleteTreeW(HKEY_CURRENT_USER, TestKey);
    std::printf(failures ? "FAILED: %d\n" : "PASS\n", failures);
    return failures;
}
