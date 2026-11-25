// An unsigned plug-in DLL. Loading it is what Code Integrity Guard and remote image blocking stop.
#include <windows.h>

extern "C" __declspec(dllexport) int ann_plugin_value()
{
    return 42;
}

BOOL WINAPI DllMain(HINSTANCE, DWORD, LPVOID)
{
    return TRUE;
}
