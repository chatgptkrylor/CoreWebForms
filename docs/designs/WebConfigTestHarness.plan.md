# web.config-XML Test Harness (Phase 3.2) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let tests feed raw `<system.web>` web.config XML into a real hosted test server and assert on the resulting `IConfiguration` values, unblocking sub-phases 3.3-3.7 of the compatibility roadmap.

**Architecture:** `WebConfigConfigurationProvider` gains a step that extracts the `<system.web>` subtree and flattens it into `IConfiguration` keys by delegating to `Microsoft.Extensions.Configuration.Xml` (an existing first-party package, not hand-written recursion). `HostedTestBase.CreateHostAsync` is widened to `protected` and gains an optional `webConfigXml` parameter that writes the XML to a temp file and wires it in via the already-public `UseWebConfig(IHostBuilder, ...)` extension — the same production code path apps use — with cleanup on host shutdown.

**Tech Stack:** .NET 9, ASP.NET Core generic host + `TestServer`, MSTest, `Microsoft.Extensions.Configuration.Xml`.

## Global Constraints

- Target framework for all touched projects: `net9.0` (no changes to `TargetFrameworks`).
- New `Microsoft.Extensions.Configuration.Xml` package pinned to `9.0.18` (not `9.0.4`, which is what `System.Configuration.ConfigurationManager` uses elsewhere in this file — `9.0.4` pulls in a transitive `System.Security.Cryptography.Xml` with two known high-severity CVEs (GHSA-37gx-xxp4-5rgx, GHSA-w3x6-4m5h-cxqf); `9.0.18` has no such advisory and produces identical flattening behavior, confirmed empirically).
- No binding of `<system.web>` values onto `PagesSection`/`CompilationSection`/etc. POCOs in this plan — that's sub-phases 3.3-3.7. This plan only makes the flattened keys available via `IConfiguration`.
- No page-less test-host variant — every `HostedTestBase` entry point stays generic over `TPage`, consistent with existing methods.
- This entire plan is one PR (sub-phase 3.2), matching the roadmap's "each sub-phase lands as its own reviewable PR" cadence.
- Reference: `docs/designs/WebConfigTestHarness.md` (approved design doc this plan implements) and `docs/compatibility-roadmap.md` (sub-phase 3.2 section).

---

### Task 1: Add `Microsoft.Extensions.Configuration.Xml` package reference

**Files:**
- Modify: `src/Config/Config.csproj`

**Interfaces:**
- Produces: `Microsoft.Extensions.Configuration.Xml`'s `AddXmlStream(this IConfigurationBuilder, Stream)` extension method (namespace `Microsoft.Extensions.Configuration`), consumed by Task 2.

- [ ] **Step 1: Add the package reference**

In `src/Config/Config.csproj`, add the new `PackageReference` next to the existing one:

```xml
  <ItemGroup>
    <PackageReference Include="System.Configuration.ConfigurationManager" Version="9.0.4" />
    <PackageReference Include="Microsoft.Extensions.Configuration.Xml" Version="9.0.18" />
  </ItemGroup>
```

- [ ] **Step 2: Verify it restores**

Run: `~/.dotnet/dotnet restore src/Config/Config.csproj`
Expected: `Restore succeeded` with no errors, and no `NU1903` vulnerability warning (if one appears, the version pin is wrong).

- [ ] **Step 3: Commit**

```bash
git add src/Config/Config.csproj
git commit -m "Add Microsoft.Extensions.Configuration.Xml package reference"
```

> **STATUS: already done, but with the wrong version.** This task was executed and committed (`fea8499`) before the `9.0.4` → `9.0.18` correction above was discovered. Task 3 includes a fix-up step that bumps the pinned version in the already-committed `Config.csproj` as its own commit — no need to redo Task 1 itself.

---

### Task 2: Flatten `<system.web>` into `IConfiguration` keys

**Files:**
- Modify: `src/Config/WebConfigConfigurationProvider.cs`
- Test: `test/Webforms.Tests/WebConfigTests.cs` (new file, also used by Task 3/4 — created here, extended later)
- Modify: `test/Webforms.Tests/Webforms.Tests.csproj` (add `ProjectReference` to `Config.csproj` — required for `UseWebConfig`, used starting Task 3, but the reference is needed for the project to build once `WebConfigTests.cs` exists, so add it now)

**Interfaces:**
- Consumes: `Microsoft.Extensions.Configuration.Xml`'s `AddXmlStream` (Task 1).
- Produces: `WebConfigConfigurationProvider` now populates `system.web:*`-prefixed keys in its `Data` dictionary whenever the loaded web.config XML contains a `<system.web>` element. No public API changes — this is internal parsing behavior, observed indirectly through `IConfiguration` once a host loads a web.config via `UseWebConfig` (Task 3 wires the test harness to exercise this).

Note on test strategy: `WebConfigConfigurationProvider` and `WebConfigSource` are both `internal sealed class` in `src/Config`, so tests can't `new` them up directly from the `Webforms.Tests` assembly. Instead, tests go through the existing **public** `ConfigurationManagerExtensions.UseWebConfig(this IHostBuilder, string path, bool isOptional)` extension (`src/Config/ConfigurationManagerExtensions.cs:41`) — the same entry point production code uses — via `HostedTestBase.CreateHostAsync` (built in Task 3). That means Task 2's own test is written now but only compiles/passes once Task 3 lands `CreateHostAsync`'s `webConfigXml` parameter; the two tasks are committed together in practice, but are kept as separate reviewable steps below since they're separate concerns (parsing vs. test-harness plumbing).

- [ ] **Step 1: Add `ProjectReference` to `Config.csproj` in the test project**

In `test/Webforms.Tests/Webforms.Tests.csproj`, add to the existing `ProjectReference` `ItemGroup`:

```xml
  <ItemGroup>
    <ProjectReference Include="..\..\src\Config\Config.csproj" />
    <ProjectReference Include="..\..\src\Extensions\Extensions.csproj" />
    <ProjectReference Include="..\..\src\Handlers\Handlers.csproj" />
    <ProjectReference Include="..\..\src\WebForms\WebForms.csproj" />
  </ItemGroup>
```

- [ ] **Step 2: Write the failing test**

Create `test/Webforms.Tests/WebConfigTests.cs`:

```csharp
// MIT License.

using System.Web.UI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WebForms.Tests;

[TestClass]
public class WebConfigTests : HostedTestBase
{
    [TestMethod]
    public async Task SystemWebAttributesAreFlattenedIntoConfiguration()
    {
        // Arrange
        const string webConfigXml = """
            <configuration>
              <system.web>
                <pages enableSessionState="True" />
              </system.web>
            </configuration>
            """;

        // Act
        using var host = await CreateHostAsync<EmptyPage>(webConfigXml: webConfigXml);
        var configuration = host.Services.GetRequiredService<IConfiguration>();

        // Assert
        Assert.AreEqual("True", configuration["system.web:pages:enableSessionState"]);
    }

    [TestMethod]
    public async Task RepeatedSystemWebElementsAreFlattenedAsIndexedArray()
    {
        // Arrange
        const string webConfigXml = """
            <configuration>
              <system.web>
                <compilation>
                  <assemblies>
                    <add assembly="Foo" />
                    <add assembly="Bar" />
                  </assemblies>
                </compilation>
              </system.web>
            </configuration>
            """;

        // Act
        using var host = await CreateHostAsync<EmptyPage>(webConfigXml: webConfigXml);
        var configuration = host.Services.GetRequiredService<IConfiguration>();

        // Assert
        Assert.AreEqual("Foo", configuration["system.web:compilation:assemblies:add:0:assembly"]);
        Assert.AreEqual("Bar", configuration["system.web:compilation:assemblies:add:1:assembly"]);
    }

    private sealed class EmptyPage : Page
    {
    }
}
```

> **Correction:** the keys above use `assemblies:add:0:assembly` / `assemblies:add:1:assembly` (the repeated element's own tag name `add` stays in the key), not `assemblies:0:assembly` as an earlier draft of this plan had it — confirmed empirically against `Microsoft.Extensions.Configuration.Xml`'s actual flattening output for repeated sibling elements. If Task 2 was already committed with the wrong assertions (`assemblies:0:assembly`), Task 3 includes a fix-up step for `WebConfigTests.cs` as its own commit.

This won't compile yet: `CreateHostAsync` doesn't accept a `webConfigXml` parameter until Task 3. That's expected — Steps 3-4 below implement the provider-side parsing in isolation via a small throwaway harness so this task's core logic (the flattening) can be verified before Task 3 exists. Skip running this specific test file until Task 3 lands; instead verify the parsing directly:

- [ ] **Step 3: Verify current behavior lacks `system.web` support (sanity check)**

Run: `~/.dotnet/dotnet build test/Webforms.Tests/Webforms.Tests.csproj`
Expected: Build FAILS — `CreateHostAsync` does not have a parameter named `webConfigXml` (confirms Task 3 is required next; this is the expected failing state, not a bug to fix in this task).

- [ ] **Step 4: Implement `ReadSystemWeb` in `WebConfigConfigurationProvider`**

In `src/Config/WebConfigConfigurationProvider.cs`, add the call in `ReadSettings` and the new method:

```csharp
    private static Dictionary<string, string?> ReadSettings(Stream stream)
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        var doc = new XmlDocument();
        doc.Load(stream);

        ReadAppSettings(doc, data);
        ReadConnectionStrings(doc, data);
        ReadSystemWeb(doc, data);

        return data;
    }
```

```csharp
    private static void ReadSystemWeb(XmlDocument doc, Dictionary<string, string?> data)
    {
        var systemWeb = doc.SelectSingleNode("/configuration/system.web");

        if (systemWeb is null)
        {
            return;
        }

        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            systemWeb.WriteTo(writer);
        }

        stream.Position = 0;

        var configuration = new ConfigurationBuilder().AddXmlStream(stream).Build();

        foreach (var (key, value) in configuration.AsEnumerable())
        {
            if (value is not null)
            {
                data[$"system.web:{key}"] = value;
            }
        }
    }
```

Add this method directly below `ReadConnectionStrings` in the same file. No new `using` directives needed — `ConfigurationBuilder`, `AddXmlStream`, and `AsEnumerable` all resolve from the `Microsoft.Extensions.Configuration` namespace the file is already declared in, and `XmlWriter`/`MemoryStream` come from the existing `using System.Xml;`/`System.IO` (implicit usings are NOT enabled in `src/Config/Config.csproj` — check the file's existing `using System.IO;` at the top is already present, confirmed at line 5 of the current file).

- [ ] **Step 5: Commit (parsing implemented, harness wiring comes next)**

```bash
git add src/Config/WebConfigConfigurationProvider.cs test/Webforms.Tests/Webforms.Tests.csproj test/Webforms.Tests/WebConfigTests.cs
git commit -m "Flatten system.web XML into IConfiguration keys via Microsoft.Extensions.Configuration.Xml"
```

(This commit intentionally leaves `WebConfigTests.cs` non-compiling until Task 3 — it's one PR, so the working tree doesn't need to build at every intermediate commit, but Task 3 must land before pushing/opening the PR. Do not run the full test suite between Task 2 and Task 3.)

---

### Task 3: Wire `webConfigXml` into `HostedTestBase.CreateHostAsync`

**Files:**
- Modify: `test/Webforms.Tests/HostedTestBase.cs`
- Modify: `src/Config/WebConfigSource.cs` (bug fix, discovered while implementing this task — see Step 0)
- Modify: `src/Config/Config.csproj` (version fix-up — see Step 0a)
- Modify: `test/Webforms.Tests/WebConfigTests.cs` (test-assertion fix-up — see Step 0b)

**Interfaces:**
- Consumes: `ConfigurationManagerExtensions.UseWebConfig(this IHostBuilder, string path = "web.config", bool isOptional = true)` — public, `src/Config/ConfigurationManagerExtensions.cs:41`.
- Produces: `CreateHostAsync<TPage>(Action<IServiceCollection>? servicesConfigure = null, string? webConfigXml = null)` — now `protected static`, returns `Task<IHost>`. Consumed by Task 2's tests and by `RunPage`/`RunPostBack`/`RunAsyncPostBack` (this task) and by future 3.3-3.7 tests calling it directly for config-only assertions.

- [ ] **Step 0: Fix `WebConfigSource.Build` to resolve absolute paths correctly**

`WebConfigSource` (`src/Config/WebConfigSource.cs`) is a `FileConfigurationSource`. Its `Build` only calls `EnsureDefaults(builder)`, which sets `FileProvider ??= builder.GetFileProvider()` — a `PhysicalFileProvider` rooted at the host's content root. For a *relative* path (the production default, `"web.config"`), that's correct. But `HostedTestBase` needs to pass an *absolute* temp-file path, and `PhysicalFileProvider` treats any subpath — including one starting with `/` — as relative to its own root, so `/tmp/tmpXXXX.tmp` resolves to `{content-root}/tmp/tmpXXXX.tmp` and the file is never found (confirmed empirically: `FileNotFoundException`).

`FileConfigurationSource.ResolveFileProvider()` is the framework's fix for exactly this: for a rooted `Path` and a null `FileProvider`, it splits `Path` into a directory + filename and builds a `PhysicalFileProvider` rooted at that directory. Built-in sources like `AddJsonFile`/`AddXmlFile` call it internally; `WebConfigSource` currently doesn't. Critically, it must run **before** `EnsureDefaults`, not after — `EnsureDefaults` unconditionally sets a non-null `FileProvider` first if called first, and `ResolveFileProvider()` only acts when `FileProvider` is still null (confirmed empirically: calling it after `EnsureDefaults` has no effect and the file still isn't found).

In `src/Config/WebConfigSource.cs`, change:

```csharp
    public override IConfigurationProvider Build(IConfigurationBuilder builder)
    {
        EnsureDefaults(builder);
        return new WebConfigConfigurationProvider(this);
    }
```

to:

```csharp
    public override IConfigurationProvider Build(IConfigurationBuilder builder)
    {
        ResolveFileProvider();
        EnsureDefaults(builder);
        return new WebConfigConfigurationProvider(this);
    }
```

This only changes behavior for absolute paths (like our new temp-file fixtures) — the existing relative `"web.config"` default is untouched, since `ResolveFileProvider()` is a no-op when `Path` isn't rooted.

Commit this alone first:

```bash
git add src/Config/WebConfigSource.cs
git commit -m "Fix WebConfigSource to resolve absolute config paths"
```

- [ ] **Step 0a: Fix the `Microsoft.Extensions.Configuration.Xml` version pin**

Task 1 (already committed as `fea8499`) pinned `Microsoft.Extensions.Configuration.Xml` to `9.0.4`, which pulls in a transitive `System.Security.Cryptography.Xml` with two known high-severity CVEs (NU1903: GHSA-37gx-xxp4-5rgx, GHSA-w3x6-4m5h-cxqf). In `src/Config/Config.csproj`, change:

```xml
    <PackageReference Include="Microsoft.Extensions.Configuration.Xml" Version="9.0.4" />
```

to:

```xml
    <PackageReference Include="Microsoft.Extensions.Configuration.Xml" Version="9.0.18" />
```

Run `~/.dotnet/dotnet restore src/Config/Config.csproj` and confirm no `NU1903` warning appears. Commit alone:

```bash
git add src/Config/Config.csproj
git commit -m "Bump Microsoft.Extensions.Configuration.Xml to 9.0.18 to avoid a transitive CVE"
```

- [ ] **Step 0b: Fix the wrong key assertions in `WebConfigTests.cs`**

Task 2 (already committed as `0db1bfa`) asserted the wrong flattened key shape for repeated elements. `Microsoft.Extensions.Configuration.Xml` keeps the repeated element's own tag name in the key (confirmed empirically): the real keys are `system.web:compilation:assemblies:add:0:assembly` / `add:1:assembly`, not `system.web:compilation:assemblies:0:assembly` / `1:assembly`. In `test/Webforms.Tests/WebConfigTests.cs`, in `RepeatedSystemWebElementsAreFlattenedAsIndexedArray`, change:

```csharp
        Assert.AreEqual("Foo", configuration["system.web:compilation:assemblies:0:assembly"]);
        Assert.AreEqual("Bar", configuration["system.web:compilation:assemblies:1:assembly"]);
```

to:

```csharp
        Assert.AreEqual("Foo", configuration["system.web:compilation:assemblies:add:0:assembly"]);
        Assert.AreEqual("Bar", configuration["system.web:compilation:assemblies:add:1:assembly"]);
```

Don't commit yet — this file is also touched by Step 1 below; both land in Step 3's commit.

- [ ] **Step 1: Change `CreateHostAsync`'s signature and implementation**

In `test/Webforms.Tests/HostedTestBase.cs`, replace:

```csharp
    private static async Task<IHost> CreateHostAsync<TPage>(Action<IServiceCollection>? servicesConfigure)
        where TPage : Page, new()
    {
        return await Host.CreateDefaultBuilder()
            .ConfigureWebHost(app =>
            {
```

with:

```csharp
    protected static async Task<IHost> CreateHostAsync<TPage>(Action<IServiceCollection>? servicesConfigure = null, string? webConfigXml = null)
        where TPage : Page, new()
    {
        var builder = Host.CreateDefaultBuilder();
        string? webConfigPath = null;

        if (webConfigXml is not null)
        {
            webConfigPath = Path.GetTempFileName();
            File.WriteAllText(webConfigPath, webConfigXml);
            builder.UseWebConfig(webConfigPath, isOptional: false);
        }

        var host = await builder
            .ConfigureWebHost(app =>
            {
```

Then, after the existing `.StartAsync();` call at the end of the method (currently the method's `return await ... .StartAsync();`), change it to capture the host and register cleanup before returning:

```csharp
                servicesConfigure?.Invoke(services);

            });
        })
        .StartAsync();

        if (webConfigPath is not null)
        {
            host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped.Register(() => File.Delete(webConfigPath));
        }

        return host;
    }
```

(The middle of the method — `.ConfigureWebHost(app => { app.UseTestServer(); ... });` — is unchanged; only the method signature, the `var builder = ...` setup before it, and the `return` at the end change.)

- [ ] **Step 2: Run Task 2's tests to verify they now pass**

Run: `~/.dotnet/dotnet test test/Webforms.Tests/Webforms.Tests.csproj --filter "ClassName=WebForms.Tests.WebConfigTests"`
Expected: `Passed! - Failed: 0, Passed: 2, Skipped: 0`

- [ ] **Step 3: Commit**

```bash
git add test/Webforms.Tests/HostedTestBase.cs test/Webforms.Tests/WebConfigTests.cs
git commit -m "Let HostedTestBase.CreateHostAsync accept a web.config XML fixture"
```

---

### Task 4: Thread `webConfigXml` through `RunPage`/`RunPostBack`/`RunAsyncPostBack`

**Files:**
- Modify: `test/Webforms.Tests/HostedTestBase.cs`
- Modify: `test/Webforms.Tests/WebConfigTests.cs`

**Interfaces:**
- Consumes: `CreateHostAsync<TPage>(Action<IServiceCollection>?, string?)` from Task 3.
- Produces: `RunPage<TPage>(Action<IServiceCollection>? servicesConfigure = null, string? path = null, string? webConfigXml = null)`, `RunPostBack<TPage>(IDictionary<string,string> formValues, Action<IServiceCollection>? servicesConfigure = null, string? path = null, string? webConfigXml = null)`, `RunAsyncPostBack<TPage>(...)` with the same new trailing parameter. All existing call sites remain source-compatible (new parameter is trailing and optional).

- [ ] **Step 1: Write the failing test**

Add to `test/Webforms.Tests/WebConfigTests.cs` (inside the `WebConfigTests` class, after the two existing test methods):

```csharp
    [TestMethod]
    public async Task RunPageAcceptsWebConfigXmlWithoutAffectingRenderedOutput()
    {
        // Arrange
        const string webConfigXml = """
            <configuration>
              <system.web>
                <pages enableSessionState="True" />
              </system.web>
            </configuration>
            """;

        // Act
        var result = await RunPage<EmptyPage>(webConfigXml: webConfigXml);

        // Assert
        Assert.AreEqual(string.Empty, result);
    }
```

- [ ] **Step 2: Run it to verify it fails**

Run: `~/.dotnet/dotnet build test/Webforms.Tests/Webforms.Tests.csproj`
Expected: Build FAILS — `RunPage` has no parameter named `webConfigXml`.

- [ ] **Step 3: Add the passthrough parameter to `RunPage`**

In `test/Webforms.Tests/HostedTestBase.cs`, replace:

```csharp
    protected async Task<string> RunPage<TPage>(Action<IServiceCollection>? servicesConfigure = null, string? path = null)
        where TPage : Page, new()
    {
        using var host = await CreateHostAsync<TPage>(servicesConfigure);
        using var client = host.GetTestClient();

        return await client.GetStringAsync(path ?? "/");
    }
```

with:

```csharp
    protected async Task<string> RunPage<TPage>(Action<IServiceCollection>? servicesConfigure = null, string? path = null, string? webConfigXml = null)
        where TPage : Page, new()
    {
        using var host = await CreateHostAsync<TPage>(servicesConfigure, webConfigXml);
        using var client = host.GetTestClient();

        return await client.GetStringAsync(path ?? "/");
    }
```

- [ ] **Step 4: Add the passthrough parameter to `RunPostBack`, `RunAsyncPostBack`, and `PreparePostBackAsync`**

Replace:

```csharp
    protected async Task<string> RunPostBack<TPage>(IDictionary<string, string> formValues, Action<IServiceCollection>? servicesConfigure = null, string? path = null)
        where TPage : Page, new()
    {
        path ??= "/";
        var (host, client, postData) = await PreparePostBackAsync<TPage>(formValues, servicesConfigure, path);
```

with:

```csharp
    protected async Task<string> RunPostBack<TPage>(IDictionary<string, string> formValues, Action<IServiceCollection>? servicesConfigure = null, string? path = null, string? webConfigXml = null)
        where TPage : Page, new()
    {
        path ??= "/";
        var (host, client, postData) = await PreparePostBackAsync<TPage>(formValues, servicesConfigure, path, webConfigXml);
```

Replace:

```csharp
    protected async Task<string> RunAsyncPostBack<TPage>(IDictionary<string, string> formValues, Action<IServiceCollection>? servicesConfigure = null, string? path = null)
        where TPage : Page, new()
    {
        path ??= "/";
        var (host, client, postData) = await PreparePostBackAsync<TPage>(formValues, servicesConfigure, path);
```

with:

```csharp
    protected async Task<string> RunAsyncPostBack<TPage>(IDictionary<string, string> formValues, Action<IServiceCollection>? servicesConfigure = null, string? path = null, string? webConfigXml = null)
        where TPage : Page, new()
    {
        path ??= "/";
        var (host, client, postData) = await PreparePostBackAsync<TPage>(formValues, servicesConfigure, path, webConfigXml);
```

Replace:

```csharp
    private static async Task<(IHost Host, HttpClient Client, Dictionary<string, string> PostData)> PreparePostBackAsync<TPage>(IDictionary<string, string> formValues, Action<IServiceCollection>? servicesConfigure, string path)
        where TPage : Page, new()
    {
        var host = await CreateHostAsync<TPage>(servicesConfigure);
```

with:

```csharp
    private static async Task<(IHost Host, HttpClient Client, Dictionary<string, string> PostData)> PreparePostBackAsync<TPage>(IDictionary<string, string> formValues, Action<IServiceCollection>? servicesConfigure, string path, string? webConfigXml = null)
        where TPage : Page, new()
    {
        var host = await CreateHostAsync<TPage>(servicesConfigure, webConfigXml);
```

- [ ] **Step 5: Run the full `Webforms.Tests` suite**

Run: `~/.dotnet/dotnet test test/Webforms.Tests/Webforms.Tests.csproj`
Expected: All tests pass, including the 3 new `WebConfigTests` and every pre-existing test in the project (confirms the new trailing optional parameters didn't break any existing `RunPage`/`RunPostBack`/`RunAsyncPostBack` call site).

- [ ] **Step 6: Commit**

```bash
git add test/Webforms.Tests/HostedTestBase.cs test/Webforms.Tests/WebConfigTests.cs
git commit -m "Thread webConfigXml through RunPage/RunPostBack/RunAsyncPostBack"
```

Note: `RunPostBack`/`RunAsyncPostBack` don't get their own dedicated `webConfigXml` test here — the parameter threading is mechanically identical to `RunPage`'s (already proven working in Step 5's full-suite run), and adding near-duplicate tests for the same passthrough wiring would be redundant coverage, not more confidence.

---

### Task 5: Update the roadmap doc

**Files:**
- Modify: `docs/compatibility-roadmap.md`

- [ ] **Step 1: Mark sub-phase 3.2 done**

In `docs/compatibility-roadmap.md`, change the sub-phase 3.2 heading from:

```
**Sub-phase 3.2 — Test harness: web.config-XML-driven tests** (foundational for 3.3-3.7)
```

to:

```
**Sub-phase 3.2 — Test harness: web.config-XML-driven tests** (foundational for 3.3-3.7) — DONE
```

and add one sentence after the existing paragraph summarizing what actually landed (matching the style already used for 3.1's "DONE" entry): `WebConfigConfigurationProvider` now flattens `<system.web>` via `Microsoft.Extensions.Configuration.Xml` instead of a hand-written walker, and `HostedTestBase.CreateHostAsync`/`RunPage`/`RunPostBack`/`RunAsyncPostBack` accept an optional `webConfigXml` fixture; see `docs/designs/WebConfigTestHarness.md` and `WebConfigTests.cs`.

- [ ] **Step 2: Commit**

```bash
git add docs/compatibility-roadmap.md
git commit -m "Mark Phase 3.2 done in the compatibility roadmap"
```

---

## Verification (end to end)

After all tasks:

1. `~/.dotnet/dotnet build WebFormsBridge.sln` — full solution builds with no errors.
2. `~/.dotnet/dotnet test test/Webforms.Tests/Webforms.Tests.csproj` — all tests pass, including the 3 new `WebConfigTests`.
3. `~/.dotnet/dotnet test` (repo root, all test projects) — confirms nothing outside `Webforms.Tests` regressed (e.g. `Compiler.Dynamic.Tests`, `Extensions.Tests`), since `Config.csproj` is now referenced by the test project for the first time.
