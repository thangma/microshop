# Progress

One line per completed task: `YYYY-MM-DD HH:MM | <task id> | <agent or harness> | <what changed> | <verify result>`.

| When (UTC) | Task | Agent / harness | What changed | Verify |
|---|---|---|---|---|
| 2026-12-01 03:57 | P0.1 | Arena agent (bash + GitHub Actions) | Solution skeleton: `Shop.sln` (18 projects, references per CONVENTIONS 3/4), `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`, `.gitignore`, `.dockerignore`, `README.md`, minimal hosts with `/health/live` on `Shop.Core`, CI workflow | `dotnet build Shop.sln -warnaserror` + `dotnet format --verify-no-changes` + `./scripts/check-agent-docs.sh` all green in CI run [46572067823](https://github.com/thangma/microshop/actions/runs/46572067823) (no local .NET SDK in the authoring sandbox, see `docs/QUESTIONS.md`) |
| 2026-12-01 04:15 | P0.2 | Arena agent (bash + GitHub Actions) | `Shop.BuildingBlocks`: telemetry, JWT auth with role policies, Wolverine/RabbitMQ + PostgreSQL outbox/inbox, problem details, health endpoints; options validated on start; `tests/Shop.BuildingBlocks.Tests` with binding, validator, AMQP-URI and policy tests | `dotnet build Shop.sln -warnaserror` + `dotnet format --verify-no-changes` + `dotnet test Shop.sln --filter "Category!=E2E"` + `./scripts/check-agent-docs.sh` all green in CI run [46574351410](https://github.com/thangma/microshop/actions/runs/46574351410) |
| 2026-12-01 04:27 | P0.3 | Arena agent (bash + GitHub Actions) | `tests/Shop.ArchitectureTests`: CONVENTIONS section 4 rules 1-8 over the declared project graph (csproj `ProjectReference`/`PackageReference` plus `Directory.Packages.props`); in-memory graphs prove every rule can fail; loader self-tests compare the discovered projects with `Shop.sln` | `dotnet test tests/Shop.ArchitectureTests` plus the whole Gate A green in CI run [46575733177](https://github.com/thangma/microshop/actions/runs/46575733177) |
| 2026-12-01 04:34 | P0.4 | Arena agent (bash + GitHub Actions) | `scripts/verify.sh` (auto phase detection, `--gate`/`--phase`, collects every failure, JSON status), `get-token.sh` for the `shop-cli` direct grant, `smoke.sh` placeholder; CI now runs the gate script itself and uploads `verify-status.json` + `.verify/` logs | `./scripts/verify.sh --gate A --phase 0` exits 0 and writes `verify-status.json` - green in CI run [46576546870](https://github.com/thangma/microshop/actions/runs/46576546870); script logic also exercised locally with a `dotnet` stub for the pass and fail paths |
| 2026-12-01 04:34 | P0.5 | Arena agent (bash + GitHub Actions) | `check-agent-docs.sh` wired in as Gate A item 7 (`A7`), so CI fails on a vendor-locked or rule-duplicating agent file | `./scripts/check-agent-docs.sh` exits 0; adding one rule line to `CLAUDE.md` makes it exit non-zero (negative check, run in this session) |

## Notes

- Gate 0 is green: build, format, tests, banned-package check, `.env` check and the agent-doc check all run through `scripts/verify.sh --gate A` (A5 compose config is skipped until Phase 1 creates the compose file).

- The build was verified on a clean GitHub runner rather than locally; the environment the task was authored in has no .NET SDK and cannot download one. `./scripts/verify.sh` (P0.4) remains the authoritative gate and the CI job only mirrors Gate A items 1, 2 and 7.
