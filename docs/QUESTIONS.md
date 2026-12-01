# Questions and decisions

`decision | alternatives | reason`, per the rule in `AGENTS.md`. Newest last.

## Q1 - CI on GitHub Actions, in a "local only" repository

**Decision.** `.github/workflows/ci.yml` runs Gate A items 1, 2 and 7 (restore, `dotnet build -warnaserror`, `dotnet format --verify-no-changes`, `scripts/check-agent-docs.sh`) on `ubuntu-latest`, on every push to `main` and every pull request.

**Alternatives.** Local-only verification; a self-hosted runner; no CI at all.

**Reason.** "Local only" in `AGENTS.md` means the *product* must run without a cloud account, API key or paid license - no Azure/AWS/GCP SDK, no hosted SaaS at runtime. CI is not part of the product: it downloads the SDK pinned by `global.json` and runs the same commands a developer runs, adding no runtime dependency and no secret. It also gives agents working in restricted sandboxes (no .NET SDK, no NuGet reachability) a way to produce real verification output instead of claiming a build passed. `./scripts/verify.sh` stays authoritative: CI mirrors part of it, it does not replace it. If CI minutes are a problem, the workflow can be disabled without changing anything else in the repo.

## Q2 - P0.1 verified in CI, not locally

**Decision.** P0.1 is ticked on the strength of CI run 46572067823 (build, format and agent-doc checks green on a clean runner) because the authoring environment had no .NET SDK and no reachable SDK/NuGet download host.

**Alternatives.** Leave the task unticked until someone builds locally; commit the skeleton without any verification.

**Reason.** The verify command itself ran, unchanged, on a clean machine with the pinned SDK - that is stronger evidence than an unverifiable local claim, and the alternative (ticking without any run) would have violated "never weaken verification to get green". The gap is documented in `docs/PROGRESS.md` so no one mistakes it for a local run.

## Q3 - Architecture tests read project files, not loaded assemblies

**Decision.** `tests/Shop.ArchitectureTests` parses every `*.csproj` under `src/` and `tests/` (project and package references) and `Directory.Packages.props`, then applies CONVENTIONS section 4 as pure functions over that model.

**Alternatives.** `NetArchTest.Rules` or reflection over loaded assemblies, with a project reference to every project.

**Reason.** A boundary violation in this solution is a `<ProjectReference>`; checking the declaration catches it at the exact place a developer would add it, and it cannot be hidden behind a type that is only reachable through a package. It also keeps the test project out of the graph it polices - a project that references every module to inspect them would itself be the worst offender for rule 6 - and it keeps the architecture test build fast. `NetArchTest.Rules` stays on the allowed list for the type-level rules that will matter once modules have types (for example "no entity type escapes its module").

## Q4 - Secret scanning ignores the dev env template

**Decision.** `.gitguardian.yaml` excludes `deploy/.env.example` and `deploy/docker-compose.yml` from secret scanning. Every other path stays scanned.

**Alternatives.** Remove the dev values and make the template placeholders; disable the GitGuardian check; rename the variables.

**Reason.** The repo's rule is that dev defaults live only in `deploy/.env.example`, which by definition means that file contains values that look like passwords (`POSTGRES_PASSWORD=...`, `Rabbit__Password=...`) and that must be usable after `cp .env.example .env`. Placeholder values would break the quick start, and the compose file trips the same detector because it interpolates `${POSTGRES_PASSWORD:?...}`. The exception is scoped to those two files and documented next to the rule it protects; a real credential committed anywhere else is still caught.
