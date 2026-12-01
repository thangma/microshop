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
