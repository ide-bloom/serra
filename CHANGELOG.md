# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.1.0] - 2026-11-24

### Added

- Data-driven mitigation catalog (`catalog/mitigations.json`) with 29 entries covering Microsoft's Exploit Protection table and hardware-enforced stack protection, each with creation-attribute bits, audit events, requirements, conflicts, minimum build, weight, rationale, compatibility notes and Microsoft sources.
- Trial launcher that applies mitigations through process-creation attributes inside a job object, with process-tree tracking, timeouts and crash capture.
- Temporary per-image trial settings through `Set-ProcessMitigation`, protected by a crash-safe journal with automatic recovery at startup.
- Console and UI Automation workloads (YAML), recording, baselines with oracles and flake rates, and screenshot checkpoints with perceptual hashing.
- Search: audit prediction, delta debugging with interaction handling, minimization, flake control with a Fisher exact test, a time budget and full evidence chains.
- HTML and JSON reports with a weighted hardening score.
- Exploit Protection XML export, journaled apply with backups, exact rollback, and fleet merge.
- `serra` CLI (Native AOT) with `catalog`, `record`, `edit`, `baseline`, `search`, `report`, `export`, `apply`, `rollback`, `fleet merge` and `doctor`.
- WPF desktop app with the Fluent theme.
- C++ test applications with known incompatibilities, and unit and integration tests.

[Unreleased]: https://github.com/ide-bloom/serra/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/ide-bloom/serra/releases/tag/v0.1.0
