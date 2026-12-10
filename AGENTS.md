# AGENTS.md — RvtIO

## Start here

- Read [CONTRIBUTING.md](CONTRIBUTING.md), [README.md](README.md) and the relevant documentation in [docs/](docs/). Check the current branch, working tree and existing issues/PRs before changing code. Keep changes focused; discuss large changes first. Do not overwrite unrelated work.
- RvtIO reads Revit projects and families and exports BIM data using managed .NET code. The engine is in `src/RvtIO`, the CLI in `src/RvtIO.Cli`, the scene adapter in `src/RvtIO.Scene`, and xUnit tests in `tests/RvtIO.Tests`. The optional NWC tool lives in `tools/RvtIO.Nwc`.

## Boundaries and conventions

- Keep shared file and geometry operations in the engine; put polygon/bounds validation in Geometry and path identity in Internal. Read stored length units in Parsing; the exporter chooses the output units. The scene adapter uses the public RvtIO API and references IOScene separately. Reader diagnostics and exceptions belong in Diagnostics; export reporting and CLI exit codes belong in Export.
- Follow .editorconfig and existing patterns; keep nullable references enabled and do not suppress warnings just to pass CI. Write short English comments explaining why and XML documentation for public APIs. Use DiagnosticOutput for diagnostics; the library stays silent by default.
- Preserve existing public APIs, source identities, export schemas and unit conventions; add regression tests for intentional behavior changes. Keep unsupported or unknown values explicit; do not invent data or hide partial results.

## Build and validate

Use the SDK from global.json and install the .NET 8 runtime as well. From the repository root:

```sh
dotnet restore RvtIO.slnx
dotnet build RvtIO.slnx -c Release --no-restore
dotnet test RvtIO.slnx -c Release --no-build
dotnet build src/RvtIO.Scene/RvtIO.Scene.csproj -c Release -p:BuildNativeCoreOnly=true --artifacts-path ./artifacts/native-core-check
```

- Run focused tests while iterating, then the Release suite, on both net8.0 and net10.0 where applicable. CI runs on Windows, Linux and macOS. For packaging changes, also run `dotnet pack RvtIO.slnx -c Release --no-build -o artifacts`. Do not publish packages or create release tags as part of validation.
- For export changes, compare before/after IFC and JSON from identical inputs/options, keeping outputs outside the repository. Use fixed timestamps where needed. Verify affected GLB, CSV, Scene or PDF outputs too; test CLI changes through the actual CLI. For performance work, use the reproducible benchmark described in CONTRIBUTING.md rather than comparing different machines or builds.
- Synthetic tests are the default. Real Revit tests look for private fixtures through `RVTIO_TEST_FILES` or an uncommitted `test_files` directory. See [fixture setup](docs/test-fixtures.md). Report skipped tests and any native Revit checks you did not run.

## Clean-room and pull requests

- Author code independently. Never commit vendor code, SDK internals, headers, binaries, decompiled/leaked source, customer data, private models, or any identifying details of private files. Public samples must have documented provenance and redistribution rights. Keep test artifacts and credentials outside version control; use a GitHub noreply commit email.
- For each PR, state the problem, scope, relevant tests, exact commands and results (including skipped checks), before/after output differences and remaining limitations. Use an imperative commit message. Do not merge or tag releases unless explicitly requested. Follow [SECURITY.md](SECURITY.md) for security reports.
