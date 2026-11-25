# Policy export, apply, rollback and fleet merge

## Export

`serra export --out policy.xml` writes Microsoft's Exploit Protection XML for the proven configuration of every searched application (or the ones named with `--apps`). This is the format `Set-ProcessMitigation -PolicyFilePath` imports and `Get-ProcessMitigation -RegistryConfigFilePath` exports:

```xml
<?xml version="1.0" encoding="UTF-8"?>
<MitigationPolicy>
  <AppConfig Executable="ann-jit.exe">
    <ASLR BottomUp="true" ForceRelocateImages="true" HighEntropy="true" RequireInfo="true" />
    <StrictHandle Enable="true" />
    <ControlFlowGuard Enable="true" StrictControlFlowGuard="true" SuppressExports="true" />
    <ChildProcess Audit="false" DisallowChildProcessCreation="true" />
  </AppConfig>
</MitigationPolicy>
```

For each element that contains an enabled mitigation, Serra writes every mitigation attribute in that element with an explicit `true` or `false`. It also writes the element's audit attributes and weakening options (`AllowThreadsToOptOut`, `AllowStoreSignedBinaries`, `EmulateAtlThunks` and so on) as `false`, so an imported policy cannot inherit a weaker option from the machine. Applications with nothing proven are left out. Serra never writes `SystemConfig`.

Deploy the file with:

- `serra apply` (below), or `Set-ProcessMitigation -PolicyFilePath policy.xml`;
- Intune: Endpoint security > Attack surface reduction > Exploit Protection profile, "Exploit protection settings";
- Group Policy: Computer Configuration > Administrative Templates > Windows Components > Microsoft Defender Exploit Guard > Exploit Protection > "Use a common set of exploit protection settings";
- MDM: the `./Device/Vendor/MSFT/Policy/Config/ExploitGuard/ExploitProtectionSettings` CSP.

Microsoft notes that settings deployed through Group Policy or MDM are not removed automatically when the policy stops applying.

### Validation

- Unit tests round-trip every catalog mitigation through write and parse, and parse a file in the shape the Windows exporter produces.
- An integration test runs `Set-ProcessMitigation -IsValid` on a generated policy. It also exports this machine's registry configuration with `Get-ProcessMitigation`, then parses it, rewrites it and compares.
- The elevated integration test imports a generated policy with `Set-ProcessMitigation` and exports it with `Get-ProcessMitigation`. It then checks that every application comes back with exactly the mitigations Serra wrote, and rolls back.

## Apply

`serra apply policy.xml` (elevated):

1. Parses the policy. It refuses `SystemConfig` and validates every `Executable` as a plain image file name.
2. Snapshots each image's key under `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options`: every value byte for byte, plus every subkey.
3. Writes a backup folder in `%ProgramData%\Serra\backups\<id>\` containing:
   - `snapshots.json`: the raw values;
   - `before.xml`: the `Get-ProcessMitigation -RegistryConfigFilePath` export, for people;
   - `policy.xml`: a copy of the applied policy.
4. Journals the operation as Pending, with the snapshots as the restore target.
5. Runs `Set-ProcessMitigation -PolicyFilePath`. If the import fails, the snapshots are restored at once.
6. Marks the journal entry Completed.

## Rollback

`serra rollback` restores the snapshots of the latest completed apply that has not been rolled back; `--id` names a different one. For each image it deletes the current key tree and recreates the captured one, or leaves no key if there was none. This makes the result exact rather than approximate: values Serra never touched are restored too. The rollback itself is journaled, so an interrupted rollback finishes on the next start.

## Fleet merge

`serra fleet merge a.json b.json c.json --policy merged.xml` groups the search results by image name and keeps the mitigations that every machine enabled, minus sub-options whose parent did not survive. For every mitigation that some machine enabled but the merged policy does not include, it lists the machine that held it back, with that machine's status and last piece of evidence. `--out merged.json` saves the full merge result.
