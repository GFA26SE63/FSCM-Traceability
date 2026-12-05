# Factory Transport Implementation Plan

> Execute inline with test-driven-development and review before merging.

**Goal:** Define drivers/vehicles once and select them consistently for every factory dispatch.

**Architecture:** Factory transport entities and service share the existing factory database and Admin authorization. Dispatch resolution snapshots master data while preserving historic notes.

**Tech stack:** .NET 10, EF Core/PostgreSQL, existing plain JavaScript UI.

**Spec:** ../specs/2026-12-05-factory-transport-design.md

## Tasks

- [x] Add a failing model regression and service workflow coverage.
- [x] Add transport catalog, validation, migration and Admin endpoints.
- [x] Resolve IDs for all dispatch paths; preserve split replay and snapshots.
- [x] Add Master Data forms/tables and shared active transport selectors.
- [x] Verify database workflows, existing tests, browser states and independent review.
- [ ] Merge the reviewed change through a develop PR.

## Review focus

Duplicate normalized identities, stale inactive selections, historical snapshots, split retry after deactivation, empty or failed catalog lookup.

## Verification evidence

- The initial model regression failed because dispatch master references did not exist; it now passes.
- 34 Node checks pass, including catalog filtering, raw-text rejection, create/edit payloads, validation display and failed-lookup retry. The retry check exposed and fixed a nested busy-handler issue.
- Two .NET checks pass with PostgreSQL enabled: model compatibility and an isolated workflow covering schema upgrade with an existing note, duplicate/invalid identities, active selection, both dispatch APIs, replacement split replay after deactivation and immutable snapshots.
- Release build/tests and application publish pass without warnings.
- Browser verification used the actual HTML/CSS/JavaScript against a local mock API: added a driver, selected it on issuance, confirmed inactive vehicle exclusion, checked desktop and narrow-screen layout and found no console errors. Real database workflows were verified separately.
- Independent code review returned no must-fix findings.
