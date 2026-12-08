## What and why

<!-- One change per PR. Link the issue it closes: "Closes #12". -->

## How I tested it

<!-- Windows version, x64 or ARM64, VM or not, and what you ran or clicked. -->

## Checklist

- [ ] Title follows Conventional Commits (`feat:`, `fix:`, `docs:`, …)
- [ ] `dotnet test tests/AgentBar.Core.Tests` passes
- [ ] `./build.ps1` builds (Windows)
- [ ] Hooks or the answer path touched: `scripts/test/permission-hook-test.sh` and `scripts/test/contract-test.sh` pass
- [ ] Logic changes in `AgentBar.Core` come with xUnit tests
- [ ] `CHANGELOG.md` updated under `Unreleased` for anything a user would notice
- [ ] `PARITY.md` updated if a unit was ported or a gap closed
- [ ] Keeps the rules in CONTRIBUTING.md: two surfaces, nothing appears or answers on its own, hooks never block
