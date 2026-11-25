#pragma once
#include <windows.h>
#include <cstdio>
#include <string>

// Exit codes shared by the test applications.
constexpr int kOk = 0;
constexpr int kBlocked = 3;  // the operation the mitigation is meant to stop failed

inline std::wstring ExeDirectory()
{
    wchar_t path[MAX_PATH];
    const DWORD len = GetModuleFileNameW(nullptr, path, MAX_PATH);
    std::wstring dir(path, len);
    return dir.substr(0, dir.find_last_of(L'\\'));
}
