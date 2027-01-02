# Review instructions

NeonSift is a local-first photo catalog and search app for Windows on ARM. The plan is in
`docs/ARCHITECTURE_AND_PDD.md`. These instructions say what to report and how seriously.

## How to review

- Comment only. Never approve, request changes or merge.
- Skip a pull request that has the `skip-review` label.
- For a docs-only pull request (only `*.md` files), do a short check: statements match the code and the design document, links and paths exist, no secrets. Report nothing else.
- Start every review with the header `## Review by Peter PR Reviewer`.
- Give each finding a file and line, what goes wrong, and when. Do not report something only because it could be a problem in general.
- If nothing is worth reporting, say so in one line.

## What Important means here

Report as Important (fix before merging):

**Privacy and security**

- Everything stays on the user's machine. Any code that sends photos, thumbnails, embeddings, file paths or telemetry off the machine, or adds a network call to a cloud service, is Important unless the pull request says it is opt-in. Five things are allowed and are not findings:
  - traffic between a client and the engine;
  - downloading a model or an execution provider the way the design document describes;
  - the map's pictures, asked of OpenStreetMap's server, or the one the person chose, by the engine (`MapTiles`) after the person at the computer turned the map on (design document, 11.12);
  - the question to GitHub which version of NeonSift is the newest, asked by the Windows app after the person said it may, at most once a day unless they press **Look now**;
  - OpenTelemetry export in `src/NeonSift.ServiceDefaults`, which only runs when `OTEL_EXPORTER_OTLP_ENDPOINT` is set (the Aspire development loop).
- The engine or the web host listening on anything other than loopback by default, a way to turn LAN access on through the API or a page, or a LAN endpoint that can be reached without a paired device's token (design document, section 6.3). On the LAN listener the launch token must stay refused.
- In the Android app: a connection to the engine that is not held to the certificate fingerprint given at pairing (`ServerPin`), a pairing link acted on before the person agrees, the device token or the saved connection kept anywhere but `SecureStorage` or written to a log, an Android permission beyond the network and the local network, or backups or cleartext traffic turned on in its manifest.
- A new engine endpoint added to what a paired device may call (`TokenGate.DeviceMay`) without the pull request saying why a device needs it. Anything that changes the catalog, names a path, or manages devices stays with the owner.
- The web host calling the engine with the launch token on behalf of a browser that is not on the engine's machine, a device token or pairing code written to a log, a URL's path or query, or the catalog, or a device token stored anywhere unhashed.
- An endpoint that takes a file path from the client, or builds one from client input, instead of looking the file up by an id in the catalog. The one exception is `POST /api/v1/roots`, which has to be told which folder to watch: it must stay limited to loopback callers, validate through `RootPath.Canonicalize`, and only ever read the folder. A second endpoint that takes a path is still a finding.
- A secret, key, token or personal path committed. Committed build output (`artifacts/`, `bin/`, `obj/`) or model files that belong outside git (`models/` is ignored for this reason).

**The user's photos**

- Code that writes to, moves, renames or deletes the user's original photo files, or writes anything else into a photo folder or onto a removable volume. The catalog is read-only on the photos.
- A path, file name or EXIF value used without handling long paths, non-ASCII text, missing files, unreadable files or removable drives that disappear.
- One bad file (corrupt, unsupported, locked) that stops an indexing run instead of being recorded and skipped.

**Architecture**

- Code in `src/NeonSift.Engine`, `src/NeonSift.Presentation` or the native Windows app that breaks Native AOT: reflection-based serialization, `System.Text.Json` without the source-generated context, `Assembly.Load`, `dynamic`, built-in COM interop (use CsWin32 with `allowMarshaling: false`), or a package that is not AOT-compatible. A new trim or AOT warning that is suppressed instead of fixed counts.
- UI code that reaches the engine in any way other than `INeonSiftClient` in `src/NeonSift.Client`.
- Types that cross the engine API defined outside `src/NeonSift.Contracts`, or JSON contract changes that break existing clients with no note.
- A C# union type in an API contract. Unions do not round-trip through source-generated JSON; use a `closed record` hierarchy with `[JsonPolymorphic]` (see `spikes/UnionJson`).
- A change to the model, its preprocessing or its tokenizer that changes the vectors it produces without a new model id or version. Stored embeddings would silently stop matching new ones.
- A change to the SQLite schema with no migration for an existing catalog.

**Reliability**

- A failure that is swallowed without a log entry, an error result or a message the user can see.
- Anything of Qualcomm's (the QNN provider, `Qnn*.dll`, its license file) added to the repository, a package reference or the published app. NeonSift does not ship it; Windows installs it (design decision 11.3).
- A request from the engine to anywhere but its own clients, other than the map's pictures (next point) and the model download: `ModelFetcher` asking for the addresses fixed in `ModelSource.BuiltIn` (and following their redirects, over HTTPS only), started only by `POST /system/model` from the owner on loopback. Starting the engine and reading its state reach no server. Also Important: a file put in the models folder before its SHA-256 has been checked against the one fixed in the build; an address or a hash that can be set from configuration or from a file in the models folder; a request that carries a cookie, an account or anything about the catalog.
- A request for a map tile that can be sent before the person at the computer has turned the map on (`MapConsent`) or after they turned it off; the map turned on by anything other than `POST /map` from the owner on loopback; a tile asked of any server but the one that yes was for (`MapServer.OpenStreetMap`, or one named by `PUT /map/server` from the owner on loopback), or a redirect followed; a server address that NeonSift takes from anywhere else, in a log, or told to a paired device; a request that says more than the tile, its `ETag`, and the name NeonSift with its project page; tiles fetched that nobody is looking at; or a client that asks the map's server itself instead of the engine. Also Important: a screen that shows the map without OpenStreetMap's credit, a change to what is sent or to whom without a new `MapConsent.TermsShown`, and which tile was asked for in a log above debug level.
- Any call into Windows ML's provider catalog that can run before the person at the computer has accepted the license (`NpuConsent`), or an install started by anything other than `POST /system/npu` from the owner on loopback. Before acceptance, starting the engine asks Windows for nothing. After it, start-up only prepares and registers a provider Windows already has; it must not be given a path that installs one that is missing.
- A silent fall back from the NPU to the CPU. The active backend must be visible through `GET /system`, and tests that target the NPU must set `session.disable_cpu_ep_fallback`.
- Native or COM resources (WIC objects, ONNX Runtime sessions and values) that are not released on every path, including when an exception is thrown. The engine runs for hours over large libraries.

## Always check

Report a miss in this section as Important, except where it says Nit.

- New or changed logic in `src/NeonSift.Engine` has a test in `tests/NeonSift.Engine.Tests`. New or changed Razor components have a test in `tests/NeonSift.UI.Tests`, and logic in `src/NeonSift.Presentation` one in `tests/NeonSift.Presentation.Tests`. For the native Windows app, what a screen decides is kept out of its XAML and tested the same way; the window itself is opened by CI (`scripts/check-app-opens.ps1`, in the Native AOT job), and the description says what was tried by hand.
- A change that affects speed (indexing, search, inference) says how it was measured, or adds a case to `tests/NeonSift.Benchmarks`. A performance number added to the design document or `README.md` says what hardware it was measured on.
- Package versions live only in `Directory.Packages.props`. A new package is named in the description with its reason and license. `src/NeonSift.Presentation/Licenses/inventory.json` and the tables in `THIRD-PARTY-NOTICES.md` are written by `scripts/license-inventory.ps1` and are not edited by hand; a license stated in `eng/licenses/config.json` says where it was read.
- A new or changed model names its source and license, and the license allows redistribution. When the engine downloads it, `ModelSource.BuiltIn`, the embedded manifest, the Engine screen's words and `THIRD-PARTY-NOTICES.md` change together.
- Do not accept `#pragma warning disable`, `NoWarn` or `[UnconditionalSuppressMessage]` without a stated reason.
- Inference changes (models, execution providers, NPU, CPU fallback) say which hardware they were tried on: ARM64 or x64, NPU or CPU. CI runs on both architectures but has no NPU.
- Long-running engine work (scanning, hashing, decoding, embedding) takes a `CancellationToken` and passes it on, and does not block on async code with `.Result` or `.Wait()`.
- A change to `.github/workflows/ci.yml` says what changes in CI and how it was tried.
- Code from the design document's open decisions (section 11) follows what was decided, or the pull request says it changes the decision. A pull request that changes a decision also updates the design document.
- A change that adds or changes a command, setting or project in the layout updates `README.md`. (Nit)

## Nits

Report at most five Nits. Mismatched style with nearby code, missing XML doc comments on public members of `NeonSift.Contracts` and `NeonSift.Client`, and unclear names are Nits.

## Do not report

- Anything in `spikes/`. It is throwaway exploration code. Report only a secret, a committed model file or committed build output there.
- Style in generated code or files under `artifacts/`.
- Anything CI already fails on: compiler warnings, analyzer and code-style rules, failing tests, the Native AOT publish.
- Missing tests for code whose only job is calling an OS or hardware API that CI cannot run, when the description says how it was tried by hand.
- Exceptions swallowed in best-effort steps that say why in a comment (temp-file cleanup, optional native-library fallbacks).
- `unsafe` code as such in interop with WIC or ONNX Runtime. Report a concrete bug in it, not its presence.
