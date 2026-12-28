#pragma once
// How many sign-ins in a row the loader started ClearStart and its bars never came up.
//
// Early startup is how ClearStart starts, so one failed sign-in does not turn it off: Windows gets its normal desktop
// that time, and the next sign-in tries again. A ClearStart that cannot start at all would hold every sign-in up for as
// long as the loader waits, though. So the loader counts a start before it begins, and takes the count away once the
// bars are up; a start that hangs, crashes or ends in a power cut stays counted. After StartsBeforeRest of them the
// loader starts plain Explorer at once, and ClearStart beside it the ordinary way. The first ClearStart that comes up
// properly, however it was started, takes the count away (src\EarlyStartup.cs), and the next sign-in is early again.
#include <windows.h>

// Kept in step with EarlyStartup.cs and installer\ClearStart.iss.
constexpr wchar_t ClearStartKey[] = L"Software\\ClearStart";
constexpr wchar_t UnfinishedStartsValue[] = L"UnfinishedStarts";
constexpr DWORD StartsBeforeRest = 2;

// The count, or 0 when there is none or it cannot be read.
inline DWORD UnfinishedStarts(HKEY root, const wchar_t* path) {
    DWORD count = 0, size = sizeof(count);
    return RegGetValueW(root, path, UnfinishedStartsValue, RRF_RT_REG_DWORD, nullptr, &count, &size) == ERROR_SUCCESS
        ? count : 0;
}

// Counts a start that is about to begin. False when early startup is to rest this time: nothing is counted then.
inline bool BeginStart(HKEY root, const wchar_t* path) {
    const DWORD count = UnfinishedStarts(root, path);
    if (count >= StartsBeforeRest) return false;
    const DWORD next = count + 1;
    // A count that cannot be written is no reason to leave the user without ClearStart.
    RegSetKeyValueW(root, path, UnfinishedStartsValue, REG_DWORD, &next, sizeof(next));
    return true;
}

// The bars are up: the starts before this one no longer matter.
inline void FinishStart(HKEY root, const wchar_t* path) {
    RegDeleteKeyValueW(root, path, UnfinishedStartsValue);
}
