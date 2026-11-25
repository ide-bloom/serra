// Loads an unsigned plug-in DLL from its own folder.
// Incompatible with Code Integrity Guard (Microsoft-signed images only).
#include "common.h"

int main()
{
    const std::wstring path = ExeDirectory() + L"\\ann-plugin.dll";
    HMODULE module = LoadLibraryW(path.c_str());
    if (module == nullptr)
    {
        std::printf("LoadLibrary blocked: %lu\n", GetLastError());
        return kBlocked;
    }
    auto value = reinterpret_cast<int (*)()>(GetProcAddress(module, "ann_plugin_value"));
    if (value == nullptr)
    {
        return 1;
    }
    std::printf("plugin value %d\n", value());
    FreeLibrary(module);
    return kOk;
}
