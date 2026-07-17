# web.config-XML-driven test harness (Phase 3.2)

## Problem

`test/Webforms.Tests/HostedTestBase.cs` only lets a test configure services via a C# `servicesConfigure`
callback — there's no way to feed a test a raw `<configuration>...</configuration>` XML fixture. Separately,
`WebConfigConfigurationProvider` (`src/Config/WebConfigConfigurationProvider.cs`) only flattens
`<appSettings>` and `<connectionStrings>` into `IConfiguration` keys; it has no support for `<system.web>`
at all. Without both pieces, sub-phases 3.3-3.7 (`CompilationSection`, `<pages>`, `<compilation>`,
`<httpHandlers>`, `<httpModules>` config wiring) would have no way to write real, verifiable tests — any
config-driven behavior they add would be exercised only via hand-built C# objects, not actual web.config XML,
which is the whole point of those sub-phases.

## Goals

- A test can supply raw `<system.web>` web.config XML and assert on the resulting `IConfiguration` /
  `IOptions<T>` values inside a real hosted test server.
- Reuse existing, already-shipping .NET infrastructure instead of hand-writing XML-to-config flattening.
- Minimal surface change: extend what's there rather than add parallel helper types.

## Design

### 1. `WebConfigConfigurationProvider`: flatten `<system.web>` generically

Add a `ReadSystemWeb(XmlDocument doc, Dictionary<string, string?> data)` step to `ReadSettings`, alongside
the existing `ReadAppSettings`/`ReadConnectionStrings` calls.

Rather than hand-writing a recursive element/attribute walker, reuse
`Microsoft.Extensions.Configuration.Xml` (new `PackageReference` in `src/Config/Config.csproj`) — the same
first-party library ASP.NET Core itself uses for XML configuration sources. It already implements exactly
the flattening convention needed (attributes and text become keys; repeated sibling elements become
numerically-indexed keys, e.g. `assemblies:0:assembly`, `assemblies:1:assembly`), matching how
`IConfiguration`/`.Bind()` expects collections to look.

Implementation: select the `/configuration/system.web` node (no-op if absent, same pattern as the existing
methods' null checks), serialize just that subtree to a `MemoryStream`, run it through
`new ConfigurationBuilder().AddXmlStream(stream).Build()`, then copy every resulting key into `data` prefixed
with `system.web:` (e.g. `system.web:pages:enableSessionState`, `system.web:compilation:assemblies:0:assembly`).

This keeps `WebConfigConfigurationProvider` as the single place that owns merging all of web.config into one
flat `IConfiguration`-compatible dictionary, while delegating the actual XML-flattening algorithm to the BCL
package instead of reimplementing it.

### 2. `HostedTestBase`: accept an optional web.config XML fixture

`CreateHostAsync<TPage>` changes from `private static` to `protected static` (matching the visibility of
`RunPage`/`RunPostBack`/etc., which test subclasses already call directly) and gains a new optional parameter:

```csharp
protected static async Task<IHost> CreateHostAsync<TPage>(
    Action<IServiceCollection>? servicesConfigure = null,
    string? webConfigXml = null)
    where TPage : Page, new()
```

When `webConfigXml` is supplied:
- Write it to a temp file (`Path.GetTempFileName()`; `WebConfigSource` takes an arbitrary path, no specific
  extension required).
- Insert a `WebConfigSource` pointed at that temp file via `.ConfigureAppConfiguration(...)` on the
  `IHostBuilder`, before `ConfigureWebHost` — mirroring how `ConfigurationManagerExtensions.UseWebConfig`
  already wires it up in production, so tests exercise the identical loading path as real apps.
- Register cleanup of the temp file on `IHostApplicationLifetime.ApplicationStopped`, which already fires
  during the existing `using var host = ...` disposal pattern every call site uses — no new disposable
  wrapper type needed.

This single change satisfies both needs:
- Pure config-assertion tests (3.3-3.7) call `CreateHostAsync<TPage>(webConfigXml: "...")` directly and get
  back the `IHost`, from which they call `host.Services.GetRequiredService<IOptions<PagesSection>>()` etc. —
  no page rendering required.
- `RunPage`/`RunPostBack`/`RunAsyncPostBack` each gain a passthrough optional `webConfigXml` parameter so
  tests that want both a rendered page *and* config-driven behavior in the same call can still use the
  familiar entry points.

`TPage` stays required (as it already is on every other `HostedTestBase` method) — config-only tests can
reuse any existing minimal test page rather than introducing a page-less host variant, keeping this change
additive instead of restructuring the base class's shape.

## Data flow

```
raw web.config XML string (test fixture)
  -> temp file
  -> WebConfigSource / WebConfigConfigurationProvider.Load
       -> ReadAppSettings, ReadConnectionStrings (existing, unchanged)
       -> ReadSystemWeb (new): system.web subtree -> Microsoft.Extensions.Configuration.Xml -> flattened,
          prefixed keys merged into the provider's Data
  -> available on IConfiguration inside the hosted test server
  -> (3.3-3.7, future work) AddOptions<T>().Bind(configuration.GetSection("system.web:...")) populates
     IOptions<PagesSection> / IOptions<CompilationSection> / etc.
```

## Error handling

No new error handling needed. A missing `<system.web>` element is a no-op, matching the existing
`ReadAppSettings`/`ReadConnectionStrings` null-check pattern. Malformed XML continues to surface via the
existing `FormatException("Failed to read from web.config", e)` wrapper in `Load`.

## Testing

- New provider-level tests (e.g. `test/Webforms.Tests/WebConfigConfigurationProviderTests.cs`) verifying:
  - A simple attribute case: `<system.web><pages enableSessionState="True" /></system.web>` produces
    `configuration["system.web:pages:enableSessionState"] == "True"`.
  - A repeated-element case: `<compilation><assemblies><add assembly="Foo"/><add assembly="Bar"/></assemblies></compilation>`
    produces indexed keys `system.web:compilation:assemblies:0:assembly` / `:1:assembly`.
- One end-to-end acceptance test using the new `webConfigXml` parameter on an existing `HostedTestBase`
  method (e.g. `RunPage`), confirming the flattened value is actually visible via `IConfiguration` inside a
  real running host — not just unit-tested against the provider in isolation. This matches the "verify
  empirically, end-to-end" lesson from Phase 1/2 (see `docs/compatibility-roadmap.md`).

## Non-goals

- Binding `<system.web>` config values onto `PagesSection`/`CompilationSection`/etc. POCOs — that's the job
  of sub-phases 3.3-3.7, each of which will add its own `AddOptions<T>().Bind(...)` wiring against the keys
  this harness now makes available.
- A page-less test host variant — out of scope; not needed by any planned sub-phase.
