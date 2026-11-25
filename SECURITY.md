# Security policy

## Reporting a vulnerability

Please report vulnerabilities privately through [GitHub security advisories](https://github.com/ide-bloom/serra/security/advisories/new). Do not open a public issue.

Include what you found, how to reproduce it, and the impact you expect. We aim to acknowledge reports within five working days and to agree on a disclosure date with you.

## Supported versions

Security fixes go into the latest release.

## Scope

Serra changes machine-wide settings when it runs elevated (Image File Execution Options, through the documented ProcessMitigations cmdlets) and runs the programs you point it at. Reports we are particularly interested in:

- ways for a workload, policy file, search result or catalog file to make Serra change settings for images it was not asked to touch, or to write system-wide settings;
- ways to get commands executed through the PowerShell invocation;
- journal or rollback failures that leave settings behind;
- an exported policy that is weaker than the evidence supports.

Serra's own test applications intentionally do things mitigations block (generating code, loading unsigned DLLs); that is not a vulnerability.
