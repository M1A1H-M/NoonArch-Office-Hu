# NoonArch Office Hub

NoonArch Office Hub turns one project intake into an accountable office workflow: price calculation, a numbered and stamped agreement, a governed project folder, ClickUp scheduling, land-boundary CAD preparation, client delivery, and an administrator record.

## Naming clarification

**NoonArch Office Hub** is the current product and submission name. Some source paths and compatibility identifiers still use the earlier internal codename `OfficePilot`, including the `OfficePilot.Api` .NET assembly and namespace, the `OfficePilot` configuration section, local connector routes such as `/api/officepilot/*`, and a few test or template filenames. These identifiers were deliberately preserved after the public rename so the tested Contracts, ClickUp, AutoCAD, configuration, and judge-build integrations would not be destabilized immediately before submission. They do not identify a separate product or third-party dependency; all user-facing branding and documentation refer to NoonArch Office Hub.

It is built for professional offices where “done” means files exist, systems were updated, approvals were respected, and every result can be inspected—not merely that a chat said the work was done.

## What makes it different from chat

A prompt can describe a workflow. NoonArch Office Hub owns the workflow state.

- Each submission has an idempotency key, status, timestamps, attempts, artifacts, and audit history.
- Every action is independently configurable as **Automatic**, **Manual**, or **Disabled**.
- Manual or failed actions block only their dependants; unrelated branches continue.
- An administrator can pause, continue, stop, approve, reject, or retry a possible project.
- Old ClickUp submissions require approval after a configurable backlog window; new submissions follow the current policies immediately.
- Live side effects are performed only through narrow, administrator-configured connectors.

## Two-minute judge path

The packaged Windows build runs locally without API credits or third-party accounts.

1. Extract `NoonArch-Office-Hub-win-x64.zip`.
2. Double-click `Start-NoonArch-Office-Hub.cmd` and open <http://127.0.0.1:5274>.
3. On first launch, create a local administrator username and a password of at least 10 characters.
4. Open **New intake**, select **Fill judge demo**, then **Receive & orchestrate**.
5. Open the completed project and inspect the ten actions and their downloadable evidence.

The sample run produces a professional DOCX contract, contract PDFs, immutable pricing JSON, ClickUp planning evidence, exact six-segment DXF/PDF boundary evidence, EML messages, and the original `Land Boundaries.pdf` inside the project’s `00_Intake` folder.

Demo mode never writes to ClickUp, sends email, or claims that an external service accepted a request.

## Run from source

Requirements: Windows, .NET 8 SDK, and Node.js 20 or later.

```powershell
cd frontend
npm install
npm run build
cd ..
dotnet run --project tests\OfficePilot.Tests\OfficePilot.Tests.csproj --configuration Release
.\Start-NoonArch-Office-Hub.ps1
```

The app binds to `127.0.0.1:5274` by default.

## Intake contract

The built-in form, generic webhook, and ClickUp form normalize to the same English fields:

| Field | Required | Meaning |
|---|---:|---|
| Project Name | Yes | Intake and ClickUp project name |
| Client Name | Yes | Organization or individual named in the contract |
| Contact Name | No | Delivery contact |
| Contact Email | Yes | Contract recipient |
| Contact Phone | No | Contract reference |
| Project Type | Yes | Such as Residential Villa |
| Project Location | Yes | Site location |
| Services Required | Yes | One or more services |
| Land Area (m²) | Yes | Used for price calculation only |
| Basement Floors | Yes | Floor count; zero allowed |
| Ground Floors | Yes | Floor count |
| Non-Typical Floors | Yes | Unique-layout floor count |
| Typical Floors | Yes | Repeated-layout floor count |
| Contract Duration (working days) | Yes | Sunday–Thursday delivery duration |
| Project Notes | No | Constraints or instructions |
| Land Boundaries | Yes | Original PDF used for the CAD branch |

`GET /api/intake-schema` returns the mapping. The ClickUp poller checks every three seconds and uses the ClickUp task ID as the idempotency key.

## Pricing

Rates, VAT, and currency are administrator settings; the client never supplies them.

```text
Basement price    = Land area × Basement floors    × Basement rate
Ground price      = Land area × Ground floors      × Ground rate
Non-typical price = Land area × Non-typical floors × Non-typical rate
Typical price     = Land area × Typical floors     × Typical rate

Subtotal       = sum of the four prices
VAT amount     = Subtotal × VAT percent
Contract total = Subtotal + VAT amount
```

NoonArch Office Hub stores an immutable pricing snapshot with the intake. The contract contains only the subtotal, VAT amount, and final total—not internal floor-rate details.

## Workflow

| # | Action | Depends on |
|---:|---|---|
| 1 | Validate intake | — |
| 2 | Calculate contract price | Validate |
| 3 | Generate contract and obtain the Contracts API project code | Pricing |
| 4 | Create the project workspace and retain `Land Boundaries.pdf` | Contract |
| 5 | Create stamped PDF | Contract |
| 6 | Email contract to client | Stamped PDF |
| 7 | Create and schedule ClickUp project from today | Contract |
| 8 | Interpret land boundary | Contract |
| 9 | Draw land boundary | Interpretation |
| 10 | Email administrator summary | Client email + ClickUp + CAD |

The Contracts API owns the authoritative `R-xxxxx` project code. That code becomes the project-folder name and the exact ClickUp List name.

## CAD truth and safety

Land area is never used to invent or scale CAD geometry.

- The judge PDF contains a visible vector boundary, six distances/bearings, and a matching controlled survey manifest. V4 reads all six metric vertices exactly.
- For suitable external vector PDFs, the local extractor selects the closed boundary and validates scale from survey measurements using local Windows OCR.
- If exact local validation fails, V4 stops safely. It does not draw a rectangle or guess missing lines.
- A configured **prepared GPT-5.6 chat** provides the no-API-credit handoff: V4 first verifies AutoCAD and its authenticated local agent, emails the administrator the project number, chat link, folders, and original PDF, then waits for a non-empty DWG or DXF in the project’s drawing folder.

A normal shared ChatGPT link cannot access a local drive by itself. The prepared chat must be used in an environment that has the authorized project-folder/AutoCAD connection, or the administrator must save its reviewed result into the folder shown in the email.

All CAD output requires professional review before permit or construction use.

## Live connectors

- **Contracts:** authenticated local REST API plus its Word/PDF worker. The active V4 template is `D:\Folder accessed by AI\GPT\Contracts\Template\R_Hackathon.docx`.
- **ClickUp Control Center:** loopback bridge at `http://127.0.0.1:4177`; reuses the existing `R Projects` profile and date-adjustment tool without exposing the ClickUp token to NoonArch Office Hub.
- **NoonArch AutoCAD Agent:** loopback API at `http://127.0.0.1:52124` using `X-NoonArch-Key` and allowed output roots.
- **Namecheap email:** authenticated SMTP with STARTTLS, normally port 587.

Connector secrets are entered only in the local admin interface, encrypted with ASP.NET Core Data Protection, and never returned to the browser.

## Codex and GPT-5.6

Codex was the engineering workspace for architecture, implementation, connector adaptation, debugging, tests, document generation, release verification, and submission materials. The project’s GPT-5.6 role is the prepared land-survey reasoning conversation used when deterministic local extraction cannot validate a difficult boundary document. The judge demo stays reproducible without an API key.

This is intentional separation: GPT-5.6 reasons about an ambiguous engineering document; deterministic server code controls permissions, pricing, side effects, files, retries, and evidence.

## New work and existing tools

NoonArch Office Hub is the new orchestration product. It integrates three pre-existing local tools—Contracts, ClickUp Control Center, and NoonArch AutoCAD Agent—through bounded adapters. The repository does not pretend those existing tools were created during Build Week. See [docs/NEW_WORK_EVIDENCE.md](docs/NEW_WORK_EVIDENCE.md).

## Verification

```powershell
dotnet run --project tests\OfficePilot.Tests\OfficePilot.Tests.csproj --configuration Release
```

Current result: **14 passed, 0 failed**. Coverage includes pricing, currency, path containment, exact PDF geometry independent of land area, closed DXF output, incomplete intakes, branch independence, project-folder PDF retention, approval continuation, ClickUp idempotency and backlog approval, pause/continue/stop, dependency-aware retry, and hashed administrator credentials.

See [testing](docs/TESTING.md), [architecture](docs/ARCHITECTURE.md), [security](docs/SECURITY.md), the [demo script](docs/DEMO_SCRIPT.md), and the [submission checklist](docs/SUBMISSION_CHECKLIST.md).

## License

MIT. Third-party and pre-existing-tool boundaries are documented in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
