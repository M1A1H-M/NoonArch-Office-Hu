# NoonArch Office Hub architecture

## Runtime topology

```mermaid
flowchart LR
  CU[ClickUp New Project form] --> Bridge[Local ClickUp bridge]
  Form[Built-in form or webhook] --> API[NoonArch Office Hub API]
  Bridge --> API
  API --> Store[(Intakes, audit, artifacts)]
  API --> DAG[Dependency-aware orchestrator]
  DAG --> Price[Floor-type pricing]
  DAG --> Contracts[Existing Contracts API]
  DAG --> Project[Governed project folder]
  DAG --> ClickUp[Existing R Projects creator]
  DAG --> Local[Exact local PDF extraction]
  Local --> CAD[DXF or AutoCAD agent]
  DAG --> GPT[Prepared GPT-5.6 handoff]
  GPT --> CAD
  DAG --> SMTP[Namecheap SMTP]
```

## Dependency graph

```mermaid
flowchart TD
  V[Validate intake] --> P[Calculate price]
  P --> G[Generate contract and R-code]
  G --> F[Create project workspace]
  G --> S[Collect stamped PDF]
  G --> C[Create ClickUp project]
  G --> I[Interpret land boundary]
  S --> E[Email client]
  I --> D[Draw CAD boundary]
  E --> A[Email administrator summary]
  C --> A
  D --> A
```

Every work item stores its policy, status, attempts, timestamps, result, detail, artifacts, and approval evidence. A manual checkpoint blocks only descendants of that action.

## CAD decision

```mermaid
flowchart TD
  PDF[Original Land Boundaries PDF] --> Exact{Exact local validation?}
  Exact -->|Yes| Geometry[Ordered metric vertices]
  Exact -->|No| Handoff{Prepared GPT chat configured?}
  Handoff -->|No| Stop[Stop safely; never use land area as geometry]
  Handoff -->|Yes| Ready[Verify AutoCAD and agent authentication]
  Ready --> Mail[Email project number, link, folders, and PDF]
  Mail --> Result[Wait for reviewed DWG or DXF]
  Geometry --> CAD[Generate DXF / send validated batch]
  Result --> CAD
```

The sample PDF includes a controlled metric manifest that matches its visible six-segment vector drawing. Real vector PDFs use closed-path extraction plus local OCR measurement validation. Other documents use the prepared GPT-5.6 handoff.

## Integration boundaries

- **Contracts:** authenticated local REST API. It reserves the authoritative `R-xxxxx`, fills the Word content controls, queues the PDF worker, and returns the stamped PDF.
- **ClickUp:** a loopback bridge inside the existing Control Center owns the token, `R Projects` profile, and scheduler.
- **AutoCAD:** a loopback agent accepts an authenticated and restricted drawing batch, starts AutoCAD when configured, and writes only under allowed roots.
- **Email:** authenticated SMTP over STARTTLS; Demo mode creates EML evidence without delivery.
- **GPT-5.6:** a prepared chat handles difficult survey interpretation. It never receives business-system passwords and does not choose action policies.

## Idempotency and persistence

- Intake identity is `(Source, ExternalId)`; ClickUp uses its task ID.
- The ClickUp bridge persists Office Hub request IDs to prevent duplicate project creation.
- Completed actions are not replayed on retry.
- A retry reopens only the failed action and descendants skipped because of that failure.
- Runtime state is stored under `App_Data`; project evidence is stored under the configured `ProjectsRoot`.

## Project folder

```text
R-xxxxx/
  00_Intake/          Intake JSON and original Land Boundaries.pdf
  01_Admin/
  02_Contracts/       DOCX and PDF agreements
  03_Drawings/        Boundary JSON, DXF, PDF, and optional DWG
  04_ClickUp/         Project-plan evidence
  05_Correspondence/  EML and delivery receipts
  06_Audit/
```
