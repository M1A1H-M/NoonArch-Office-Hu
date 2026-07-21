# V4 verification

## Automated suite

```powershell
dotnet run --project tests\OfficePilot.Tests\OfficePilot.Tests.csproj --configuration Release
```

Verified on 21 July 2026: **14 passed, 0 failed**.

The tests cover:

1. Separate basement, ground, non-typical, and typical pricing rates.
2. Configurable currency with unchanged arithmetic.
3. Safe project-root containment.
4. Closed DXF geometry.
5. Exact six-vertex judge-PDF extraction that ignores a deliberately wrong intake land area.
6. Incomplete intakes staying visible without starting.
7. Independent ClickUp/CAD branches continuing at a manual contract checkpoint.
8. The original `Land Boundaries.pdf` being copied into the project workspace.
9. Approval resuming dependent work.
10. ClickUp task-id idempotency.
11. Backlog age applying approval only to old submissions.
12. Administrator pause, continue, and stop controls.
13. Retry reopening only descendants skipped by the failed action.
14. Hashed and persisted administrator credentials.

The modified ClickUp Control Center retains its own Tool 1, Tool 2, Tool 3, and HTTP integration tests:

```powershell
cd "D:\Folder accessed by AI\GPT\ClickUp\New App"
npm test
```

## Fresh judge smoke test

Verified on 21 July 2026 against a newly published self-contained Windows directory with no existing `App_Data`:

1. `/api/health`: `healthy`, service `NoonArch Office Hub`, mode `Demo`.
2. First-run administrator setup: passed.
3. Workflow: `Completed`, 10/10 actions completed.
4. Pricing: SAR 61,800.00 subtotal + SAR 9,270.00 VAT = SAR 71,070.00.
5. Boundary: six PDF-derived vertices and 1,321.5 m² polygon area; the 600 m² pricing field was not used for CAD.
6. `00_Intake/Land Boundaries.pdf`: exact SHA-256 match to the submitted PDF.
7. Professional DOCX: present with no unresolved client, total, or project-code placeholder.
8. Smoke-test state and logs were removed after verification, restoring a clean first-run release.

The check is reproducible with `scripts/Test-V4Release.ps1`.

Live third-party writes are tested separately through each connector’s health check and a user-authorized live intake. The self-contained judge test deliberately makes no external changes.
