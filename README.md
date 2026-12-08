# Pipeline Builder

Build and run visual, linear data pipelines. Create workflows with Blockly, validate them, schedule runs, and inspect execution history.

## Features

- Read CSV, Parquet, Excel, HTTP API, and PostgreSQL data.
- Connect Read, Write, Join, and Lookup actions to separate CSV, Excel, Parquet, API, or PostgreSQL provider blocks.
- Transform rows with map, filter, validation, and grouping. Join supports CSV and Parquet references; Lookup supports CSV references.
- Write CSV, Parquet, Excel, PostgreSQL, or HTTP API output. PostgreSQL supports Insert or Upsert, directly or through a temporary staging table; API output sends JSON rows with POST, PUT, or PATCH and supports batching.
- Save pipelines, run them immediately or on a schedule, and review run results.
- Manage encrypted, environment-specific pipeline secrets from the designer.
- Upload shared or pipeline-specific inputs; browse and download completed outputs.
- Manage local accounts and roles. Login and account-recovery pages support light and dark themes.

## Quick start

Requires Docker with its daemon running.

Generate a local encryption key once and keep it in the ignored `.env` file. Back it up separately from the database:

```powershell
if (-not (Test-Path .env) -or -not (Select-String -Quiet -Path .env -Pattern '^PIPELINE_SECRETS_KEY=')) {
  $key = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
  Add-Content .env "PIPELINE_SECRETS_KEY=$key"
}
docker compose up -d --build --wait
# First install: enter an administrator email and password when prompted.
docker compose run --rm cli create-admin
```

If `.env` already defines `PIPELINE_SECRETS_KEY`, the command keeps that value.

Open <http://localhost:5173> and sign in with the credentials you created. For local use, `admin@localhost` is accepted as an account email.

| Page | Address |
| --- | --- |
| Pipelines | <http://localhost:5173/pipelines> |
| Designer | <http://localhost:5173/designer> |
| Schedules | <http://localhost:5173/schedules> |
| Run history | <http://localhost:5173/logs> |
| Files | <http://localhost:5173/files> |
| API / Swagger | <http://localhost:5050/swagger> |
| TickerQ dashboard (Development only) | <http://localhost:5050/tickerq-dashboard> |
| Local email inbox | <http://localhost:8080> |

The local inbox receives account activation and password-reset email. New accounts must be activated before signing in.

## Run a pipeline

1. Choose **New pipeline** and start blank or select a template.
2. Add and configure source, transform, and output blocks.
3. Open **Secrets** in the designer and set each referenced value for the selected environment.
4. Select **Validate**, then **Save & run**.
5. Open **Run history** to inspect the result.

Secret values are write-only and are not included in pipeline exports. Imported
pipelines keep their `${secret.NAME}` references, so configure those values
again for each environment before running them.

Saved pipelines can also be scheduled. Schedule times use UTC.

## Tests and build

```powershell
dotnet test backend/PipelineBuilder.slnx
dotnet build backend/PipelineBuilder.slnx -p:CI=true
cd frontend
npm test
npm run build
```

Backend integration tests use Docker Testcontainers.

## Deployment notes

This proof of concept is designed for a trusted local network and one API/worker instance per database. Use HTTPS and secret-managed credentials outside local development. It does not support branching or user-authored scripts.

See [OPERATIONS.md](OPERATIONS.md) for deployment configuration, backups, restore checks, and incident guidance.
