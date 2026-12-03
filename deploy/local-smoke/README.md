# Isolated local Docker smoke test

This stack is for a developer's Windows 11 machine with Docker Desktop and SQL Express. It is a separate Compose project named `rasheepharma-local-smoke`; it does not use `deploy/vps/compose.yaml`, VPS networks, staging images, or VPS services.

## What it runs

| Service | Purpose | Exposure |
| --- | --- | --- |
| `rabbitmq` | Private broker with a dedicated `/local-smoke` vhost | Compose network only; no host port |
| `db-migrator` | One-shot EF Core migration against the dedicated local DB | Manual profile invocation only; never passes `--seed` |
| `api` | API connected to that DB, local RabbitMQ, and local upload directory | `127.0.0.1:15104` |
| `frontend` | Production-mode Next.js frontend | `127.0.0.1:13000` |
| `bulk-upload-worker` | Bulk-upload queue consumer | Compose network only |

The API and worker mount the same dedicated Windows upload directory at `/app/uploads`. Compose creates its own private network. Host ports bind to loopback, not all network interfaces. Unique per-run image tags keep local smoke images separate from `:staging` images.

## Prerequisites

- Windows 11, Docker Desktop running in Linux-container mode, and PowerShell 7 (Windows PowerShell 5.1 is also intended to work).
- .NET application Docker build requirements available through Docker Desktop.
- SQL Server Express with TCP/IP enabled on a fixed TCP port (the example uses `1433`), SQL authentication enabled, and `sqlcmd` installed on Windows and available on `PATH`.
- A dedicated SQL login named `rasheepharma_smoke` with `db_owner` only on `RashePharmaDb_LocalSmokeTests`. Do not reuse staging credentials. If this local login needs a password reset, use [reset-local-sql-login-password.sql](reset-local-sql-login-password.sql); resetting it affects any other local app using that login.
- Ports `13000` and `15104` free on localhost.

For SQL Express, configure SQL Server Configuration Manager to enable TCP/IP and assign a fixed port to the instance, restart that SQL instance, and ensure Windows Firewall permits that port from the local Docker Desktop host. Docker containers reach the Windows host through `host.docker.internal`; use the same fixed port in the connection string. The script runs a read-only `DB_ID` preflight against Windows `127.0.0.1` before it starts containers.

## Configure local-only values

From the repository root in PowerShell:

```powershell
if (-not (Test-Path deploy/local-smoke/.env)) { Copy-Item deploy/local-smoke/.env.example deploy/local-smoke/.env }
powershell -NoProfile -STA -ExecutionPolicy Bypass -File .\scripts\setup-local-smoke-env.ps1
```

The helper preserves non-placeholder values in an existing `.env`, generates a JWT key and RabbitMQ password if they are still placeholders, and prompts in a masked Windows dialog for the SQL password. It updates only placeholder SQL credentials and generated secrets, keeps the existing upload path and local URLs, and never prints secret values. `.env` is necessarily plaintext for Compose; it is ignored by Git. The SQL password may contain semicolons; the helper quotes it in the connection string. Keep all these values local. The example Stripe value is only a startup placeholder; the smoke test does not make Stripe requests.

Required environment settings are:

- `ConnectionStrings__DefaultConnection`: SQL Express connection string targeting `RashePharmaDb_LocalSmokeTests` at `host.docker.internal,<fixed-port>` using SQL authentication for `rasheepharma_smoke`.
- `JWT__KEY`, `Stripe__SecretKey`: API startup requirements; use a local-only JWT secret and the non-functional Stripe placeholder from the example.
- `RabbitMQ__VirtualHost`, `RabbitMQ__Username`, `RabbitMQ__Password`, `RabbitMQ__BulkUploadQueueName`, `RabbitMQ__DeadLetterExchangeName`, `RabbitMQ__DeadLetterQueueName`: dedicated local RabbitMQ namespace and credentials. The vhost must be `/local-smoke`; queues/exchange must begin `rasheepharma-local-smoke`.
- `Frontend__BaseUrl`, `Cors__AllowedOrigins__0`, `NEXT_PUBLIC_API_BASE_URL`: keep the example localhost URLs.
- `LOCAL_SMOKE_UPLOADS_PATH`: an absolute Windows directory outside the repository and separate from any project or staging files. Example: `C:/rasheepharma-local-smoke/uploads`.
- `LOCAL_SMOKE_TIMEOUT_SECONDS`: optional health/worker wait time from 30 to 900 seconds (default 180).

The root `.gitignore` ignores `.env`. Do not copy `deploy/vps/.env` here or place production secrets in this file.

## Run the smoke test

Run after SQL Express TCP access and `.env` have been prepared. From the repository root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\local-smoke-test.ps1
```

The script validates the environment and resolved Compose configuration in memory, checks the Docker daemon and free ports, and verifies the exact database name and local host before SQL access. If the database is missing, it checks whether the login can create it and creates **only** `RashePharmaDb_LocalSmokeTests`. Without that permission it writes `create-local-smoke-db.sql` for an administrator to run in SSMS and stops. Then it builds uniquely tagged local images, starts **only** this project's RabbitMQ, waits for health, and manually runs the one-shot migrator without seeders. It verifies EF migration history and required tables before starting API, frontend, and worker.

Pass criteria: API `/health` returns HTTP 200; a read-only API endpoint can query SQL; the frontend returns HTTP 200; the frontend container can reach the API on the private network; RabbitMQ has the expected vhost, DLX/DLQ and a queue with one consumer; and worker logs report consumer registration. The API publisher opens its RabbitMQ connection on the first outbox message, so a no-job smoke run cannot prove that lazy API connection. This run also does not submit an upload or prove that a workbook/image import succeeds. A failed run deliberately leaves this project's containers running for diagnosis.

Useful project-scoped diagnostics (these can show application logs; review them before sharing):

```powershell
docker compose --project-name rasheepharma-local-smoke --env-file .\deploy\local-smoke\.env -f .\deploy\local-smoke\compose.yaml ps -a
docker compose --project-name rasheepharma-local-smoke --env-file .\deploy\local-smoke\.env -f .\deploy\local-smoke\compose.yaml logs --tail=100 api bulk-upload-worker rabbitmq
```

## Cleanup

Cleanup asks for an exact confirmation and runs Compose `down` only for this project. It does not delete volumes, images, uploads, or the SQL database.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\local-smoke-cleanup.ps1
```

Keep `.env` until cleanup is complete so Compose can identify the same project configuration. The script does not run `docker system prune`, `down -v`, or SQL deletion commands.

## Isolation guarantees and limitations

- There are no changes to VPS Compose, production configuration, or deployment workflows.
- Services have no host-published RabbitMQ or SQL ports; API/frontend bind only to localhost.
- Smoke scripts do not connect to remote SQL, drop/reset a database, seed admin/roles, submit bulk-upload jobs, or automatically clean up after failure. They may create only the named empty local smoke database if the SQL login has permission.
- The API's own health endpoint does not prove SQL works, so the script separately calls a read-only product-image endpoint.
- The worker has no HTTP health endpoint, so readiness uses its consumer-registration log message.
- SQL preflight depends on `sqlcmd`, Windows SQL Express accepting TCP on the configured fixed port, SQL authentication, and the database already existing.
