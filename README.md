# Pipeline Builder

Build and run visual, linear data pipelines. Create workflows with Blockly, validate them, schedule runs, and inspect execution history.

## Features

- Read CSV, Parquet, Excel, HTTP API, and PostgreSQL data.
- Transform rows with map, filter, validation, grouping, CSV lookup, and bounded CSV/Parquet joins.
- Write CSV, Parquet, or Excel output.
- Save pipelines, run them immediately or on a schedule, and review run results.
- Upload shared or pipeline-specific inputs; browse and download completed outputs.
- Manage local accounts and roles. Login and account-recovery pages support light and dark themes.

## Quick start

Requires Docker with its daemon running.

```powershell
docker compose up -d --build --wait
# First install: enter an administrator email and password when prompted.
docker compose run --rm backend --create-admin
```

Open <http://localhost:5173> and sign in with the credentials you created. For local use, `admin@localhost` is accepted as an account email.

| Page | Address |
| --- | --- |
| Pipelines | <http://localhost:5173/?page=pipelines> |
| Designer | <http://localhost:5173/?page=designer> |
| Run history | <http://localhost:5173/?page=logs> |
| Files | <http://localhost:5173/?page=files> |
| API / Swagger | <http://localhost:5050/swagger> |
| TickerQ dashboard (Development only) | <http://localhost:5050/tickerq-dashboard> |
| Local email inbox | <http://localhost:8080> |

The local inbox receives account activation and password-reset email. New accounts must be activated before signing in.

## Run a pipeline

1. Choose **New pipeline** and start blank or select a template.
2. Add and configure source, transform, and output blocks.
3. Select **Validate**, then **Save & run**.
4. Open **Run history** to inspect the result.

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
