// A console program that uses nothing any mitigation restricts: it reads stdin, computes, and
// writes stdout and an output file. Compatible with every applicable mitigation.
#include "common.h"
#include <iostream>

int main()
{
    std::string line;
    std::getline(std::cin, line);
    unsigned long long sum = 0;
    for (const unsigned char c : line)
    {
        sum = sum * 31 + c;
    }

    std::printf("ann-clean ok\n");
    std::printf("input length %zu\n", line.size());
    std::printf("checksum %llu\n", sum);

    FILE* out = nullptr;
    if (fopen_s(&out, "ann-clean.out", "wb") != 0 || out == nullptr)
    {
        std::fprintf(stderr, "cannot write ann-clean.out\n");
        return 1;
    }
    std::fprintf(out, "checksum %llu\n", sum);
    std::fclose(out);
    return kOk;
}
