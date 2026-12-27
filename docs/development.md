# Development guide

This guide is for human contributors. Coding agents must also follow the repository-root [`AGENTS.md`](../AGENTS.md).

## Prerequisites

- .NET SDK selected by [`global.json`](../global.json) (`10.0.116` with stable feature-band roll-forward within .NET 10).
- PowerShell examples below also work with equivalent environment-variable syntax in another shell.
- Docker or a separately provisioned **disposable** PostgreSQL database for persistence gates.
- Optional host-maintained FFmpeg executable and a private working directory when testing `Skopka.Chat.Media.FFmpeg` against real media.
- AFL++ on Linux for coverage-guided fuzzing; corpus replay itself is cross-platform.
- .NET MAUI workloads on Windows for Android/Windows gates and on macOS for iOS/Mac Catalyst gates.

NuGet restore uses only the source declared in [`NuGet.Config`](../NuGet.Config). Dependency versions are centralized in [`Directory.Packages.props`](../Directory.Packages.props); package/repository metadata is centralized in [`Directory.Build.props`](../Directory.Build.props).

## Architecture

```mermaid
flowchart TD
    Protocol[Skopka.Chat.Protocol]
    Attachments[Skopka.Chat.Attachments] --> Protocol
    Client[Skopka.Chat.Client] --> Protocol
    Client --> Attachments
    ClientStorage[Skopka.Chat.Client.Storage] --> Client
    ClientSqlite[Skopka.Chat.Client.Storage.Sqlite] --> ClientStorage
    ClientMaui[Skopka.Chat.Client.Maui] --> Client
    ClientMaui --> ClientStorage
    ClientMaui --> Media
    Media[Skopka.Chat.Media] --> Client
    Ffmpeg[Skopka.Chat.Media.FFmpeg] --> Media
    UiCore[Skopka.Chat.UI.Core] --> Client
    UiBlazor[Skopka.Chat.UI.Blazor] --> UiCore
    UiMaui[Skopka.Chat.UI.Maui] --> UiCore
    HttpContract[Skopka.Chat.Transport.Http] --> Protocol
    HttpClient[Skopka.Chat.Client.Http] --> Client
    HttpClient --> Media
    HttpClient --> HttpContract
    Server[Skopka.Chat.Server] --> Protocol
    ServerCrypto[Skopka.Chat.Server.NSec] --> Server
    ServerKafka[Skopka.Chat.Server.Kafka] --> Server
    AspNet[Skopka.Chat.Server.AspNetCore] --> Server
    AspNet --> HttpContract
    Persistence[Skopka.Chat.Persistence.PostgreSql] --> Server
    Persistence --> Protocol
```

The arrows are intentional trust and dependency boundaries. In particular, Protocol is framework-independent, Server never references Client, the shared HTTP contract references Protocol only, and the HTTP client/server adapters never reference one another. Client.Storage depends only on Client; its optional SQLite adapter does not pull server persistence into the application. Media prepares plaintext only on the client before existing attachment encryption; the optional FFmpeg adapter depends on Media, not Server or storage. UI.Core references Client only; Blazor and MAUI add optional UI frameworks without pulling Server or Persistence into the client. Client.Maui contains endpoint adapters only and never becomes a dependency of Client/Storage/Media.

## Build and infrastructure-free tests

From the repository root:

```powershell
dotnet restore Skopka.Chat.sln --configfile NuGet.Config
dotnet format Skopka.Chat.sln --verify-no-changes --no-restore
dotnet build Skopka.Chat.sln --configuration Release --no-restore
dotnet test --solution Skopka.Chat.sln --configuration Release --no-build --no-restore
```

Without `SKOPKA_CHAT_POSTGRES` or `SKOPKA_CHAT_POSTGRES_TESTCONTAINERS=true`, database-backed tests are reported as skipped. This is useful for local iteration but is not a release-quality result.

## PostgreSQL gates

With Docker running, prefer the pinned Testcontainers fixture. Each test assembly starts its own PostgreSQL 18 container on a random host port and disposes it after the assembly completes:

```powershell
$env:SKOPKA_CHAT_POSTGRES_TESTCONTAINERS = 'true'
$env:SKOPKA_CHAT_POSTGRES_REQUIRED = 'true'

dotnet test --project tests/Skopka.Chat.Persistence.PostgreSql.Tests --configuration Release --no-build --no-restore
dotnet test --project tests/Skopka.Chat.Binding.Tests --configuration Release --no-build --no-restore
dotnet test --project tests/Skopka.Chat.Attachments.Tests --configuration Release --no-build --no-restore
dotnet test --project tests/Skopka.Chat.Http.IntegrationTests --configuration Release --no-build --no-restore
```

To test an external PostgreSQL deployment instead, set `SKOPKA_CHAT_POSTGRES` to an explicitly disposable database; it takes precedence over the Testcontainers flag. The tests apply migrations and create/delete rows, so never use a shared or production database. `SKOPKA_CHAT_POSTGRES_REQUIRED=true` makes a missing test database or unavailable requested container fail rather than skip.

The persistence gate covers migrations, encrypted storage, concurrent identical/conflicting submission, at-least-once polling, first-ack semantics, deterministic ordering, and TTL cleanup. The attachment gate covers its isolated migration, ciphertext-only model, bytea integrity and immutable retry/conflict behavior. The HTTP gate covers the authenticated client/server/E2EE envelope path with both in-memory and migrated PostgreSQL storage.

## Choosing tests while iterating

| Area changed | First focused project(s) | Required broader gate |
| --- | --- | --- |
| Protocol/canonical encoding | `Skopka.Chat.Protocol.Tests` | Client + in-memory integration |
| Client cryptography/receive | `Skopka.Chat.Client.Tests` | Protocol + in-memory integration |
| Client durable history/sync | `Skopka.Chat.Client.Storage.Tests` | Infrastructure-free solution suite + package consumer |
| Attachment crypto/storage | `Skopka.Chat.Client.Tests` + `Skopka.Chat.Attachments.Tests` | Both HTTP projects + required attachment PostgreSQL gate |
| Media preparation | `Skopka.Chat.Media.Tests` | Client + Client.Http + infrastructure-free solution suite |
| UI state/components | `Skopka.Chat.UI.Core.Tests` + `Skopka.Chat.UI.Blazor.Tests` | Infrastructure-free solution suite + package consumer |
| MAUI client/lifecycle/files | `Skopka.Chat.Client.Maui.Tests` | Android + Windows and iOS + Mac Catalyst matrix |
| MAUI control/XAML | `Skopka.Chat.UI.Maui.Tests` | Platform sample builds + trimming smoke + MAUI package consumer |
| Server engine | `Skopka.Chat.Server.Tests` | In-memory integration |
| HTTP client/contract | `Skopka.Chat.Client.Http.Tests` | ASP.NET Core tests + HTTP integration |
| ASP.NET Core boundary | `Skopka.Chat.Server.AspNetCore.Tests` | Client HTTP tests + HTTP integration |
| Persistent identity/session binding | `Skopka.Chat.Binding.Tests`, `Skopka.Chat.Client.Maui.Tests` | Required owned-container PostgreSQL restart/atomicity + HTTP E2EE re-login + binding fuzz corpus |
| EF model/query/migration | `Skopka.Chat.Persistence.PostgreSql.Tests` | Required PostgreSQL HTTP integration |
| PostgreSQL Outbox/Kafka events | `Skopka.Chat.Server.Tests` + `Skopka.Chat.Persistence.PostgreSql.Tests` | Required disposable-PostgreSQL crash/retry gate + deployment Kafka conformance |
| Shared HTTP JSON contracts | `Skopka.Chat.FuzzTests -- --replay .../corpus` | Both HTTP projects + AFL++ smoke |

All HTTP changes should include negative cases. The deterministic hostile-input corpus currently covers malformed/truncated JSON, media types, duplicate and unknown properties, case mismatches, missing/null values, Base64, identifiers, excessive nesting, trailing content, and every cryptographic envelope byte field.

The Media test project normally uses a fake process runner so CI does not silently depend on one native build. To certify a host-installed FFmpeg and adjacent `ffprobe`, run its synthetic photo/video conformance test explicitly:

```powershell
$env:SKOPKA_CHAT_FFMPEG = (Get-Command ffmpeg).Source
$env:SKOPKA_CHAT_FFMPEG_REQUIRED = 'true'
dotnet test --project tests/Skopka.Chat.Media.Tests --configuration Release --no-restore
```

The test checks real JPEG/H.264/AAC output, dimensions, pixel formats, metadata removal, MP4 fast-start ordering and plaintext work-directory cleanup. It generates synthetic inputs and does not read user media.

## MAUI platform gates

MAUI projects are listed in the solution for discovery but excluded from the default solution build configuration. The core Linux gate therefore remains independent of mobile workloads. Run the platform projects explicitly:

MAUI restore is configuration- and runtime-dependent: use `-p:Configuration=Release` for a separate release restore. Platform sample builds restore their selected framework/runtime graph automatically; do not pass a global `TargetFramework` to restore, because that overrides the framework of core project references. The Windows package-consumer gate downloads the core packages from the same CI run before consuming the two MAUI packages.

On macOS, `bash eng/run-maui-apple-gates.sh` runs the unsigned iOS ARM64 device build, Mac Catalyst build and trimmed Mac Catalyst publish used by CI. A failed native tool produces a bounded diagnostic annotation without hiding its failure exit code.

```powershell
dotnet workload restore samples/Skopka.Chat.Maui.Sample/Skopka.Chat.Maui.Sample.csproj
dotnet test --project tests/Skopka.Chat.Client.Maui.Tests/Skopka.Chat.Client.Maui.Tests.csproj --configuration Release
dotnet test --project tests/Skopka.Chat.UI.Maui.Tests/Skopka.Chat.UI.Maui.Tests.csproj --configuration Release
dotnet build samples/Skopka.Chat.Maui.Sample/Skopka.Chat.Maui.Sample.csproj --framework net10.0-android --configuration Release
```

Windows CI also builds the unpackaged Windows target and creates both MAUI NuGet packages, then inspects their Android/iOS/Mac Catalyst/Windows assets and restores `tests/Skopka.Chat.Maui.PackageConsumer` from those local files. macOS CI builds the iOS ARM64 device and Mac Catalyst targets and performs a trimmed Mac Catalyst publish smoke. The reviewed libsodium package has no iOS simulator native asset; signing and on-device deployment remain host responsibilities. A build on only one desktop OS is not the coordinated MAUI release gate.

Dependency audit follows the same platform boundary. Linux audits the fifty-two restored core projects through `Skopka.Chat.Core.slnf`; Windows separately audits the two MAUI packages, their two test projects and the MAUI sample after workload restore. Keep the filter synchronized with non-MAUI solution projects so adding a platform package cannot make Linux load an unsupported workload or silently remove that package from the appropriate audit.

## Coverage-guided JSON fuzzing

The `Skopka.Chat.FuzzTests` executable accepts bounded byte streams and selects one of sixteen targets: fourteen shared HTTP contracts (including directory pages and device binding), the authenticated versioned-content decoder (v1 text/reaction, v2 attachments and v3 edits), or the canonical binding-v1 decoder. Successful HTTP values, typed content and binding challenges are round-tripped. `JsonException`, `ProtocolValidationException` and `ChatContentFormatException` are expected rejection outcomes; binding targets also accept their documented `ArgumentException` validation failures. Other exceptions fail the run.

Replay committed seeds and minimized regressions on any platform:

```powershell
dotnet run --project tests/Skopka.Chat.FuzzTests --configuration Release --no-build -- --replay tests/Skopka.Chat.FuzzTests/corpus
```

Run a coverage-guided session on Linux after installing AFL++:

```bash
bash eng/run-json-fuzz-smoke.sh 60 artifacts/fuzz-local
```

The second argument is a new output directory; the script refuses to overwrite an existing path. It builds and instruments isolated Protocol, HTTP-contract and Client DLL copies with the repo-local SharpFuzz tool, so release binaries remain untouched. Protocol instrumentation is required for canonical binding seeds, which need not enter either of the other assemblies; AFL++ must observe coverage during the dry run of every seed. Minimize any crash input, add it to `tests/Skopka.Chat.FuzzTests/corpus`, add a focused regression test when possible, and only then fix the defect.

## Making a change

1. Start from a clean or understood worktree; do not erase unrelated changes.
2. Read the relevant ADR, threat-model section, owning implementation, and existing tests.
3. Add a failing regression test when practical.
4. Implement the smallest change without weakening dependency or trust boundaries.
5. Run focused tests, then the applicable broader gates.
6. Update README, compatibility, threat/limitation docs, and ADRs when behavior or assumptions change.
7. Review `git diff --check`, the complete diff, and `git status --short`.

For schema changes, generate a new EF migration. Existing migrations are append-only release history. For protocol changes, never reuse v1 semantics: introduce a new version and preserve explicit compatibility.

## Packaging and release verification

The coordinated set contains twenty-seven NuGet packages and twenty-seven symbol packages. Linux creates the twenty-five core/browser/server-trusted packages; Windows adds `Skopka.Chat.Client.Maui` and `Skopka.Chat.UI.Maui` after building all package target frameworks. CI combines the artifacts and rejects missing or extra versioned files:

```powershell
dotnet pack Skopka.Chat.sln --configuration Release --no-build --no-restore --property:ContinuousIntegrationBuild=true
dotnet pack src/Skopka.Chat.Client.Maui/Skopka.Chat.Client.Maui.csproj --configuration Release --no-build --no-restore
dotnet pack src/Skopka.Chat.UI.Maui/Skopka.Chat.UI.Maui.csproj --configuration Release --no-build --no-restore
```

For a committed release, run `pack` after the release commit. MSBuild may otherwise retain a package created before the commit, leaving stale `<repository commit>` metadata. Recreate the versioned packages and inspect a `.nuspec`, for example:

```powershell
$packageVersion = dotnet msbuild src/Skopka.Chat.Protocol/Skopka.Chat.Protocol.csproj -getProperty:PackageVersion -nologo
tar -xOf "artifacts/packages/Skopka.Chat.Transport.Http.$packageVersion.nupkg" Skopka.Chat.Transport.Http.nuspec
```

Package creation does not imply publication. CI uploads `.nupkg` and `.snupkg` files only as short-lived workflow artifacts. The excluded `tests/Skopka.Chat.PackageConsumer` proves consumption of the twenty-four native core and server-trusted assemblies (the browser package has a separate published-WASM consumer); `tests/Skopka.Chat.Maui.PackageConsumer` proves Android consumption of the two platform packages. See [`releasing.md`](releasing.md) for the protected tag workflow.

## Security review prompts

Before opening a change for review, ask:

- Can plaintext, private keys, access tokens, attacker-controlled JSON, or remote error bodies reach logs or exceptions?
- Is validation performed before persistence, expensive parsing, or cryptographic work?
- Does the change alter canonical bytes, identity binding, retry/idempotency, acknowledgement, ordering, retention, or revocation semantics?
- Are request/response and decoded-field sizes bounded?
- Does a concurrency test need independent `DbContext` instances?
- Does documentation still state the v1 security ceiling and host responsibilities accurately?

The current guarantees and known gaps are documented in [`threat-model.md`](threat-model.md), [`security-self-review.md`](security-self-review.md), and [`mvp-limitations.md`](mvp-limitations.md).

## Browser runtime gate

Use [docs/browser.md](browser.md) for the standalone WebAssembly sample and
`node eng/browser/run-gate.mjs` for real Chromium/Firefox, native interoperability,
protected IndexedDB/crash/retry and cookie BFF tests. Browser package consumption
is a separate gate because Client.Browser targets net10.0-browser, not native net10.0.

After the Release build, use the same Playwright installation to run
`node eng/browser/server-trusted-tests.mjs`. It starts the in-memory sample on loopback port 5217
and checks live replies, draft references, file selection, narrow layouts, following new messages, reloading a full history,
prepending older messages and the observer view in Chromium and Firefox.

## Timeline load test

Use the browser gate's Playwright installation. From the repository root publish the two synthetic
fixtures to a fresh directory, then run them sequentially on loopback ports 5288 and 5289.

```powershell
dotnet publish tests/TimelineLoad/Client -c Release -o artifacts/timeline/local/Client -p:PublishTrimmed=false -p:BlazorEnableCompression=false -p:RestoreConfigFile="$PWD/NuGet.Config"
dotnet publish tests/TimelineLoad/Server -c Release -o artifacts/timeline/local/Server -p:PublishTrimmed=false -p:BlazorEnableCompression=false -p:RestoreConfigFile="$PWD/NuGet.Config"
node eng/browser/timeline-load.mjs local Client 5000 3
node eng/browser/timeline-load.mjs local Server 5000 3
node eng/browser/timeline-load.mjs local Server 5000 3 sessions
node eng/browser/timeline-load.mjs local Client 1000 1 checks
node eng/browser/timeline-load.mjs local Server 1000 1 checks
node eng/browser/timeline-load.mjs local Client 1000 1 interaction
node eng/browser/timeline-load.mjs local Server 1000 1 interaction
node eng/browser/timeline-load.mjs local Client 10000 3 reactions
dotnet artifacts/timeline/local/Server/LoadServer.dll --Rows 10000 --MeasureModel true
node eng/browser/timeline-load.mjs local Client 5000 1 cycles
node eng/browser/timeline-load.mjs local Server 5000 1 cycles
node eng/browser/timeline-load.mjs local Client 10000 1 soak
node eng/browser/timeline-load.mjs local Client 500 1 fallback
node eng/browser/timeline-load.mjs local Server 500 1 fallback
```

For larger histories, the following PowerShell examples use one synthetic attachment per four
messages. The browser scenarios measure rendered metadata and captions. The separate in-memory
server model scenario uploads actual synthetic bytes, sends the messages, authorizes a second
participant to download the files and verifies every byte. It also checks the loaded page order,
attachment counts and previous snapshot after 100 sends. The file set includes small text files
and a 256 KiB payload every thousandth message. No file is written to disk.

```powershell
dotnet artifacts/timeline/local/Server/LoadServer.dll --Rows 100000 --FileRoundTrips true --MeasureModel true
$env:CHAT_LOAD_ATTACHMENTS='1'
node eng/browser/timeline-load.mjs local Client 50000 2
node eng/browser/timeline-load.mjs local Client 100000 2
node eng/browser/timeline-load.mjs local Server 100000 1
node eng/browser/timeline-load.mjs local Client 100000 1 keyboard
node eng/browser/timeline-load.mjs local Client 100000 1 switch
$env:CHAT_LOAD_WIDTH='360'
$env:CHAT_LOAD_BROWSER='firefox'
node eng/browser/timeline-load.mjs local Client 100000 1
$env:CHAT_LOAD_WIDTH='1200'
$env:CHAT_LOAD_BROWSER='chromium'
$env:CHAT_LOAD_LIVE='1'
$env:CHAT_LOAD_SECONDS='1800'
node eng/browser/timeline-load.mjs local Client 100000 1 soak
Remove-Item Env:CHAT_LOAD_ATTACHMENTS,Env:CHAT_LOAD_WIDTH,Env:CHAT_LOAD_BROWSER,Env:CHAT_LOAD_LIVE,Env:CHAT_LOAD_SECONDS
```

The client feeds synthetic events directly into the WebAssembly presentation model. The server
uses an in-memory engine with a synthetic participant and no external database. Client load time
starts after WASM startup. Server load time covers paging after the first 100 rows. Both finish
after two animation frames. Use the same computer, browser, viewport and publication settings
for comparisons. Each JSON line describes one fresh browser and fixture. Set `CHAT_LOAD_BROWSER=firefox`
for Firefox. Chromium also reports DOM counters, JS heap and, on Windows, renderer working sets
after requesting JS garbage collection. Working sets include shared pages.

The scroll runs measure animation frame callbacks during 3.2 seconds of scripted movement, then
repeat with six sends. Frame intervals and draft-clear latencies are in milliseconds. These are
browser main-thread measurements, not display hardware or network delivery timings. The optional
`keyboard` scenario exercises Tab and Shift+Tab across more than one window of rows. The Chromium
client `switch` scenario alternates ten times between half and full history size in the same page,
sampling after forced collections. A weak reference checks that the previous view model has been
released. Set `CHAT_LOAD_WIDTH` to 320–2560 CSS pixels (default 1200).
The history size range is 100–100000. Use at least 500 rows for keyboard navigation or switching.
The full-rendering `fallback` test is limited to 10000 rows. The optional `checks` scenario exercises
anchors, jumps and keyboard access. The `interaction` scenario uses
wheel input, checks the same row at 360 and 1200 CSS pixels and saves screenshots under the
publication tag's `screens` directory. On the client it also checks a reaction, an edit with
a reply and both single and burst arrivals across the 192-row threshold. For the scroll runs,
`shifts` counts changes to the first mounted index and `lost` counts sampled anchors removed
on such frames. The harness reports p95, p99 and counts of intervals above 25, 33⅓ and 50 ms.
`reactions` times 30 distinct client actions, each from programmatic click to the first frame
callback observing the selected state. The controls may be outside the visible viewport.

`--MeasureModel true` runs the in-memory server fixture without opening a browser or listening
on a port. It measures paging after the first page, then 100 sequential sends, and checks
snapshot stability and sequence order. Byte counts are process-wide cumulative managed allocations
during each phase, including the test engine and scopes. They do not measure retained memory.

The `sessions` scenario opens eight
circuits for the same synthetic user on the newest page, sends eight messages per circuit and waits for
all 64 unique messages on every page. This is a local concurrency check, not a production capacity estimate.
In Chromium, `cycles` makes five scrollbar jumps per pass. It samples memory every five passes
through pass 100, every 25 passes after that and at the end. On Windows, `privateMiB` reports
the sum of renderer private bytes. `added` counts DOM insertions including moves, while
`createdRows` counts previously unseen article elements added to the feed after initial load.
The observer uses a weak set so the measurement does not keep removed rows alive.
The WebAssembly fixture also requests managed garbage collection and reports the estimated live managed heap
and the size of WebAssembly linear memory buffers. These values overlap and must not be added together.
Set `CHAT_LOAD_CYCLES` to a multiple of five from 5 through 1000 to change the default of 15 passes.
For example, 500 passes give 2500 jumps. The separate Chromium `soak` test scrolls continuously
for two minutes by default at 16,000 CSS pixels per second and reverses at the ends. Set
`CHAT_LOAD_SECONDS` to 60–10800 for a different duration. Set `CHAT_LOAD_LIVE=1` to send
one local message every five seconds during this scenario. To stress the local send path, set
`CHAT_LOAD_INTERVAL_MS` to 100–5000 (default 5000). For example, 60 seconds with a 125 ms
interval gives 480 sends. The client also reports cumulative managed allocations across
the movement, separate from the retained heap after collection. Per-minute frame statistics are
computed after the last measured frame. The test does not request garbage collection during
movement. On Windows a separate PowerShell process samples the renderer
working set and private bytes once a second. Compare the distribution during scrolling with the
values immediately after scrolling and again after collection. Browser working sets can retain
allocator pages even with stable live object counts.
Use `fallback` to check that the entire loaded list renders when the timeline module is unavailable.
