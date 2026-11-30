# Pipeline Builder

A self-hosted tool for building linear data pipelines with React and Blockly, then running immutable JSON definition snapshots in .NET.

```text
frontend/    React + TypeScript + Vite; Vitest tests
backend/     .NET 10; Presentation / Application / Domain / Infrastructure
data/input/  Existing server CSV files (sample included)
data/output/ Completed Parquet files (ignored by Git)
```

## Run locally

Requires Docker with its daemon running. Compose builds and starts the frontend, API, application PostgreSQL, a separate seeded demo PostgreSQL source, a sample JSON API, and the local Papercut SMTP inbox. Excel support uses the MIT-licensed ExcelReader.NET library. From this directory:

```powershell
docker compose up -d --build --wait
# First installation only: prompts for email and a hidden password, then exits.
docker compose run --rm backend --create-admin
```

- Home: <http://localhost:5173>
- Pipelines: <http://localhost:5173/?page=pipelines>
- New pipeline designer: <http://localhost:5173/?page=designer>
- API / Swagger: <http://localhost:5173/swagger/> (also <http://localhost:5050/swagger>)
- Liveness: <http://localhost:5050/health/live>
- Readiness (PostgreSQL and worker): <http://localhost:5050/health/ready>
- TickerQ dashboard (Development only): <http://localhost:5050/tickerq-dashboard>
- Execution history: <http://localhost:5173/?page=logs>
- Local email inbox (account activation and password reset): <http://localhost:8080>

On the Pipelines page, **New pipeline** opens a chooser for an empty canvas or an editable starter template. Templates stay unsaved until **Save**. Examples include PostgreSQL sales grouped by region, PostgreSQL orders enriched from `data/input/regions.csv`, inventory grouped from `data/input/inventory.xlsx`, and open orders fetched from the internal sample API then enriched from `data/input/territories.csv`. The two demo data services are internal to Compose; only their exact service hostnames are allowlisted for backend connections.

To stop containers without deleting PostgreSQL or data-protection keys, run `docker compose down`. To run the backend and frontend directly for source hot reload, stop their containers first with `docker compose stop backend frontend`, then use the .NET 10 SDK and Node 24.

The application uses local accounts and role-based authorization by default in every environment. The first administrator is created with the one-time `--create-admin` command above; later accounts are managed from **Accounts** by an administrator. New accounts receive an activation link by email and cannot sign in until the link is confirmed. Activation and password-reset emails are stored in a PostgreSQL outbox and sent asynchronously with exponential retries, so temporary SMTP outages do not lose queued mail. Delivery is at-least-once: an SMTP acceptance followed by a process failure before the sent marker can result in a duplicate. Existing accounts remain active after upgrade. All signed-in users can change their password from the account menu; the current password is required. Forgotten-password links use expiring, single-use ASP.NET Core Identity tokens and SMTP. The local Compose stack provides Papercut SMTP at <http://localhost:8080> (SMTP `localhost:2525`); set `Email:SmtpHost`, `Email:SmtpPort`, `Email:From`, and `Email:FrontendUrl` for other deployments. SMTP TLS defaults on outside Development; override `Email:EnableSsl` only when provider requires it. Optional `Email:Username` and `Email:Password` must come from a secret manager. The operator reset command remains available as a fallback. There is no public registration or default password. Optional JWT authentication can be enabled with `Authentication:Mode=Jwt`, `Authentication:Authority`, `Authentication:Audience`, and `Authentication:RoleClaimType`. Development Swagger accepts local account email and password through its **Authorize** dialog; JWT mode uses Bearer tokens. In local-cookie browser mode, the frontend handles CSRF automatically. Development on loopback may use HTTP; deployments outside Development require HTTPS and always set the session and CSRF cookies `Secure`.

The connection string is local development configuration, not a production credential. Alternatively configure `ConnectionStrings:Pipelines` with `dotnet user-secrets` in the Presentation project. Do not commit credentials.

If the Volta npm PowerShell launcher is broken, invoke the installed `npm-cli.js` using `node`; this is an environment issue, not a project requirement.

## Try it

1. Open the pipeline list and choose the **+** icon to create a pipeline. The initial canvas reads `customers.csv`, keeps adults, and writes `customers.parquet`.
2. Select CSV to edit its schema or discover types from up to 100 records.
3. Use the Blockly toolbox to drag processing blocks into the chain. Configure maps, filters and validation rules in the properties panel. **Group & aggregate** selects key columns and Count/Sum/Min/Max outputs; **Lookup** enriches rows from a CSV in the server input directory. Switch the canvas to **Pipeline JSON** with the code icon above it to inspect the read-only definition and environment values; switch back with the blocks icon. This preview can contain sensitive values.
4. Configure named environments in the collapsible **Environments** panel below the canvas (it opens automatically when something needs fixing): add environments and `NAME = value` variables with the + icons, or tick **Edit as JSON (advanced)** to edit the same data as JSON. Variable names must start with a letter or underscore. Invalid entries are flagged and block saving. `${INPUT_FILE}` and `${OUTPUT_FILE}` resolve using the selected environment. `${CURRENT_ENVIRONMENT}` always resolves to the selected environment name, even if a variable with that name is configured; it is also available as an environment text expression.
   To define a pipeline variable, use Blockly's **Variables** category: create a variable, connect a text expression to its **set** block, and use its getter in a path. Assign each variable only once; values are resolved when the run is queued. Use an environment variable block named `CURRENT_ENVIRONMENT` to insert the selected environment name into a text expression.
5. Validate, then **Save & run**. The completed sample has 3 input records and 2 output records.
6. Return to the pipeline list with the list icon. The pencil icon opens a saved pipeline directly in the designer, restoring its workspace and revision automatically. Existing bookmarked pipeline URLs still work.
7. Change the output filename before running again. Existing destinations are never overwritten.
8. Use **Import pipeline from JSON** on the pipeline list to import one JSON file, or the row's export icon to download a saved pipeline. Import always creates a new pipeline; name conflicts get an `(imported)` suffix. The designer also exports saved pipelines; save changes first. JSON includes environment values, so treat exported files as sensitive. Schedules, run history, IDs, and revisions are not included. A definition-only JSON file is also accepted and gets an automatically laid-out Blockly canvas. Each pipeline row has icons to run its saved revision (using the selected environment), view its execution logs, delete it, and open the designer. Hover over an icon for its hint; every icon has an accessible label.
9. Execution logs are scoped to the selected pipeline, newest first (25 per page). Successful runs show **OK** and row counts in green; failures show **Failure**, the reason, and the failing block in red. Use the refresh icon for updates. Save editor changes before leaving the designer.
10. Deletion requires confirmation and is blocked while executions are queued/running. It removes the pipeline from the list, the designer and any schedules, but preserves execution history, snapshots, and all generated files. There is no restore/purge interface in the POC.
11. Open **Schedules** with the clock icon on the pipeline list. Give a schedule a unique alias (letters, digits, `-`, `_`; case-insensitive) and choose every few minutes, hourly, daily, weekly or monthly — or tick **Edit cron expression directly** for any five-field cron expression. The editor shows a plain-language summary, the generated cron expression, and the next five run times in your local time. Schedule times are **UTC**.
12. Use a pipeline row's clock icon to add it to a schedule by alias and tick the environments the scheduled runs use. The same pipeline can run on one schedule in several environments (for example Schedule A → Job 1 in `dev` and in `test`), may belong to several schedules, and a schedule can trigger many pipelines. Unticking an environment removes only that one. Scheduled runs appear in the execution logs as `Trigger: Scheduled: <alias>`.

Paths are relative to the configured backend input/output roots, not the browser filesystem. Absolute paths are allowed only within those roots. Configure roots via `Files:InputRoot` / `Files:OutputRoot`. Symlinks and reparse points are rejected; the data directories must be controlled by a trusted server administrator.

## Contracts and behavior

- Versioned controller API: `/api/v1/pipelines` (including `POST /api/v1/pipelines/import`), `/api/v1/schemas/discover`, `/api/v1/runs`, `/api/v1/schedules`.
- Authorization is enforced by the API: viewers can list pipelines, schedules and run history; operators can read pipeline definitions, validate, edit, discover schemas, execute and cancel; administrators can also delete pipelines, manage schedules and accounts. JSON exports include environment values and are therefore operator-only.
- Pipeline JSON imports are limited to 1 MiB and validate the Blockly workspace against the executable definition. A mismatched workspace is rejected; definition-only JSON is rebuilt into Blockly blocks. Imports always create a new pipeline.
- Schedules: `GET /api/v1/schedules`, `PUT/DELETE /api/v1/schedules/{id}` (optimistic revision), `POST /api/v1/schedules/preview`, and `PUT/DELETE /api/v1/schedules/by-alias/{alias}/pipelines/{pipelineId}/environments/{environment}` (one association per pipeline and environment; adding an existing one is a no-op). Cron expressions are validated server-side with the same five-field parser TickerQ uses; the UI's checks are for convenience only.
- Each enabled schedule with at least one pipeline is registered as one TickerQ cron ticker (visible in the TickerQ dashboard). Editing, disabling, attaching or detaching updates that registration. PostgreSQL is the source of truth: TickerQ storage is in-memory, so registrations are rebuilt at startup and runs missed while the server was offline are not replayed.
- When a schedule fires, each attached pipeline's **current saved revision** is queued with an immutable snapshot for its chosen environment. A pipeline+environment that already has a queued or running execution is skipped (no backlog); other environments of the same pipeline still run. If a run cannot be created — for example, a missing environment variable — a failed execution with the reason is recorded so it is visible in the logs.
- A schedule with attached pipelines cannot be deleted; remove its pipelines first. Disabling pauses it without losing its pipelines.
- `GET /api/v1/pipelines?page=1` lists pipeline IDs, names, revisions and environment names only (25 per page). `DELETE /api/v1/pipelines/{id}?revision=1` soft-deletes that revision with concurrency protection.
- `GET /api/v1/runs?page=1&pipelineId={id}` returns execution metadata/results only, with bounded pagination; it never includes snapshot environment variables or source records. Omit `pipelineId` to see all history, including deleted pipelines. This is run history, not a raw server-log viewer.
- Workspace state and executable definitions are separate, with shared stable block IDs.
- One CSV, Parquet, Excel, API or external PostgreSQL input, zero or more map/filter/validate/group/lookup steps, and one CSV, Parquet or Excel output; no branching or scripts. Grouping keeps first-seen order and has a configurable 1–50,000 group cap. Count counts rows; Sum/Min/Max ignore null values and return null when a group has no non-null source values. Lookup reads a reference CSV under the input root (max 50 MiB and 100,000 records), requires unique non-null keys and offers Fail, Keep-with-null-values or Skip for missing matches. Excel supports `.xls` (BIFF8) and `.xlsx` and requires a sheet name. Writing `.xls` buffers the workbook in memory. Inputs support schema discovery with review before saving.
- API input accepts JSON/XML, GET/POST, nested data paths, HATEOAS `Link: rel="next"` or configured next paths, Basic/Bearer/API-key/OAuth Client Credentials authentication. Set credentials as `${secret.ENV_NAME}` references to server environment variables. Outbound API destinations resolving to private/local IPs are blocked unless their hostname is explicitly listed in `PipelineApi__AllowedHosts` (comma-separated). Requests cap responses at 10 MiB, 100 pages, 100,000 rows and 10 minutes; DTD/external XML entities and HTTP redirects are disabled.
- PostgreSQL input connects from the backend to a separately configured PostgreSQL server; it does not use the backend persistence database. Configure host, port, database, username, SSL mode and a `SELECT` query in block properties. Schema discovery runs the query and samples up to 100 rows. Passwords must reference a server environment secret as `${secret.ENV_NAME}`. Queries use a read-only transaction and a 60-second command timeout. Private/local destinations are blocked unless their hostname is explicitly listed in `PipelinePostgres__AllowedHosts` (comma-separated); configure this setting to permit trusted private databases.
- Text properties accept `${var.name}`, `${env.NAME}`, legacy `${NAME}` (environment), and `${secret.NAME}` for server-side credentials. Header-row toggles and API method/format/authentication/HATEOAS and PostgreSQL connection/query properties also accept variable references; boolean settings must resolve to `true` or `false`.
- Schemas: string, boolean, int64, decimal (precision/scale), double, date, UTC timestamp; nullable fields supported.
- CSV: UTF-8, configurable single-character delimiter, double-quoted fields, optional header. With headers, names/count must match the confirmed schema. Without headers, fields follow schema order.
- Invariant conversions. Date defaults to `yyyy-MM-dd`; timestamp defaults to .NET round-trip `O`. Date/timestamp mappings can specify a parse format. Blank numeric/boolean/date values become null only for nullable columns; strings preserve empty text.
- Filter comparisons use typed constants and ordinal string comparison. Ordinary comparisons involving null return false; explicit null checks are available.
- Filter false results remove rows intentionally. Validate Rows false results fail by default or can explicitly skip rows; skipped validation rows are counted as rejected, separately from filtered and lookup-skipped rows. No rejected-row dataset is produced.
- PostgreSQL stores the latest pipeline revision, environments, workspace, immutable run snapshots, and run status. Saving uses optimistic revision checks.
- Snapshot creation and enqueueing are transactional. Snapshots contain resolved paths, selected environment variables, schemas and engine version. **Input files are not snapshotted.**
- File checks run after the attempt is recorded. An existing output, missing input, or invalid server path becomes a failed run in execution history, with its reason and block ID; files are never overwritten. Invalid definitions, missing variables, and stale revisions are still rejected before enqueueing.
- One long-running TickerQ job runs a pool that drains the durable PostgreSQL queue, with a fresh DI scope for each claim/execution. Configure `PipelineWorker:PoolSize` (environment variable `PipelineWorker__PoolSize`, default 2, range 1–64) to limit concurrent runs. Idle runners wait one second; busy runners claim the next run immediately. Runs can finish out of order and competing outputs are never overwritten. There is no automatic pipeline retry. Run only one API instance against a database: recovery marks all running executions interrupted on startup.
- Startup waits for the worker to start, and readiness requires the worker itself to be running, not just the scheduler. Duplicate dashboard invocations cannot start a second worker in the same process.
- CSV processing streams into 1,024-row Parquet batches. Each CSV field is limited to 1 MiB. Output is written to a unique temporary file, closed, and moved without overwrite on success. Cancellation/failure cleans up temporary output.
- Cancellation is cooperative; a request arriving after final publication may be too late. Counts are currently returned on successful completion, not live per step.
- Restarted processes mark formerly running jobs `Interrupted`; check files before rerunning. A crash between publishing a file and updating run status cannot be made atomic across PostgreSQL and the filesystem.

## Tests and build

```powershell
dotnet test backend/PipelineBuilder.slnx
dotnet build backend/PipelineBuilder.slnx -p:CI=true
cd frontend
npm test
npm run build
```

Database tests use Testcontainers and need Docker. Without Docker:

```powershell
dotnet test backend/PipelineBuilder.slnx --filter 'TestCategory!=Docker'
```

## TickerQ dashboard

In Development, open <http://localhost:5050/tickerq-dashboard>. This dashboard shows the TickerQ scheduler and its long-running `ExecutePipeline` worker. Individual pipeline attempts and their durable results remain on the application's execution logs page; they are not separate TickerQ jobs.

The dashboard has no authentication and is intentionally not registered in Production. Its CORS origin is limited to the local backend. Keep the development API local; the dashboard includes powerful scheduler controls. Stopping/cancelling the worker stops queue processing and makes readiness unhealthy; restart the API to resume it. TickerQ's own in-memory dashboard history resets with the process; pipeline history stays in PostgreSQL.

The legacy dashboard has its own numeric-enum JSON contract, isolated from the pipeline API's strict JSON settings. Its old transitive JSON/cryptography dependencies are pinned to patched releases rather than suppressing NuGet security checks.

## Current limits

See [OPERATIONS.md](OPERATIONS.md) for single-instance deployment guidance and a PostgreSQL backup/restore verification procedure.

- Local accounts use ASP.NET Core Identity with roles `pipeline.viewer`, `pipeline.operator`, and `pipeline.admin`; passwords require 12 characters with mixed case, a digit, and a symbol. Login lockout begins after five failed attempts. The browser session uses a secure, HTTP-only, same-site cookie. Deploy behind HTTPS.
- Optional `Authentication:Mode=Jwt` validates externally issued JWTs; it does not provide an OIDC browser login. Configure the issuer, audience, role claim, and exact `Cors:AllowedOrigins` through deployment configuration.
- `Check environment` verifies that the selected environment resolves the pipeline definition. It does not test input availability or connect to external services; those are checked during execution.
- One API/worker instance. Add leases before running multiple instances; startup interruption handling assumes one worker.
- Startup applies versioned EF Core migrations. The initial baseline is additive/idempotent for existing POC databases; rollback is intentionally unsupported to prevent accidental deletion of user data.
- A scheduler registration is updated before its database transaction commits. If that commit then fails, the stale registration only fires a no-op because each trigger re-reads the persisted schedule; it is corrected on the next schedule change or restart.
- Saved pipeline definitions must be valid; incomplete drafts remain in the editor until fixed. Only the current saved revision can be started; existing runs retain their own snapshots.
- Discovery suggests a schema, not a guarantee about later records. Review it before execution.
- No branching, uploads, plugins, calculated mapping fields, partitioning, append/overwrite, secret vault, or production telemetry/export configuration yet.
- Production readiness is not yet achieved: MFA, multi-instance worker leases, recovery/retry policy, backup/restore drill, telemetry/alerting, deployment pipeline, tenant isolation, and security review remain open.
- TickerQ is pinned to dual-licensed MIT/Apache 2.0 version 2.5.3, which fixes the older in-memory scheduler's unsupported child-job lookup. Review licensing and compatibility before upgrading to current commercial/source-available releases.

Stop development servers with Ctrl+C in their terminals. `docker compose down` stops PostgreSQL without deleting its persisted volume.
