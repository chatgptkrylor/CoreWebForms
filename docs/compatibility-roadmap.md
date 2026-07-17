# WebFormsBridge → Classic-WebForms Compatibility Roadmap

## Context

`chatgptkrylor/WebFormsBridge` is a fork of `CoreWebForms/CoreWebForms` (originally identical to upstream at fork time — see git history for what's diverged since). It is a **cross-platform `net9.0` reimplementation** of classic ASP.NET WebForms (`System.Web`) layered on ASP.NET Core + `Microsoft.AspNetCore.SystemWebAdapters`. It is **not** a Windows/IIS hosting port. Binary compatibility with existing WebForms *binaries* is delivered by two type-forwarding shim assemblies (`System.Web` / `System.Web.Extensions`, versioned `4.0.1.0` so they win over the framework assemblies at bind time).

The `src/WebForms` code is a near-verbatim port of the .NET Framework reference source. **Incompleteness is expressed two ways:** ~180 `NotImplemented`/`NotSupported` throws, and — dominant — a large number of `#if PORT_*` preprocessor gates that fence off whole subsystems (`Page.cs` alone has 49). "Improving compatibility" therefore mostly means **un-gating `#if PORT_*` blocks and adapting the Framework code inside them to the ASP.NET Core / SystemWebAdapters world**, backed by parity tests.

**Goal (confirmed with user):** broad feature parity with classic WebForms. Priority order: (1) core postback + ViewState, (2) AJAX (ScriptManager/UpdatePanel), (3) web.config `<system.web>` + missing controls. Membership/Forms-Auth/Roles/Profile is **deprioritized** (leave gated for now).

## Guiding approach

- **Un-gate, don't rewrite.** Each `#if PORT_X` block already contains real Framework logic. The work is: remove the gate, replace `System.Web` hosting/config/`HttpRuntime` touchpoints with SystemWebAdapters equivalents (`HttpContext` via adapters, options-based config via `MTConfigUtil`), make it compile, then make a parity test pass. Search entry point: `grep -rn "#if PORT" src` (group by symbol).
- **Test parity, not internals.** The existing runtime-compilation harness (`test/Compiler.Dynamic.Tests/DynamicCompilationTests.cs`, 15 `[DataRow]` fixtures under `assets/`, `.aspx` in → expected `.html` out) is the right model. Every gap closed gets a new `assets/testNN` fixture whose expected HTML matches classic WebForms output. This is how we prove "compatible with WebForms on Windows" without a Windows box.
- **Re-enable the disabled tests as acceptance gates:** `PageWithForm` (`[Ignore("Currently not working")]`, `test/Webforms.Tests/PageTests.cs:45`), `test08` scripts/ScriptManager (`Assert.Inconclusive("Currently broken on CI")`), `test13` custom base-page property (`Assert.Inconclusive("Not implemented yet")`).

## Phase 0 — Set up the working repo & baseline

1. Clone the fork into the working dir (it currently only exists in scratchpad):
   `git clone https://github.com/chatgptkrylor/WebFormsBridge.git /home/krylor/dev/Opensource/CoreWebForms` and add `upstream` remote.
2. Build + run tests to confirm green baseline: `dotnet build WebFormsBridge.sln` then `dotnet test`. Requires .NET SDK `9.0.203` (per `global.json`) and the `corewebforms` NuGet feed in `nuget.config`.
3. Create a `parity` fixture folder convention mirroring `test/Compiler.Dynamic.Tests/assets/` for all new work.

## Phase 1 — Core postback + `<form>` + ViewState round-trip (FOUNDATIONAL)

Nothing else is trustworthy until a `<form runat="server">` posts back and ViewState round-trips end-to-end. The async lifecycle is already ported and correct (`UI/Page.cs` `ProcessRequestMainAsync:5057`); the breaks are at the edges.

- **Fix `<form>` action rendering.** `HtmlForm.GetActionAttribute()`'s `#if PORT_VIRTUALDIRECTORY` block
  (`src/WebForms/UI/HtmlControls/HtmlForm.cs:285-345`) remains gated — its bare `#else` fallback
  (`Context.Request.Path ?? "./"`) turned out to already satisfy the root-path, no-query-string case
  `PageWithForm` (`PageTests.cs:47`) exercises, so Phase 1 fixed that test by correcting its stale expected-output
  string rather than by un-gating anything. The gated code (query-string preservation, `Server.Transfer`/
  `RewritePath` relative-path adjustment, cookieless `ApplyAppPathModifier`) is still missing — see
  `docs/compatibility-gaps.md`.
- **Verify the full postback data path** already wired in `UI/Page.cs` (`ProcessPostDataAsync:3432`, `RaiseChangedEventsAsync:3592`, `RaisePostBackEvent:3665`) works against real adapter-provided form collections; add a fixture: a page with a `TextBox` + `Button`, click → server event fires → changed value persists via ViewState on the re-render.
- **ViewState / control-state round-trip.** `StateBag` + `ObjectStateFormatter.cs` (custom token serializer) are ported. Confirm MAC + `HiddenFieldPageStatePersister` round-trip in the fixture above; remove the "TODO avoid this" ViewState `Contains`-hack in `test14`. Document the **known divergence**: `BinaryFormatter` is intentionally dropped, so only `TypeConverter`-serializable objects round-trip (`PORT_BINARYFORMATTER`/`PORT_BINARYSERIALIZER`). Decide whether to add a `TypeConverter`-based fallback path or just document the limitation.
- **Decide on the synchronous pipeline.** `ProcessRequest(bool,bool)` (`UI/Page.cs:4877`) and `IHttpHandler.ProcessRequest` (`:6310`) throw; bodies are under `#if PORT_SYNC_PROCESS`. For parity with handlers/pages that only implement the sync contract, either un-gate it or make the async handler fall back to the sync method via `Task.Run`-free synchronous invocation. Recommend: keep async-only initially, but stop throwing — route sync `ProcessRequest` into the async path.
- **Security fix (do here):** restore the `EnableViewStateMac=false` RCE guard commented out at `UI/Page.cs:4487-4492`. Parity with classic WebForms *includes* its security posture; this should throw as the framework did post-MS16-039.

## Phase 2 — AJAX: ScriptManager / UpdatePanel partial rendering — DONE

Investigation found the roadmap's original scope for this phase (below, kept for history) was based on reading
`#if PORT_*` gates without running the code, and significantly overstated what was missing. Concrete ports already
existed in `src/Extensions/UI/` (`ScriptManager.cs`, `UpdatePanel.cs`, `PageRequestManager.cs`) and were largely
functional: `UpdatePanel.cs` has zero gates and complete render logic; `PageRequestManager`'s async-postback
detection (`IsAsyncPostBackRequest`) and delta-format writer (`EncodeString`) were already implemented and
un-gated; the vendored client JS assets already build and serve correctly. The actual work needed:

- Un-gated `PORT_SWITCHWRITER` in `PageRequestManager.RenderFormCallback` (`PageRequestManager.cs:809-833`) — the
  one real, unconditional throw squarely on the critical path (fired on every async postback when
  `EnableEventValidation` is on, the default). Classic code swapped `HttpResponse`'s writer via the internal
  `SwitchWriter` method so any control that bypasses its `HtmlTextWriter` parameter and writes straight to
  `Response.Write` during the shadow-render still gets swallowed; reimplemented that using
  `_owner.Page.Response.Output` (the real `Page.Response`, not the still-broken `IPage.Response` — see
  `docs/compatibility-gaps.md`), since `SystemWebAdapters`' `HttpResponse.Output` setter is a direct, already-public
  equivalent. Also un-gated the neighboring `PORT_SCRIPTREFERENCE` block in `RenderPageCallback`
  (`PageRequestManager.cs:849-858`) the same way, substituting `SetCacheability(HttpCacheability.NoCache)` for the
  classic `Cache.SetNoServerCaching()` call, which doesn't exist on this codebase's `HttpCachePolicy`.
- Added `HostedTestBase.RunAsyncPostBack` (mirrors `RunPostBack`, adds the `__ASYNCPOST` field + `X-MicrosoftAjax:
  Delta=true` header) and `UpdatePanelTests.AsyncPostBackRendersUpdatedPanelContentAsDelta` — an end-to-end test
  proving a `ScriptManager` + `UpdatePanel` + `Button` click round-trips through a real async postback and returns
  the correct pipe-delimited delta payload.
- Un-skipped `test08` (`scripts.aspx`) and regenerated its golden fixture — it was failing only due to unrelated
  prior renames (assembly rename to `CoreWebForms.*`, script-resource URL scheme change), not a Phase 2 gap.
- Promoted `Samples/WebFormsSample/ajax.aspx` (a stray file left behind by the casing rename) into
  `samples/WebFormsSample/ajax.aspx`, where it's picked up by the existing Static/Dynamic sample projects'
  content globbing and compiles in both modes.
- `ScriptManager.SetFocus` support during async postbacks (`PORT_FOCUS`) and several secondary `ScriptManager`
  gates (page-methods REST proxy, IE history iframe, custom-errors formatting) remain deliberately gated — see
  `docs/compatibility-gaps.md` for the full list and rationale.

<details>
<summary>Original (pre-investigation) scope, kept for history</summary>

- Un-gate, in dependency order: `PORT_SCRIPTMANAGER`, `PORT_SCRIPTREFERENCE`, `PORT_PAGEMTHODS`, `PORT_CONFIGURATION` in `src/Extensions/UI/ScriptManager.cs`; resolve the `throw new NotImplementedException()` at `ScriptManager.cs:899`.
- Wire the **async-postback detection + partial-render response** through the adapter pipeline: an `UpdatePanel` async postback must return the delta format (`|updatePanel|…`) the client `MicrosoftAjax`/`PageRequestManager` JS expects, driven by the `IScriptManagerInternal` render path.
- Ship the client JS assets (`MicrosoftAjax.js` etc.) as embedded/static resources served by the ScriptManager endpoint (referenced in `ScriptManager.cs:1030`).
- **Acceptance gate:** re-enable `test08` (scripts/ScriptManager) and add an UpdatePanel partial-postback fixture. Promote `Samples/WebFormsSample/ajax.aspx` into a compilable sample project (it's currently a stray file from the casing rename) and exercise it.

</details>

## Phase 3 — web.config `<system.web>` + missing controls — NOT STARTED, split into atomic sub-phases

Investigation (three parallel deep-dives) found Phase 3 is **much bigger than Phase 1+2 combined**, and unlike
those phases — where the roadmap oversold scope that turned out to already work — here the roadmap's framing
is roughly right, or even *undersold* some items:

- **Config wiring** is genuinely greenfield: no `<system.web>` XML parsing exists at all today
  (`src/Config/WebConfigConfigurationProvider.cs` only handles `<appSettings>`/`<connectionStrings>`).
  `CompilationSection` isn't even registered via `AddOptions<CompilationSection>()` — it's silently defaulted.
  No test harness can supply a web.config fixture. The `CompilationUtil.cs:108-159` citation below is dead
  code (`#if PORT_SUBDIRECTORIES`, never compiled) referencing properties that don't exist on the real
  8-property `CompilationSection` class (`src/WebForms/Compilation/TemplateParser.cs:28-37`) — the real
  bindable surface is much smaller than that citation implies.
- **The 6 "missing controls"** (`Substitution`, `AdRotator`, `Xml`, `Localize`, `XmlDataSource`,
  `LinqDataSource`) all have **zero existing code** — not gated, not stubbed, only leftover `.bmp` designer
  icons (present for ~159 controls repo-wide regardless of port status, so not a signal). Effort varies
  hugely: `Localize` is a trivial `Literal` subclass; `LinqDataSource` alone is comparable in size to
  `ObjectDataSource`+`ObjectDataSourceView` (~3100 lines, PR #445) or larger, since it must build dynamic LINQ
  expression trees from string parameters.
- **`.ashx`/`global.asax` compilation are not small tooling tweaks** as originally implied — they require an
  entirely new parser+codegen pipeline from scratch (no `ApplicationFileParser`/`WebHandlerParser` exists
  anywhere, only referenced in a `BaseParser.cs` comment), comparable in scope to adding a new control type.
  `RouteCollection.GetVirtualPath`, by contrast, genuinely is a small, contained fix.

Given the size and unevenness, Phase 3 is split into small, independently-shippable **atomic sub-phases**
(3.1-3.15 below) instead of one block, ordered to front-load quick wins and foundational work before the
largest, highest-risk items. Each should land as its own reviewable PR, same cadence as Phase 1/2.

**Sub-phase 3.1 — `RouteCollection.GetVirtualPath` fix** — DONE
`src/Routing/RouteCollection.cs`'s 2-arg `GetVirtualPath(RequestContext, RouteValueDictionary)` overload
unconditionally threw `NotImplementedException`, reachable from `Control.GetRouteUrl(object)` (no route
name). The original plan was to inject `LinkGenerator` and resolve via
`LinkGenerator.GetPathByRouteValues(routeName: null, values)` — this compiled but returned `null` at
runtime: endpoints built from `MapPageRoute` (via `HttpHandlerEndpointConventionBuilder`) carry no
`RouteNameMetadata`/`RouteValuesAddressMetadata`, which is what `LinkGenerator`'s name-less address scheme
requires to find a candidate endpoint at all (confirmed empirically — un-skipping the throw and running a
real test showed the label ID falling back to its auto-generated `ctl00` instead of the expected URL).
Fixed instead by mirroring classic `RouteCollection`'s actual semantics directly: iterate the registered
routes in insertion order and return the first whose required parameters are satisfied by the supplied
values, reusing the exact same `TemplateBinderFactory.Create(pattern).BindValues(values)` call the named
3-arg overload already uses successfully (returns `null` when a required parameter has no matching value).
No `LinkGenerator` dependency needed after all. Added `GetRouteUrlWithoutRouteNameTest` to
`test/Webforms.Tests/PageForRoutingTest.cs` exercising `Control.GetRouteUrl(object)` end to end.

**Sub-phase 3.2 — Test harness: web.config-XML-driven tests** (foundational for 3.3-3.7) — DONE
`test/Webforms.Tests/HostedTestBase.cs` only takes a C# `servicesConfigure` callback today — no hook exists to
feed a test a raw web.config XML fixture. Extend it (or add a sibling helper) so a test can supply a raw
`<configuration>...</configuration>` string/file that flows through `WebConfigSource`/
`WebConfigConfigurationProvider`, then assert on the resulting `IOptions<PagesSection>`/
`IOptions<CompilationSection>`. Doing 3.3-3.7 before this exists would mean untested, unverifiable config
changes.
`WebConfigConfigurationProvider` now flattens `<system.web>` via `Microsoft.Extensions.Configuration.Xml`
instead of a hand-written walker, and `HostedTestBase.CreateHostAsync`/`RunPage`/`RunPostBack`/
`RunAsyncPostBack` accept an optional `webConfigXml` fixture; see `docs/designs/WebConfigTestHarness.md` and
`test/Webforms.Tests/WebConfigTests.cs`. Two incidental fixes were needed along the way:
`WebConfigSource.Build` (`src/Config/WebConfigSource.cs`) now resolves absolute config paths correctly, and
the `Microsoft.Extensions.Configuration.Xml` package version was corrected to `9.0.18` to avoid a transitive
CVE.

**Sub-phase 3.3 — Register `CompilationSection` as real options** (prerequisite for 3.5) — DONE
Add `services.AddOptions<CompilationSection>()` — doesn't exist anywhere today (`grep -rn
"AddOptions<CompilationSection>"` → zero hits); the type is currently resolved purely from the Options
system's bare defaults. No behavior change yet, just makes the section configurable at all.
`services.AddOptions<CompilationSection>()` was added to `AddWebFormsCompilationCore`
(`src/Compiler.Dynamic/WebFormsCompilerExtensions.cs`) with no `.Configure(...)` chained — confirmed
empirically to be a no-behavior-change scaffold, since `PagesSection`'s own registration already activated
the Options infrastructure; see `docs/designs/CompilationSectionOptions.md` and
`test/Compiler.Dynamic.Tests/CompilationSectionOptionsTests.cs`.

**Sub-phase 3.4 — `<pages>` config wiring**
Parse `<system.web><pages>` attributes (`enableViewState`, `autoEventWireup`,
`maintainScrollPositionOnPostBack`, `enableViewStateMac`, namespaces) via a new reader in/alongside
`WebConfigConfigurationProvider`, bind into `IOptions<PagesSection>` (extend
`src/Compiler.Dynamic/WebFormsCompilerExtensions.cs`'s existing `AddOptions<PagesSection>()` configuration,
~line 70). **Note:** this is where `docs/compatibility-gaps.md`'s existing `EnableViewStateMac` landmine entry
becomes live — wiring `enableViewStateMac="false"` here makes every page under that config throw at
page-init. That's the intended, already-documented outcome, not a regression to "fix."

**Sub-phase 3.5 — `<compilation>` config wiring**
Parse `<system.web><compilation>` attributes that map to the *real* (not the dead-code-implied) 8-property
`CompilationSection`: `debug`, `defaultLanguage`, `explicit`, `strict`, `batch`,
`numRecompilesBeforeAppRestart`. (`targetFramework`/`assemblies`/`expressionBuilders`/`buildProviders`, named
in earlier drafts of this doc, don't correspond to real properties on this class today — either add them as
new `CompilationSection` properties first, as their own atomic sub-step, or drop them from scope with a
documented reason.)

**Sub-phase 3.6 — `<httpHandlers>` config wiring**
Parse `<system.web><httpHandlers><add>` entries (`verb`, `path`, `type`) and register them dynamically. Since
`AddHttpHandler<T>()` is a compile-time generic, this needs a new runtime path: resolve `Type` from the XML
`type` string via reflection (mirroring the runtime-type-resolution precedent `ObjectDataSource`/
`DynamicControlCollection.GetType` already established) and register into `IHttpHandlerCollection` at
startup.

**Sub-phase 3.7 — `<httpModules>` config wiring** (needs a design spike first)
Parse `<system.web><httpModules><add>` entries and map onto ASP.NET Core middleware. **Flag:** no
`IHttpModule`-adapter path was found anywhere in this repo or in `Microsoft.AspNetCore.SystemWebAdapters`
during investigation — spike first to confirm whether SystemWebAdapters exposes one at all before committing
to an implementation approach. Lowest-confidence sub-phase; may need re-scoping once spiked.

**Sub-phase 3.8 — `Localize` control** (trivial)
A `Literal` subclass overriding a resource-key `Text` property. `src/WebForms/UI/WebControls/Literal.cs`
(121 lines, complete, un-gated) is the base to extend. No new registration needed —
`System.Web.UI.WebControls` is already `[TagPrefix]`-registered for the main `WebForms` assembly
(`src/WebForms/WebFormsServiceExtensions.cs:13`), so any new public class in that namespace just works.

**Sub-phase 3.9 — `AdRotator` control** (small-medium)
Self-contained: standalone XML ad-file provider + rendering. No dependency on any deferred subsystem.

**Sub-phase 3.10 — `XmlDataSource` control** (medium)
Base infra (`DataSourceControl`, `HierarchicalDataSourceControl`, `IDataSource`) already exists and is
complete/un-gated — proven by `src/WebForms/UI/WebControls/SiteMapDataSource.cs` (480 lines, zero gates,
builds on the same base). Layer XML/XPath loading logic on top; similar shape/size to `SiteMapDataSource`.

**Sub-phase 3.11 — `Xml` control** (medium)
`System.Web.UI.WebControls.Xml`. No comparable existing control to build on (not even a leftover `.bmp`);
needs `XPathDocument`/`XslCompiledTransform`-based rendering from scratch. Self-contained otherwise — no
deferred-subsystem dependency.

**Sub-phase 3.12 — `Substitution` control** (medium-high, design decision required first)
Classic `Substitution` relies on `HttpResponse.WriteSubstitution(HttpResponseSubstitutionCallback)`, which
defers invoking its callback until final cache-serving time. No equivalent exists on
`Microsoft.AspNetCore.SystemWebAdapters.HttpResponse` (confirmed via reflection against the referenced
package), and output caching is already explicitly deferred below. Before implementing: decide and document
in `docs/compatibility-gaps.md` whether to (a) ship a simplified version that always invokes the callback
immediately at render time (no true cache-substitution semantics — recommended default), or (b) block this on
real output-cache plumbing.

**Sub-phase 3.13 — `LinqDataSource` control** (largest; treat as its own multi-step mini-plan when reached)
Comparable to or larger than `ObjectDataSource`+`ObjectDataSourceView` (~3100 lines) combined, since
`LinqDataSourceView` must build dynamic LINQ expression trees (Where/OrderBy/GroupBy/Select) from
string-based parameters rather than just reflecting a method name. Likely needs its own project (mirroring
`ObjectDataSource`'s precedent of living in `src/WebForms.SqlClient` rather than `src/WebForms`) and possibly
a new package dependency (e.g. `System.Linq.Dynamic.Core`) — confirm during a dedicated spike. When picked up,
break it down further before starting (view-core `Select` → `Where`/`OrderBy` expression building → paging/
sorting integration → parity fixture) rather than attempting it as one block.

**Sub-phase 3.14 — `.ashx` generic-handler compilation** (new pipeline, not a small tweak)
Requires, from scratch: a directive parser for `<%@ WebHandler %>`, a codegen path producing an
`IHttpHandler`-implementing type, registration into `PageCompilationOptions.AddParser`
(`src/Compiler.Dynamic/WebFormsCompilerExtensions.cs`), removing the `.props`-level exclusion
(`WebFormsBridge.Compiler.DefaultItems.props:20`), and wiring compiled handlers into the existing
`IHttpHandlerCollection`/`HttpHandlerEndpointFactory` dispatch (already reusable, ready to host arbitrary
`IHttpHandler`s once one exists). Recommend its own further breakdown when reached (parser → codegen →
registration/dispatch → fixture), same as `LinqDataSource`.

**Sub-phase 3.15 — `global.asax` compilation** (new pipeline, comparable/slightly larger than 3.14)
Requires a new `ApplicationFileParser` (named only in a `src/WebForms/Compilation/BaseParser.cs` comment
today, never implemented), a codegen path producing an `HttpApplication`-derived type, a build-props inclusion
rule (`global.asax` isn't even excluded today — it's simply never globbed at all), and deciding how the
resulting type gets instantiated and wired into the request pipeline's `Application_Start`/
`Application_BeginRequest`-style events (`TemplateControlCodeDomTreeGenerator.cs:268` already expects to
consume a type from `BuildManager.GetGlobalAsaxType()` — nothing produces one today). Recommend its own
further breakdown when reached, same as 3.13/3.14.

Leave `<authentication>`/`<authorization>`/`<membership>`/`<roleManager>`/`<profile>` unparsed throughout (deprioritized with Phase membership work).

## Explicitly deferred (document as known gaps, do not start)

Membership/Forms-Auth/Roles/Profile (`PORT_FORMSAUTH`/`PORT_MEMBERSHIP`/`PORT_ROLES`/`PORT_PROFILE` + `Login`/`ChangePassword`/`CreateUserWizard`/`PasswordRecovery`/`LoginName`); Themes/Skins (`Util.cs:171`); Output/partial caching; Browser capabilities / downlevel rendering (`PORT_BROWSER`); Tracing (`PORT_TRACE`); `Server.Transfer`/`Execute` cross-page posting (`PORT_TRANSFER`); COM+ page transactions (`Page.TransactionMode`/`IsTransacted`, `PORT_TRANSACTION` — MSDTC-dependent, Windows-only, irrelevant to a cross-platform host); Designer support (out of scope upstream). Keep a running `docs/compatibility-gaps.md` matrix so parity status is visible.

## Critical files

- Lifecycle/core: `src/WebForms/UI/Page.cs`, `src/WebForms/UI/Control.cs`, `src/WebForms/UI/HtmlControls/HtmlForm.cs`
- ViewState: `src/WebForms/UI/StateBag.cs`, `src/WebForms/UI/ObjectStateFormatter.cs`, `src/WebForms/UI/HiddenFieldPageStatePersister.cs`
- AJAX: `src/Extensions/UI/ScriptManager.cs`, `src/Extensions/UI/UpdatePanel.cs`, `src/Extensions/ScriptManagerExtensions.cs`
- Config: `src/Config/WebConfigConfigurationProvider.cs`, `src/WebForms/Compilation/BatchParser.cs`, `src/WebForms/Compilation/CompilationUtil.cs`, `src/WebForms/UI/PagesConfiguration.cs`
- Compilation/tooling: `src/Compiler.Dynamic/SystemWebCompilation.cs`, `src/Compiler/Build/*.targets`, `WebFormsBridge.Compiler.DefaultItems.props`
- Tests (parity harness): `test/Compiler.Dynamic.Tests/DynamicCompilationTests.cs` + `assets/`, `test/Webforms.Tests/PageTests.cs`

## Verification

- **Per-change:** add/enable a fixture and run `dotnet test`. Phase gates: `PageWithForm` passes (P1, done); `test08` passes and an UpdatePanel async-postback fixture passes (P2, done); each Phase 3 sub-phase (3.1-3.15, not started) gates on its own fixture/test as described in its entry above, landed as its own PR rather than one combined P3 gate.
- **End-to-end:** run `samples/WebFormsSample` in both `Dynamic` and `Static` build modes (`dotnet run`), drive a real browser postback (form submit, UpdatePanel async post) and confirm rendered HTML + behavior match classic WebForms output byte-for-byte where feasible.
- **Regression:** full `dotnet test` green on every phase; no new `#if PORT` gates introduced (net gate count should only go down). Track parity in `docs/compatibility-gaps.md`.
- **Note:** true "on Windows" validation would ideally diff output against a real `System.Web` app on .NET Framework/IIS; capture a handful of golden HTML outputs from such an app as the parity oracle if a Windows environment is available.
