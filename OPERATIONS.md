# Self-hosted operations

This runbook covers a **single-instance self-hosted deployment**. It is not
evidence of production readiness. Keep PostgreSQL, the API, the scheduler
dashboard, and pipeline input/output roots on trusted infrastructure.

## Before opening access to users

- Create the first account with the one-time `create-admin` command of the CLI tool (`docker compose run --rm cli create-admin`). Then use
  **Accounts** to create users with the least privilege they need. Protect all
  sessions with HTTPS; the application uses secure HTTP-only cookies.
- Forgotten-password recovery sends a single-use, expiring link by SMTP. The
  local Compose Papercut inbox is at <http://localhost:8080> and listens for
  SMTP on `localhost:2525`. Configure `Email:SmtpHost`, `Email:SmtpPort`,
  `Email:From`, and `Email:FrontendUrl` outside local development; use the
  deployment secret manager for optional `Email:Username` and
  `Email:Password`. SMTP TLS is required outside Development. The operator
  fallback remains
  `dotnet run --project backend/src/PipelineBuilder.Cli -- reset-password`.
- Configure `PipelineAlerts:Recipients` as a comma-separated list to receive
  email when a run has status `Failed`. Cancelled and interrupted runs do not
  generate alerts. Delivery uses the same SMTP settings and durable outbox as
  account email.
- In Development, Swagger is available at `/swagger`. Use **Authorize** with
  local account email as username and the account password; requests authenticate
  using HTTP Basic. In JWT mode, use Bearer authorization.
- If the installation uses external bearer tokens, explicitly configure
  `Authentication:Mode=Jwt`, `Authentication:Authority`,
  `Authentication:Audience`, the role claim, and exact `Cors:AllowedOrigins`.
  JWT mode does not provide browser OIDC sign-in.
- Configure `ConnectionStrings:Pipelines`, `Files:InputRoot`,
  `Files:OutputRoot`, `PipelineApi:AllowedHosts`, and
  `PipelinePostgres:AllowedHosts` using the deployment secret/configuration
  system. Do not reuse the local compose password.
- SQLite providers require an existing database under `Files:DatabaseRoot`
  (`Files__DatabaseRoot` in environment configuration). The root is not
  configured by default; provider paths must be relative to it.
- Local Compose seeds an SQLite database and starts SQL Server, Oracle, and
  MongoDB demo services for the database templates. These containers stay on
  the internal Compose network. The examples use demo credentials, disable
  or bypass TLS verification where needed, and run MongoDB without
  authentication. Do not expose them or reuse these settings outside local
  development.
- SQL Server, Oracle, and MongoDB hosts resolving to private or local
  addresses require an explicit exact-host entry in the comma-separated
  `PipelineDatabase:AllowedHosts` setting (`PipelineDatabase__AllowedHosts`).
  PostgreSQL also accepts its existing `PipelinePostgres:AllowedHosts` setting.
  Network provider connections require verified TLS by default. SQL Server's
  explicit “Trust unverified server certificate” option disables certificate
  validation and should only be used in a controlled environment. Oracle's
  explicit “Disable TLS” option and MongoDB's explicit “Disable TLS” option
  send traffic without encryption and are only appropriate for isolated test
  environments. MongoDB currently accepts one explicit host, not SRV or
  multiple seed hosts. MongoDB transactional writes require a
  transaction-capable deployment. The host check resolves names before the
  connection is opened, so keep DNS under your control or allowlist exact
  hosts; a malicious resolver could otherwise change the answer between the
  check and the connection (DNS rebinding).
- SQL Server `ApplicationIntent=ReadOnly` is not an authorization boundary.
  Use a database account with only the permissions intended for source
  queries. Similarly, keep database and filesystem permissions restricted
  independently of pipeline configuration.
- Configure `PipelineSecrets:EncryptionKey` as Base64 for exactly 32 random
  bytes. Keep it outside PostgreSQL and source control, and back it up
  separately from database backups. Losing the key makes stored pipeline
  secrets unreadable. In v1, rotate it by replacing every configured secret
  value after changing the key; do not expect existing ciphertext to migrate.
  Coordinate a maintenance window and keep pipeline runs paused until every
  value has been entered again under the new key.
- `${secret.NAME}` now resolves only from the selected pipeline environment's
  managed secrets. Existing deployments that supplied these values through
  process environment variables must enter them in the designer before runs
  can use them. Process-environment fallback is intentionally unsupported.
- The local Compose PostgreSQL output template uses a writer role and
  `public.imported_customers`. New demo databases apply this setup on first
  initialization. For an existing `demo-pipeline-data` volume, refresh the
  service so the new SQL file is mounted, then apply it once. The named data
  volume is preserved:

  ```powershell
  docker compose up -d demo-postgres
  docker compose exec -T demo-postgres psql -U demo_admin -d sales_demo -f /docker-entrypoint-initdb.d/20-output.sql
  ```
- Credentialed API requests and OAuth token exchanges require HTTPS. HTTP is
  limited to explicitly allowlisted hosts and requests without custom headers
  or authentication.
- API writes are external side effects. A failed request stops the run, but
  earlier accepted rows cannot be rolled back; retrying the run may send those
  rows again. Use an idempotent endpoint or server-side deduplication.
- Keep one API/worker instance per database. Readiness must pass before
  accepting work: `GET /health/ready`.
- Restrict access to output directories and exported JSON. Pipeline JSON and
  database backups contain environment values and may include credentials.
- Store the pipeline-secrets encryption key separately from database backups;
  restoring the database without its matching key will not restore secret
  values.
- Identify an operator responsible for backups, restore checks, and reviewing
  failed/interrupted executions.

## PostgreSQL logical backup (local compose example)

Run from the repository root in PowerShell. The archive is sensitive; store it
in an access-controlled, encrypted location and apply the organization's
retention policy.

```powershell
$container = docker compose ps -q postgres
if (-not $container) { throw 'PostgreSQL compose service is not running.' }
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$archive = "pipeline-db-$stamp.dump"
docker exec $container pg_dump -U pipelines -d pipelines -Fc -f "/tmp/$archive"
if ($LASTEXITCODE -ne 0) { throw 'pg_dump failed.' }
docker cp "${container}:/tmp/$archive" $archive
if ($LASTEXITCODE -ne 0) { throw 'Copying backup archive failed.' }
docker exec $container rm "/tmp/$archive"
```

For a deployed database, use its managed backup facility or its approved
`pg_dump` procedure. A local Docker volume is not an off-host backup.

## Restore verification (isolated database)

Do this periodically, and before upgrades that change persisted data. Restore
to a separate database; never test by overwriting the pilot database.

```powershell
$container = docker compose ps -q postgres
$archive = (Resolve-Path '.\pipeline-db-YYYYMMDD-HHMMSS.dump').Path
$name = "restorecheck_$([guid]::NewGuid().ToString('N'))"
$leaf = Split-Path $archive -Leaf
docker cp $archive "${container}:/tmp/$leaf"
if ($LASTEXITCODE -ne 0) { throw 'Copying backup archive failed.' }
docker exec $container createdb -U pipelines -O pipelines $name
if ($LASTEXITCODE -ne 0) { throw 'Creating restore-check database failed.' }
docker exec $container pg_restore -U pipelines -d $name --no-owner --exit-on-error "/tmp/$leaf"
if ($LASTEXITCODE -ne 0) { throw 'Restoring backup failed.' }
docker exec $container psql -U pipelines -d $name -c 'SELECT count(*) AS pipelines FROM "Pipelines"; SELECT count(*) AS runs FROM "Runs";'
if ($LASTEXITCODE -ne 0) { throw 'Restore verification query failed.' }
docker exec $container rm "/tmp/$leaf"
```

Record the archive identifier, restore date, operator, and row counts. Remove
the isolated database only after review and only when no verification depends
on it. Confirm that the restored application can start against the isolated
database before declaring the backup usable.

## Incident checks

1. Check `/health/live` and `/health/ready`; readiness requires PostgreSQL and
   the worker.
2. Inspect the exact run record and its immutable snapshot before retrying a
   failed or interrupted run. Check output files first: filesystem publication
   and the database status update are not one atomic operation.
3. For an API/worker restart, confirm interrupted executions and scheduled
   registrations after startup. Catch-up queues at most the latest missed UTC
   occurrence per active schedule; older missed occurrences are coalesced.
4. Escalate suspected credential exposure: restrict access to exported files
   and backups, rotate affected external credentials, and follow incident
   response policy.

## Production-readiness work

Implement MFA; define recovery/retry and alerting; complete
a witnessed backup/restore drill; and review deployment, tenant isolation,
secrets handling, and security controls. OIDC browser sign-in remains optional
integration work.

Do not add API replicas until durable worker leases and recovery semantics are
implemented and tested.
