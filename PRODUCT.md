# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

The user confirmed a mixed team that needs to build pipelines and operate them. Exact roles and skill levels are not yet specified.

## Product Purpose

Pipeline Builder is a local proof of concept for visually creating linear data pipelines, validating them, running them, and scheduling runs. Success means users can configure a pipeline and its environment, understand whether it is valid, and see what happened when it runs.

## Positioning

Users build pipelines with Blockly blocks. The app stores executable JSON definitions and queues immutable run snapshots in the .NET backend.

## Operating Context

The app is intended for a local or trusted network. The documented setup uses one API/worker instance with PostgreSQL persistence. Users create and edit pipelines, inspect execution history, and configure UTC schedules.

## Capabilities and Constraints

- Data-provider blocks: CSV, Parquet, Excel, HTTP API, or external PostgreSQL. Read and Write actions connect to providers; Join and Lookup connect a reference provider.
- Processing: linear map, filter, row validation, grouping/aggregation, CSV lookup, and bounded left/inner joins against CSV or Parquet references. Join keys must be unique on the right; right-side inputs are limited to 50 MiB and 100,000 rows. No branching or user scripts.
- Outputs: CSV, Parquet, Excel, PostgreSQL, or HTTP API. PostgreSQL writes require an existing target table and support Insert or Upsert, directly or through a temporary staging table. API writes send JSON rows with POST, PUT, or PATCH and support batching.
- Runs use server-side paths and environment values. Existing output files are not overwritten.
- Schedules and run history are persisted in PostgreSQL. Missed runs are not replayed after downtime.
- The project remains a proof of concept. Production API access requires configured OIDC/JWT authentication and operator roles; development-only local identity is not production security.
- Import/export JSON can contain environment values and must be treated as sensitive.
- The product interface is a React, TypeScript, and Vite application backed by a .NET API.

## Evidence on Hand

The repository includes a sample customer CSV at `data/input/customers.csv` and a working sample pipeline described in `README.md`. No user research, customer claims, or brand assets are documented.

## Product Principles

- Make both pipeline creation and ongoing operation first-class.
- Keep the visual pipeline model connected to the actual run result.
- Preserve user control over data paths, environments, and scheduled execution.
- Explain failures in terms of the affected pipeline step and a useful next action.
- Do not imply production security or reliability beyond the documented proof-of-concept limits.
