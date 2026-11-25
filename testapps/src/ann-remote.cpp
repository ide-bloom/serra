// Loads the plug-in DLL from a network path given on the command line (for example
// \\localhost\C$\...\ann-plugin.dll). Incompatible with remote image blocking; because the plug-in
// is unsigned, with Code Integrity Guard; and, because Windows reports a low-integrity image block
// (Security-Mitigations event 6) for the network-loaded DLL, with low integrity image blocking.
#include "common.h"

int wmain(int argc, wchar_t** argv)
{
    if (argc < 2)
    {
        std::printf("usage: ann-remote <UNC path to ann-plugin.dll>\n");
        return 2;
    }
    if (GetFileAttributesW(argv[1]) == INVALID_FILE_ATTRIBUTES)
    {
        std::printf("remote path not reachable: %lu\n", GetLastError());
        return 4;
    }
    HMODULE module = LoadLibraryW(argv[1]);
    if (module == nullptr)
    {
        std::printf("LoadLibrary blocked: %lu\n", GetLastError());
        return kBlocked;
    }
    auto value = reinterpret_cast<int (*)()>(GetProcAddress(module, "ann_plugin_value"));
    std::printf("remote plugin value %d\n", value == nullptr ? -1 : value());
    FreeLibrary(module);
    return value == nullptr ? 1 : kOk;
}
