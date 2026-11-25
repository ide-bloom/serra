// Generates machine code at run time and executes it, like a JIT compiler.
// Incompatible with Arbitrary Code Guard, which forbids making memory executable.
#include "common.h"

int main()
{
#if defined(_M_X64)
    const unsigned char code[] = {0xB8, 0x2A, 0x00, 0x00, 0x00, 0xC3};  // mov eax, 42; ret
#elif defined(_M_ARM64)
    const unsigned int code[] = {0x52800540, 0xD65F03C0};  // mov w0, #42; ret
#else
#error Unsupported architecture
#endif
    void* memory = VirtualAlloc(nullptr, 4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (memory == nullptr)
    {
        std::printf("VirtualAlloc failed: %lu\n", GetLastError());
        return 1;
    }
    memcpy(memory, code, sizeof(code));
    DWORD old = 0;
    if (!VirtualProtect(memory, 4096, PAGE_EXECUTE_READ, &old))
    {
        std::printf("VirtualProtect(PAGE_EXECUTE_READ) blocked: %lu\n", GetLastError());
        return kBlocked;
    }
    FlushInstructionCache(GetCurrentProcess(), memory, sizeof(code));
    const int result = reinterpret_cast<int (*)()>(memory)();
    std::printf("jit result %d\n", result);
    VirtualFree(memory, 0, MEM_RELEASE);
    return result == 42 ? kOk : 1;
}
