# PostgreSQL Integration Test Environment

P0.2 financial constraints and concurrency tests must run against PostgreSQL, not EF InMemory.

## Safety rules

- Use only an isolated test database.
- The database name must contain `test`.
- Never point `MTL_TEST_CONNECTION_STRING` at development, staging or production data.
- `compose.test.yml` mounts PostgreSQL 18's `/var/lib/postgresql` root as ephemeral tmpfs; stopping the container removes its data.
- Do not run production migration commands from this environment.

## Start the isolated database

~~~powershell
docker compose -f compose.test.yml up -d --wait
$env:MTL_TEST_CONNECTION_STRING = "Host=localhost;Port=55432;Database=mtl_v2_test;Username=mtl_test;Password=mtl_test_only"
~~~

## Run tests

The repository requires .NET SDK 10.0.100 or a compatible .NET 10 feature band according to `global.json`.

~~~powershell
dotnet test MTL.V2.slnx
~~~

Tests decorated with `PostgresFact` are reported as skipped when the environment variable is missing or the database name does not contain `test`. They must not be reported as passed unless they actually execute.

## Stop and remove the test database

~~~powershell
docker compose -f compose.test.yml down --volumes
Remove-Item Env:MTL_TEST_CONNECTION_STRING -ErrorAction SilentlyContinue
~~~

## Current P0.2-A baseline blocker

At the P0.2-A checkpoint, the workstation has .NET SDK 9.0.x while `global.json` requests 10.0.100. Frontend build/lint can run, but .NET build/test cannot be verified until the compatible SDK is installed. Do not change `global.json` merely to bypass this requirement.
