# Mitigation catalog

<!-- Generated from catalog/mitigations.json by `serra catalog --markdown`. Do not edit by hand. -->

Serra's catalog has 29 entries. They cover the rows of Microsoft's Exploit Protection table, split into individually testable options (for example CFG, CFG export suppression and strict CFG), plus hardware-enforced stack protection and its strict mode. Only mitigations that Exploit Protection XML can deploy are included; FSCTL system call blocking is left out because `Set-ProcessMitigation -PolicyFilePath` ignores it and `Get-ProcessMitigation` does not export it.

**Applied as** is how a search trial applies the mitigation: a *creation attribute* affects only the process Serra launches; a *per-image setting* is a temporary, journaled Image File Execution Options change and needs elevation.

| Mitigation | Id | Applied as | Audit | Weight | Min build | Bitness |
|---|---|---|---|---|---|---|
| Data Execution Prevention (DEP) | `DEP` | creation attribute | no | 6 | 16299 | 32 |
| Force randomization for images (Mandatory ASLR) | `MandatoryASLR` | creation attribute | no | 5 | 16299 | 32/64 |
| Mandatory ASLR: do not allow stripped images | `RequireRelocations` | creation attribute | no | 2 | 16299 | 32/64 |
| Randomize memory allocations (Bottom-up ASLR) | `BottomUpASLR` | creation attribute | no | 4 | 16299 | 32/64 |
| Bottom-up ASLR: high entropy | `HighEntropyASLR` | creation attribute | no | 4 | 16299 | 64 |
| Validate handle usage | `StrictHandle` | creation attribute | no | 3 | 16299 | 32/64 |
| Disable Win32k system calls | `Win32kSystemCalls` | creation attribute | yes (events 9) | 9 | 16299 | 32/64 |
| Disable extension points | `ExtensionPoints` | creation attribute | no | 5 | 16299 | 32/64 |
| Arbitrary code guard (ACG) | `ACG` | creation attribute | yes (events 1) | 10 | 16299 | 32/64 |
| Control flow guard (CFG) | `CFG` | creation attribute | no | 6 | 16299 | 32/64 |
| CFG: suppress exports | `CFGExportSuppression` | creation attribute | no | 3 | 16299 | 32/64 |
| CFG: strict mode | `StrictCFG` | creation attribute | no | 4 | 16299 | 32/64 |
| Code integrity guard (Microsoft-signed images only) | `CIG` | creation attribute | yes (events 11) | 9 | 16299 | 32/64 |
| Validate image dependency integrity | `ModuleDependencySigning` | per-image setting | no | 3 | 16299 | 32/64 |
| Block untrusted fonts | `NonSystemFonts` | creation attribute | yes (no event; not predictive) | 2 | 16299 | 32/64 |
| Block remote images | `RemoteImages` | creation attribute | yes (events 7) | 5 | 16299 | 32/64 |
| Block low integrity images | `LowLabelImages` | creation attribute | yes (events 5) | 4 | 16299 | 32/64 |
| Prefer System32 images | `PreferSystem32` | creation attribute | yes (no event; not predictive) | 2 | 16299 | 32/64 |
| Export address filtering (EAF) | `EAF` | per-image setting | yes (events 13) | 3 | 16299 | 32/64 |
| Export address filtering plus (EAF+) | `EAFPlus` | per-image setting | yes (events 15) | 2 | 16299 | 32/64 |
| Import address filtering (IAF) | `IAF` | per-image setting | yes (events 17) | 2 | 16299 | 32/64 |
| Validate stack integrity (StackPivot) | `RopStackPivot` | per-image setting | yes (events 19) | 2 | 16299 | 32/64 |
| Validate API invocation (CallerCheck) | `RopCallerCheck` | per-image setting | yes (events 21) | 2 | 16299 | 32 |
| Simulate execution (SimExec) | `RopSimExec` | per-image setting | yes (events 23) | 2 | 16299 | 32 |
| Validate exception chains (SEHOP) | `SEHOP` | creation attribute | yes (no event; not predictive) | 4 | 16299 | 32 |
| Validate heap integrity | `HeapTerminate` | creation attribute | no | 3 | 16299 | 32/64 |
| Do not allow child processes | `ChildProcess` | creation attribute | yes (events 3) | 8 | 16299 | 32/64 |
| Hardware-enforced stack protection | `ShadowStack` | creation attribute | yes (events 25) | 8 | 19041 | 64 |
| Hardware-enforced stack protection: strict mode | `ShadowStackStrict` | creation attribute | no | 4 | 19041 | 64 |

## Data Execution Prevention (DEP)

- **Id:** `DEP`
- **What it does:** Blocks code execution from memory pages that are not marked executable.
- **Exploit Protection XML:** `<DEP Enable="true" />`; cmdlet option `DEP`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x1`, bits `0x1`
- **Audit mode:** none
- **Minimum build:** 16299; **bitness:** 32-bit
- **Weight:** 6. Non-executable data pages are the base layer every later code-reuse mitigation assumes; on 32-bit images it is still opt-out.
- **Compatibility:** All x64, ARM and Arm64 executables run with DEP and it cannot be disabled, so Serra only tests it for 32-bit images. Applications built before Windows XP SP2 can break; ATL thunk emulation exists for Visual Studio 7.1-era code.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Force randomization for images (Mandatory ASLR)

- **Id:** `MandatoryASLR`
- **What it does:** Forces images that did not opt in with /DYNAMICBASE to be relocated.
- **Exploit Protection XML:** `<ASLR ForceRelocateImages="true" />`; cmdlet option `ForceRelocateImages`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x300`, bits `0x100`
- **Audit mode:** none
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 5. Removes predictable image base addresses that code-reuse exploits rely on when a single module lacks /DYNAMICBASE.
- **Compatibility:** Old applications whose images were stripped of relocation data may fail to load modules.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Mandatory ASLR: do not allow stripped images

- **Id:** `RequireRelocations`
- **What it does:** Refuses to load images that cannot be relocated because their relocation data was stripped.
- **Exploit Protection XML:** `<ASLR RequireInfo="true" />`; cmdlet option `RequireInfo`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x300`, bits `0x300`
- **Audit mode:** none
- **Requires:** `MandatoryASLR`
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 2. Closes the gap Mandatory ASLR leaves for images that cannot be relocated, at a small additional compatibility cost.
- **Compatibility:** Any image without a relocation table fails to load instead of loading at its preferred base.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Randomize memory allocations (Bottom-up ASLR)

- **Id:** `BottomUpASLR`
- **What it does:** Randomizes the base of bottom-up allocations such as heaps and stacks.
- **Exploit Protection XML:** `<ASLR BottomUp="true" />`; cmdlet option `BottomUp`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x30000`, bits `0x10000`
- **Audit mode:** none
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 4. Adds entropy to heap and stack placement, which raises the cost of heap spraying and pointer guessing.
- **Compatibility:** Applications that store pointers in 32-bit variables can misbehave.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Bottom-up ASLR: high entropy

- **Id:** `HighEntropyASLR`
- **What it does:** Uses the 64-bit address space (up to 1 TB of variance) for bottom-up randomization.
- **Exploit Protection XML:** `<ASLR HighEntropy="true" />`; cmdlet option `HighEntropy`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x300000`, bits `0x100000`
- **Audit mode:** none
- **Requires:** `BottomUpASLR`
- **Minimum build:** 16299; **bitness:** 64-bit
- **Weight:** 4. Multiplies the address space an attacker must guess in 64-bit processes.
- **Compatibility:** Applies to 64-bit images only. Code that truncates pointers to 32 bits breaks.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Validate handle usage

- **Id:** `StrictHandle`
- **What it does:** Raises an exception when the process uses an invalid handle.
- **Exploit Protection XML:** `<StrictHandle Enable="true" />`; cmdlet option `StrictHandle`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x3000000`, bits `0x1000000`
- **Audit mode:** none
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 3. Turns handle-reuse and use-after-close bugs into immediate, non-exploitable crashes.
- **Compatibility:** Applications that do not track handle lifetimes correctly crash. Windows applies this automatically to Store applications.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Disable Win32k system calls

- **Id:** `Win32kSystemCalls`
- **What it does:** Prevents threads from converting to GUI threads, which blocks all calls into win32k.sys.
- **Exploit Protection XML:** `<SystemCalls DisableWin32kSystemCalls="true" />`; cmdlet option `DisableWin32kSystemCalls`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x30000000`, bits `0x10000000`
- **Audit mode:** cmdlet option `AuditSystemCall`; audit events 9, enforcement events 10
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 9. Removes win32k.sys, historically the largest source of kernel elevation-of-privilege bugs reachable from user mode, from the process attack surface.
- **Compatibility:** Only usable for processes without a user interface. Any application that creates windows breaks.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/defender-endpoint/evaluate-exploit-protection>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Disable extension points

- **Id:** `ExtensionPoints`
- **What it does:** Blocks AppInit DLLs, legacy IMEs and Windows event hook DLLs from loading into the process.
- **Exploit Protection XML:** `<ExtensionPoints DisableExtensionPoints="true" />`; cmdlet option `DisableExtensionPoints`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x300000000`, bits `0x100000000`
- **Audit mode:** none
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 5. Closes legacy, system-wide DLL injection paths commonly abused for persistence and code injection.
- **Compatibility:** Low compatibility impact. Non-Microsoft legacy input method editors and tools that rely on AppInit DLLs stop loading.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Arbitrary code guard (ACG)

- **Id:** `ACG`
- **What it does:** Prevents the process from creating or modifying executable memory.
- **Exploit Protection XML:** `<DynamicCode BlockDynamicCode="true" />`; cmdlet option `BlockDynamicCode`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x3000000000`, bits `0x1000000000`
- **Audit mode:** cmdlet option `AuditDynamicCode`; audit events 1, enforcement events 2
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 10. Stops exploits from staging shellcode in memory at all, which defeats a whole class of payload delivery.
- **Compatibility:** Incompatible with just-in-time compilers and anything that generates code at run time; browsers must move JIT out of process.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/defender-endpoint/evaluate-exploit-protection>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Control flow guard (CFG)

- **Id:** `CFG`
- **What it does:** Validates indirect call targets at run time.
- **Exploit Protection XML:** `<ControlFlowGuard Enable="true" />`; cmdlet option `CFG`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x30000000000`, bits `0x10000000000`
- **Audit mode:** none
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 6. Forward-edge control-flow integrity: indirect calls can only reach valid function entry points.
- **Compatibility:** Most applications work because CFG is compiled in; code in images built without /guard:cf is not checked.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## CFG: suppress exports

- **Id:** `CFGExportSuppression`
- **What it does:** Treats exported functions as invalid indirect call targets unless they are resolved dynamically.
- **Exploit Protection XML:** `<ControlFlowGuard SuppressExports="true" />`; cmdlet option `SuppressExports`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x30000000000`, bits `0x30000000000`
- **Audit mode:** none
- **Requires:** `CFG`
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 3. Shrinks the set of valid CFG targets by excluding exports an attacker could otherwise call indirectly.
- **Compatibility:** Code that calls exports through pointers it did not obtain from GetProcAddress can break.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## CFG: strict mode

- **Id:** `StrictCFG`
- **What it does:** Refuses to load images that were not built with CFG and contain executable code.
- **Exploit Protection XML:** `<ControlFlowGuard StrictControlFlowGuard="true" />`; cmdlet option `StrictCFG`
- **Creation attribute:** MitigationPolicy, word 1, mask `0x300`, bits `0x100`
- **Audit mode:** none
- **Requires:** `CFG`
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 4. Ensures no module in the process is a CFG-free hole an attacker can pivot through.
- **Compatibility:** Any loaded binary without CFG instrumentation fails to load, which affects many third-party plug-ins.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Code integrity guard (Microsoft-signed images only)

- **Id:** `CIG`
- **What it does:** Only allows images signed by Microsoft, including WHQL-signed images, to load.
- **Exploit Protection XML:** `<SignedBinaries MicrosoftSignedOnly="true" />`; cmdlet option `MicrosoftSignedOnly`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x300000000000`, bits `0x100000000000`
- **Audit mode:** cmdlet option `AuditMicrosoftSigned`; audit events 11, enforcement events 12
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 9. Blocks DLL planting and injection of attacker-controlled modules into the process.
- **Compatibility:** Incompatible with most non-Microsoft software, which loads its own unsigned or non-Microsoft-signed DLLs. Microsoft documents event 11 for audit mode, but on Windows 11 23H2 (build 22631) Serra observed none, so audit prediction may miss CIG; enforce-mode trials still decide it.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/defender-endpoint/evaluate-exploit-protection>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Validate image dependency integrity

- **Id:** `ModuleDependencySigning`
- **What it does:** Requires static dependencies of Windows-signed binaries to also be Windows-signed.
- **Exploit Protection XML:** `<SignedBinaries EnforceModuleDependencySigning="true" />`; cmdlet option `EnforceModuleDependencySigning`
- **Creation attribute:** none; trials use a temporary per-image setting
- **Audit mode:** none
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 3. Prevents an attacker from substituting a malicious DLL for a dependency of a Windows binary.
- **Compatibility:** Applications that ship private copies of Windows binaries break. Only available as a per-image setting, so Serra needs elevation to test it.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/powershell/module/processmitigations/set-processmitigation>

## Block untrusted fonts

- **Id:** `NonSystemFonts`
- **What it does:** Only allows GDI fonts installed in the system fonts directory to load.
- **Exploit Protection XML:** `<Fonts DisableNonSystemFonts="true" />`; cmdlet option `DisableNonSystemFonts`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x3000000000000`, bits `0x1000000000000`
- **Audit mode:** cmdlet option `AuditFont`; audit events none, enforcement events none
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 2. Reduces font-parsing attack surface. Windows 10 1607 and later already parse fonts in an isolated user-mode process, so the remaining benefit is small.
- **Compatibility:** Mostly affects web fonts in legacy Internet Explorer 11 and IE mode; Office UI can be affected. Edge and DirectWrite are not. Its audit events are not written by the Security-Mitigations provider, so Serra cannot use audit mode to predict it.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Block remote images

- **Id:** `RemoteImages`
- **What it does:** Prevents the process from loading images from remote devices such as UNC shares.
- **Exploit Protection XML:** `<ImageLoad BlockRemoteImageLoads="true" />`; cmdlet option `BlockRemoteImageLoads`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x30000000000000`, bits `0x10000000000000`
- **Audit mode:** cmdlet option `AuditRemoteImageLoads`; audit events 7, enforcement events 8
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 5. Blocks loading attacker-hosted DLLs from network shares, a common remote code execution step.
- **Compatibility:** Applications that load plug-ins or modules from network locations break.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/defender-endpoint/evaluate-exploit-protection>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Block low integrity images

- **Id:** `LowLabelImages`
- **What it does:** Prevents loading images that carry a low integrity label, such as files written by sandboxed processes.
- **Exploit Protection XML:** `<ImageLoad BlockLowLabelImageLoads="true" />`; cmdlet option `BlockLowLabelImageLoads`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x300000000000000`, bits `0x100000000000000`
- **Audit mode:** cmdlet option `AuditLowLabelImageLoads`; audit events 5, enforcement events 6
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 4. Stops a compromised low-integrity process from planting a DLL that a higher-integrity process later loads.
- **Compatibility:** Files downloaded or written by sandboxed processes may fail to load.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/defender-endpoint/evaluate-exploit-protection>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Prefer System32 images

- **Id:** `PreferSystem32`
- **What it does:** Searches System32 before the application directory when loading DLLs by name.
- **Exploit Protection XML:** `<ImageLoad PreferSystem32="true" />`; cmdlet option `PreferSystem32`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x3000000000000000`, bits `0x1000000000000000`
- **Audit mode:** cmdlet option `AuditPreferSystem32`; audit events none, enforcement events none
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 2. Defeats DLL search-order hijacking of system DLL names from the application directory.
- **Compatibility:** Applications that deliberately ship private copies of system DLLs load the System32 copy instead. No Security-Mitigations audit event is documented for it.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Export address filtering (EAF)

- **Id:** `EAF`
- **What it does:** Guards export address table reads of ntdll, kernelbase and kernel32 from code that is not backed by an image.
- **Exploit Protection XML:** `<Payload EnableExportAddressFilter="true" />`; cmdlet option `EnableExportAddressFilter`
- **Creation attribute:** none; trials use a temporary per-image setting
- **Audit mode:** cmdlet option `AuditEnableExportAddressFilter`; audit events 13, enforcement events 14
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 3. Detects shellcode that resolves APIs by walking export tables. Microsoft lists it as deprecated in favor of ACG.
- **Compatibility:** Debuggers, sandboxes, DRM and anti-debugging software break, as do .NET Framework 2.0/3.5 applications. Per-image setting only, so Serra needs elevation to test it. Microsoft's table says audit is not available through the cmdlets, but the ProcessMitigations module shipped with Windows 11 accepts AuditEnableExportAddressFilter.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/defender-endpoint/enable-exploit-protection>
  - <https://learn.microsoft.com/en-us/powershell/module/processmitigations/set-processmitigation>

## Export address filtering plus (EAF+)

- **Id:** `EAFPlus`
- **What it does:** Extends EAF to more modules and also guards the MZ header page.
- **Exploit Protection XML:** `<Payload EnableExportAddressFilterPlus="true" />`; cmdlet option `EnableExportAddressFilterPlus`
- **Creation attribute:** none; trials use a temporary per-image setting
- **Audit mode:** cmdlet option `AuditEnableExportAddressFilterPlus`; audit events 15, enforcement events 16
- **Requires:** `EAF`
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 2. Widens EAF's coverage to commonly exploited modules. Deprecated alongside EAF.
- **Compatibility:** Same compatibility profile as EAF, over more modules. Per-image setting only.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/powershell/module/processmitigations/set-processmitigation>

## Import address filtering (IAF)

- **Id:** `IAF`
- **What it does:** Guards import address table entries of sensitive APIs.
- **Exploit Protection XML:** `<Payload EnableImportAddressFilter="true" />`; cmdlet option `EnableImportAddressFilter`
- **Creation attribute:** none; trials use a temporary per-image setting
- **Audit mode:** cmdlet option `AuditEnableImportAddressFilter`; audit events 17, enforcement events 18
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 2. Detects shellcode that finds APIs through the import table. Deprecated by Microsoft.
- **Compatibility:** Security software and compatibility shims that patch import tables break, as do .NET Framework 2.0/3.5 applications. Per-image setting only.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/defender-endpoint/enable-exploit-protection>

## Validate stack integrity (StackPivot)

- **Id:** `RopStackPivot`
- **What it does:** Checks that the stack pointer is inside the thread's stack when sensitive APIs are called.
- **Exploit Protection XML:** `<Payload EnableRopStackPivot="true" />`; cmdlet option `EnableRopStackPivot`
- **Creation attribute:** none; trials use a temporary per-image setting
- **Audit mode:** cmdlet option `AuditEnableRopStackPivot`; audit events 19, enforcement events 20
- **Conflicts with:** `ACG`
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 2. Detects ROP chains that pivot the stack to attacker-controlled memory. Deprecated by Microsoft in favor of ACG and shadow stacks.
- **Compatibility:** Microsoft documents the ROP checks as incompatible with ACG, so Serra never tests them together. Per-image setting only.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>

## Validate API invocation (CallerCheck)

- **Id:** `RopCallerCheck`
- **What it does:** Checks that sensitive APIs are invoked by a legitimate call instruction.
- **Exploit Protection XML:** `<Payload EnableRopCallerCheck="true" />`; cmdlet option `EnableRopCallerCheck`
- **Creation attribute:** none; trials use a temporary per-image setting
- **Audit mode:** cmdlet option `AuditEnableRopCallerCheck`; audit events 21, enforcement events 22
- **Conflicts with:** `ACG`
- **Minimum build:** 16299; **bitness:** 32-bit
- **Weight:** 2. Detects ROP gadgets that return into sensitive APIs. Deprecated by Microsoft.
- **Compatibility:** Incompatible with ACG. Microsoft documents SimExec as 32-bit only; Serra applies the same limit to CallerCheck because the two share an interception list and EMET shipped both for 32-bit processes. Per-image setting only.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>

## Simulate execution (SimExec)

- **Id:** `RopSimExec`
- **What it does:** Simulates the instructions that follow a sensitive API call to detect ROP gadgets.
- **Exploit Protection XML:** `<Payload EnableRopSimExec="true" />`; cmdlet option `EnableRopSimExec`
- **Creation attribute:** none; trials use a temporary per-image setting
- **Audit mode:** cmdlet option `AuditEnableRopSimExec`; audit events 23, enforcement events 24
- **Conflicts with:** `ACG`
- **Minimum build:** 16299; **bitness:** 32-bit
- **Weight:** 2. Detects ROP chains that return into sensitive APIs. Deprecated by Microsoft.
- **Compatibility:** Incompatible with ACG and documented as 32-bit only. Per-image setting only.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>

## Validate exception chains (SEHOP)

- **Id:** `SEHOP`
- **What it does:** Validates the integrity of the structured exception handler chain before dispatching an exception.
- **Exploit Protection XML:** `<SEHOP Enable="true" />`; cmdlet option `SEHOP`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x4`, bits `0x4`
- **Audit mode:** cmdlet option `AuditSEHOP`; audit events none, enforcement events none
- **Minimum build:** 16299; **bitness:** 32-bit
- **Weight:** 4. Defeats structured exception handler overwrite exploits in 32-bit processes.
- **Compatibility:** Rare compatibility issues. Only configurable for 32-bit (x86) images; 64-bit code uses table-based exception handling. No Security-Mitigations audit event is documented for it.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Validate heap integrity

- **Id:** `HeapTerminate`
- **What it does:** Terminates the process when heap corruption is detected.
- **Exploit Protection XML:** `<Heap TerminateOnError="true" />`; cmdlet option `TerminateOnError`
- **Creation attribute:** MitigationPolicy, word 0, mask `0x3000`, bits `0x1000`
- **Audit mode:** none
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 3. Prevents an exploit from continuing after corrupting heap metadata.
- **Compatibility:** Already on by default for 64-bit applications and for 32-bit applications that target Windows Vista or later.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Do not allow child processes

- **Id:** `ChildProcess`
- **What it does:** Prevents the process from creating child processes.
- **Exploit Protection XML:** `<ChildProcess DisallowChildProcessCreation="true" />`; cmdlet option `DisallowChildProcessCreation`
- **Creation attribute:** ChildProcessPolicy, word 0, mask `0x1`, bits `0x1`
- **Audit mode:** cmdlet option `AuditChildProcess`; audit events 3, enforcement events 4
- **Minimum build:** 16299; **bitness:** 32/64-bit
- **Weight:** 8. Breaks the most common post-exploitation step: launching a shell, script host or downloader.
- **Compatibility:** Anything that launches another program breaks, including hyperlinks that open the default browser.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection>
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/defender-endpoint/evaluate-exploit-protection>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Hardware-enforced stack protection

- **Id:** `ShadowStack`
- **What it does:** Uses CPU shadow stacks (Intel CET or AMD shadow stacks) to verify return addresses in modules marked compatible.
- **Exploit Protection XML:** `<UserShadowStack UserShadowStack="true" />`; cmdlet option `UserShadowStack`
- **Creation attribute:** MitigationPolicy, word 1, mask `0x30000000`, bits `0x10000000`
- **Audit mode:** cmdlet option `AuditUserShadowStack` or the creation audit attribute; audit events 25, enforcement events 26
- **Minimum build:** 19041; **bitness:** 64-bit; **hardware:** CPU shadow stack support
- **Weight:** 8. Hardware backward-edge control-flow integrity that defeats return-oriented programming.
- **Compatibility:** Requires a CPU with shadow stack support and a 64-bit process. In compatible mode, only modules built with /CETCOMPAT are enforced.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/cpp/build/reference/cetcompat>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

## Hardware-enforced stack protection: strict mode

- **Id:** `ShadowStackStrict`
- **What it does:** Enforces shadow stacks for all modules, not only those marked /CETCOMPAT.
- **Exploit Protection XML:** `<UserShadowStack UserShadowStackStrictMode="true" />`; cmdlet option `UserShadowStackStrictMode`
- **Creation attribute:** MitigationPolicy, word 1, mask `0x30000000`, bits `0x30000000`
- **Audit mode:** none; enforcement events 26
- **Requires:** `ShadowStack`
- **Minimum build:** 19041; **bitness:** 64-bit; **hardware:** CPU shadow stack support
- **Weight:** 4. Removes the exemption for modules that were not built CET-compatible.
- **Compatibility:** Any module that manipulates return addresses (some packers, protectors and older JITs) terminates the process.
- **Sources:**
  - <https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference>
  - <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute>

