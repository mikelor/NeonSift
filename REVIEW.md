# Review instructions

NeonSift is a local-first photo catalog and search app for Windows on ARM. The plan is in
`docs/ARCHITECTURE_AND_PDD.md`. These instructions say what to report and how seriously.

## How to review

- Comment only. Never approve, request changes or merge.
- Skip a pull request that has the `skip-review` label.
- For a docs-only pull request (only `*.md` files), do a short check: statements match the code and the design document, links and paths exist, no secrets. Report nothing else.
- Start every review with the header `## Review by Peter PR Reviewer`.

## What Important means here

Report as Important (fix before merging):

- Everything stays on the user's machine. Any code that sends photos, thumbnails, embeddings, file paths or telemetry off the machine, or adds a network call to a cloud service, is Important unless the pull request says it is opt-in.
- Code in `src/NeonSift.Engine` that breaks Native AOT: reflection-based serialization, `System.Text.Json` without the source-generated context, `Assembly.Load`, `dynamic`, or a package that is not AOT-compatible.
- UI code that reaches the engine in any way other than `INeonSiftClient` in `src/NeonSift.Client`.
- Types that cross the engine API defined outside `src/NeonSift.Contracts`, or JSON contract changes that break existing clients with no note.
- Code that writes to, moves, renames or deletes the user's original photo files. The catalog is read-only on the photos.
- A path, file name or EXIF value used without handling long paths, non-ASCII text, missing files, unreadable files or removable drives that disappear.
- A failure that is swallowed without a log entry, an error result or a message the user can see.
- A secret, key, token or personal path committed. Committed build output (`artifacts/`, `bin/`, `obj/`) or model files that belong outside git.

## Always check

- New or changed logic in `src/NeonSift.Engine` has a test in `tests/NeonSift.Engine.Tests`. New or changed Razor components have a test in `tests/NeonSift.UI.Tests`.
- A change that affects speed (indexing, search, inference) says how it was measured, or adds a case to `tests/NeonSift.Benchmarks`.
- Package versions live only in `Directory.Packages.props`. A new package is named in the description with its reason and license.
- The build must stay clean: `TreatWarningsAsErrors` is on. Do not accept `#pragma warning disable` or `NoWarn` without a stated reason.
- Inference changes (models, execution providers, NPU, CPU fallback) say which hardware they were tried on: ARM64 or x64, NPU or CPU. CI runs on both architectures but has no NPU.
- A change to `.github/workflows/ci.yml` says what changes in CI and how it was tried.
- A change that adds or changes a command, setting or project in the layout updates `README.md`.
- Code from the design document's open decisions (section 11) follows what was decided, or the pull request says it changes the decision.

## Nits

Report at most five Nits. Mismatched style with nearby code, missing XML doc comments on public members of `NeonSift.Contracts` and `NeonSift.Client`, and unclear names are Nits.

## Do not report

- Anything in `spikes/`. It is throwaway exploration code. Report only a secret or a committed model file there.
- Style in generated code or files under `artifacts/`.
- Missing tests for code whose only job is calling an OS or hardware API that CI cannot run, when the description says how it was tried by hand.
- Exceptions swallowed in best-effort steps that say why in a comment (temp-file cleanup, optional native-library fallbacks).
