# CoreWebForms → Classic-WebForms Compatibility Roadmap

## Context

`chatgptkrylor/CoreWebForms` is a fork of `CoreWebForms/CoreWebForms` (currently **identical to upstream** — no custom commits yet). It is a **cross-platform `net9.0` reimplementation** of classic ASP.NET WebForms (`System.Web`) layered on ASP.NET Core + `Microsoft.AspNetCore.SystemWebAdapters`. It is **not** a Windows/IIS hosting port. Binary compatibility with existing WebForms *binaries* is delivered by two type-forwarding shim assemblies (`System.Web` / `System.Web.Extensions`, versioned `4.0.1.0` so they win over the framework assemblies at bind time).

The `src/WebForms` code is a near-verbatim port of the .NET Framework reference source. **Incompleteness is expressed two ways:** ~180 `NotImplemented`/`NotSupported` throws, and — dominant — a large number of `#if PORT_*` preprocessor gates that fence off whole subsystems (`Page.cs` alone has 49). "Improving compatibility" therefore mostly means **un-gating `#if PORT_*` blocks and adapting the Framework code inside them to the ASP.NET Core / SystemWebAdapters world**, backed by parity tests.

**Goal (confirmed with user):** broad feature parity with classic WebForms. Priority order: (1) core postback + ViewState, (2) AJAX (ScriptManager/UpdatePanel), (3) web.config `<system.web>` + missing controls. Membership/Forms-Auth/Roles/Profile is **deprioritized** (leave gated for now).

## Guiding approach

- **Un-gate, don't rewrite.** Each `#if PORT_X` block already contains real Framework logic. The work is: remove the gate, replace `System.Web` hosting/config/`HttpRuntime` touchpoints with SystemWebAdapters equivalents (`HttpContext` via adapters, options-based config via `MTConfigUtil`), make it compile, then make a parity test pass. Search entry point: `grep -rn "#if PORT" src` (group by symbol).
- **Test parity, not internals.** The existing runtime-compilation harness (`test/Compiler.Dynamic.Tests/DynamicCompilationTests.cs`, 15 `[DataRow]` fixtures under `assets/`, `.aspx` in → expected `.html` out) is the right model. Every gap closed gets a new `assets/testNN` fixture whose expected HTML matches classic WebForms output. This is how we prove "compatible with WebForms on Windows" without a Windows box.
- **Re-enable the disabled tests as acceptance gates:** `PageWithForm` (`[Ignore("Currently not working")]`, `test/Webforms.Tests/PageTests.cs:45`), `test08` scripts/ScriptManager (`Assert.Inconclusive("Currently broken on CI")`), `test13` custom base-page property (`Assert.Inconclusive("Not implemented yet")`).

## Phase 0 — Set up the working repo & baseline

1. Clone the fork into the working dir (it currently only exists in scratchpad):
   `git clone https://github.com/chatgptkrylor/CoreWebForms.git /home/krylor/dev/Opensource/CoreWebForms` and add `upstream` remote.
2. Build + run tests to confirm green baseline: `dotnet build CoreWebForms.sln` then `dotnet test`. Requires .NET SDK `9.0.203` (per `global.json`) and the `corewebforms` NuGet feed in `nuget.config`.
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

## Phase 3 — web.config `<system.web>` + missing controls

**web.config config sections.** Today `src/Config/WebConfigConfigurationProvider.cs` reads only `<appSettings>`/`<connectionStrings>`; all `<system.web>` config comes from DI options (`MTConfigUtil.GetPagesConfig/GetCompilationAppConfig` → `IOptions<PagesSection/CompilationSection>`, `WebForms/Compilation/BatchParser.cs:14-22`). Classic apps carry config in XML. Extend the provider (or add a `SystemWebSectionProvider`) to parse and bind the high-value sections into the existing shimmed section objects, wiring them into the same `IOptions` the parser already reads:
- `<pages>` (namespaces, controls/tagPrefix registration, `enableViewState`, `autoEventWireup`, `maintainScrollPositionOnPostBack`) → `PagesSection`.
- `<compilation>` (assemblies, `debug`, `targetFramework`, expressionBuilders, buildProviders) → `CompilationSection` (enumeration already at `Compilation/CompilationUtil.cs:108-159`).
- `<httpHandlers>` / `<httpModules>` → map onto the `IHttpHandlerCollection` / ASP.NET Core middleware pipeline (`src/Handlers`). This is the classic registration surface most apps rely on.
- Leave `<authentication>`/`<authorization>`/`<membership>`/`<roleManager>`/`<profile>` unparsed (deprioritized with Phase membership work).

**Missing controls** (add as ports from reference source, each with a parity fixture):
- `Substitution`, `AdRotator`, `Xml`, `Localize` (`System.Web.UI.WebControls`).
- Data sources: `XmlDataSource`, `LinqDataSource` (skip `EntityDataSource`/`AccessDataSource` unless requested).
- Register each via the existing `[TagPrefix]` attribute mechanism (`WebFormsCompilerExtensions.cs:88-94`).

**Tooling parity gaps** (small, high value): `global.asax` compilation and `.ashx` handler compilation are unsupported (`CoreWebForms.Compiler.DefaultItems.props` `UnsupportedWebFormsFiles`; `SystemWebCompilation.cs:288` throws on unknown extension). Add `.ashx`/`global.asax` to the compile item set + a parser mapping. `RouteCollection.GetVirtualPath` (`src/Routing/RouteCollection.cs`) throws — implement via ASP.NET Core `LinkGenerator`.

## Explicitly deferred (document as known gaps, do not start)

Membership/Forms-Auth/Roles/Profile (`PORT_FORMSAUTH`/`PORT_MEMBERSHIP`/`PORT_ROLES`/`PORT_PROFILE` + `Login`/`ChangePassword`/`CreateUserWizard`/`PasswordRecovery`/`LoginName`); Themes/Skins (`Util.cs:171`); Output/partial caching; Browser capabilities / downlevel rendering (`PORT_BROWSER`); Tracing (`PORT_TRACE`); `Server.Transfer`/`Execute` cross-page posting (`PORT_TRANSFER`); COM+ page transactions (`Page.TransactionMode`/`IsTransacted`, `PORT_TRANSACTION` — MSDTC-dependent, Windows-only, irrelevant to a cross-platform host); Designer support (out of scope upstream). Keep a running `docs/compatibility-gaps.md` matrix so parity status is visible.

## Critical files

- Lifecycle/core: `src/WebForms/UI/Page.cs`, `src/WebForms/UI/Control.cs`, `src/WebForms/UI/HtmlControls/HtmlForm.cs`
- ViewState: `src/WebForms/UI/StateBag.cs`, `src/WebForms/UI/ObjectStateFormatter.cs`, `src/WebForms/UI/HiddenFieldPageStatePersister.cs`
- AJAX: `src/Extensions/UI/ScriptManager.cs`, `src/Extensions/UI/UpdatePanel.cs`, `src/Extensions/ScriptManagerExtensions.cs`
- Config: `src/Config/WebConfigConfigurationProvider.cs`, `src/WebForms/Compilation/BatchParser.cs`, `src/WebForms/Compilation/CompilationUtil.cs`, `src/WebForms/UI/PagesConfiguration.cs`
- Compilation/tooling: `src/Compiler.Dynamic/SystemWebCompilation.cs`, `src/Compiler/Build/*.targets`, `CoreWebForms.Compiler.DefaultItems.props`
- Tests (parity harness): `test/Compiler.Dynamic.Tests/DynamicCompilationTests.cs` + `assets/`, `test/Webforms.Tests/PageTests.cs`

## Verification

- **Per-change:** add/enable a fixture and run `dotnet test`. Phase gates: `PageWithForm` passes (P1, done); `test08` passes and an UpdatePanel async-postback fixture passes (P2, done); a web.config-driven fixture + new-control fixtures pass (P3, not started).
- **End-to-end:** run `samples/WebFormsSample` in both `Dynamic` and `Static` build modes (`dotnet run`), drive a real browser postback (form submit, UpdatePanel async post) and confirm rendered HTML + behavior match classic WebForms output byte-for-byte where feasible.
- **Regression:** full `dotnet test` green on every phase; no new `#if PORT` gates introduced (net gate count should only go down). Track parity in `docs/compatibility-gaps.md`.
- **Note:** true "on Windows" validation would ideally diff output against a real `System.Web` app on .NET Framework/IIS; capture a handful of golden HTML outputs from such an app as the parity oracle if a Windows environment is available.
