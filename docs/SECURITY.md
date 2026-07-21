# Security model

## Local judge boundary

NoonArch Office Hub binds to `127.0.0.1` and starts in Demo mode. First launch requires creation of a local administrator account; later API and interface requests require its encrypted authentication cookie.

The administrator password is salted and hashed with PBKDF2-SHA256. Connector passwords and keys use ASP.NET Core Data Protection. Plain-text secrets, protected values, and live `App_Data` are excluded from the judge and repository packages.

Do not expose this local single-organization build directly to the internet. A production deployment should add organization identity, roles, TLS termination, CSRF protection, database controls, rate limits, monitoring, and recovery procedures.

## Side-effect controls

- Every connector is registered in server code and can be enabled/disabled independently.
- Demo adapters create inspectable local evidence and make no third-party write.
- Every workflow action is Automatic, Manual, or Disabled.
- Automatic mode authorizes immediate side effects only for enabled Live connectors.
- Pause, continue, stop, approve, reject, and dependency-aware retry are administrator actions recorded in the audit log.
- ClickUp task IDs and connector request IDs reduce duplicate work.

## CAD controls

- The intake land-area field is pricing data only; it never defines CAD shape or scale.
- Local extraction must validate an ordered closed vector boundary and metric measurements.
- When validation fails, V4 stops; it does not guess missing lines or create an area-based rectangle.
- The prepared GPT handoff verifies AutoCAD and the authenticated local agent before sending email.
- A result is accepted only when a non-empty DWG or DXF appears in the governed drawing folder.
- Professional review remains mandatory before statutory or construction use.

## Data and paths

- Project paths are sanitized, resolved, and checked for containment below `ProjectsRoot`.
- The original boundary attachment is copied to the canonical `00_Intake/Land Boundaries.pdf` path.
- Uploads are size-limited and processed as data, never executed.
- `App_Data`, build outputs, logs, browser profiles, and backups are excluded from uploads.

## Email and contract truthfulness

- Demo mode creates EML and receipt evidence but sends nothing.
- Live email uses the configured SMTP mailbox with STARTTLS.
- The office authorization stamp proves issuance by the consultant; it does not claim that the client signed or accepted the contract.
- Failure notifications go to the administrator. The client contract is sent only after the stamped-PDF action completes.

Before Live mode, the administrator must confirm connector destinations, pricing, VAT, currency, contract terms, stamp authority, recipients, AutoCAD roots, and automation policies.
