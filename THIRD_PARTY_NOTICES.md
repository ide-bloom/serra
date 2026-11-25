# Third-party notices

Serra is licensed under the MIT License (see [LICENSE](LICENSE)). It uses the third-party components below. Licenses were taken from each package's NuGet metadata.

## Shipped with Serra

| Component | Version | License | Used by |
|---|---|---|---|
| [System.CommandLine](https://github.com/dotnet/command-line-api) | 3.0.0 | MIT, © Microsoft Corporation | `serra.exe` |
| [Microsoft.Extensions.Logging](https://github.com/dotnet/runtime) (and Abstractions, Console) | 11.0.0 | MIT, © Microsoft Corporation | all |
| [YamlDotNet](https://github.com/aaubry/YamlDotNet) | 18.1.0 | MIT, © Antoine Aubry and contributors | Serra.Core |
| [FlaUI.Core, FlaUI.UIA3](https://github.com/FlaUI/FlaUI) | 5.0.0 | MIT, © 2016-2024 FlaUI contributors | `serra-uia.exe` |
| [Interop.UIAutomationClient](https://github.com/Roemer/Interop.UIAutomationClient) | 10.19041.0 | MIT, © 2019 Roman | `serra-uia.exe` (through FlaUI) |
| [System.Management](https://github.com/dotnet/runtime) | 8.0.0 | MIT, © Microsoft Corporation | `serra-uia.exe` (through FlaUI) |
| [Microsoft.Diagnostics.Tracing.TraceEvent](https://github.com/microsoft/perfview) | 4.0.2 | MIT, © Microsoft Corporation | `Serra.App.exe` |
| [.NET runtime and WPF](https://github.com/dotnet) | 10.0 | MIT, © .NET Foundation and contributors | all (self-contained and Native AOT builds include the runtime) |

### MIT License (applies to every component above)

```
Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish, distribute,
sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or
substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES
OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## Used only to build and test (not shipped)

| Component | Version | License |
|---|---|---|
| [xUnit.net v3](https://github.com/xunit/xunit) | 4.0.3 | Apache-2.0, © .NET Foundation |
| [AwesomeAssertions](https://github.com/AwesomeAssertions/AwesomeAssertions) | 9.6.0 | Apache-2.0, © Dennis Doomen 2010-2025, AwesomeAssertions 2025- |

Neither test library is part of any Serra binary.
