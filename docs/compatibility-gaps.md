# Known compatibility gaps

Tracks WebForms behavior that is intentionally not ported, with the reason and the code involved. See
`docs/compatibility-roadmap.md` for the phased plan this supports.

## ViewState: `BinaryFormatter`-serialized objects do not round-trip

**Gap:** Classic WebForms falls back to `BinaryFormatter` inside `ObjectStateFormatter` for any object stored in
ViewState/ControlState that isn't one of the built-in optimized types and whose `TypeConverter` can't convert
to/from `string`. That fallback is gated behind `#if PORT_BINARYFORMATTER` / `#if PORT_BINARYSERIALIZER` in
`src/WebForms/UI/ObjectStateFormatter.cs` (serialize side: line ~1062 throws `InvalidOperationException("Unsupported
type ...")` instead of reaching the gated fallback; deserialize side: line ~547 `Token_BinarySerialized` case).

**Decision: document, do not un-gate.** `BinaryFormatter` is disabled by default starting in .NET 9 (throws
`PlatformNotSupportedException` unless the app opts in via `EnableUnsafeBinaryFormatterSerialization`, a switch
Microsoft is actively removing) precisely because deserializing attacker-influenced data with it is a known remote
code execution vector — the same class of issue as the `EnableViewStateMac` guard in `Page.cs`. Reintroducing it
here would undermine that fix. Un-gating is therefore out of scope; this is a permanent, intentional divergence,
not a TODO.

**Impact:** any control that stores a custom object in ViewState/ControlState must have that type be natively
`TypeConverter`-serializable (i.e. `TypeConverter.CanConvertTo/From(typeof(string))` returns true) or storage will
throw at serialize time. Built-in ASP.NET types (primitives, `Color`, `Unit`, arrays, `ArrayList`, `Hashtable`,
etc.) are already covered by the optimized token types above the `TypeConverter` fallback and are unaffected.

## `EnableViewStateMac` now hard-throws on `false` — a landmine for Phase 3 config wiring

`Page.EnableViewStateMac`'s setter (`src/WebForms/UI/Page.cs`) throws `HttpException` if code tries to set it to
`false`, closing the DevDiv #461378 RCE vector (see roadmap Phase 1). Nothing in the codebase sets it to `false`
today, so this is currently inert. But `PageParser.ProcessConfigSettings` (`src/WebForms/UI/PageParser.cs:231-234`)
already reads `PagesConfig.EnableViewStateMac` and threads a non-default value into the page directive's codegen
settings — that value is currently always `true` since no `<pages>` web.config binding exists yet (Phase 3). Once
Phase 3 wires up `<pages enableViewStateMac="false">`, every page compiled under that config will throw at
page-init instead of classic Framework's silent no-op. This is the intended outcome (parity with post-patch
Framework security posture, not with the insecure legacy default), but Phase 3 work should treat it as a known,
deliberate behavior change to call out — not something to "fix" by suppressing the throw.

## Phase 1: `<form>` action drops the query string and doesn't handle `Server.Transfer`/cookieless

**Gap:** `HtmlForm.GetActionAttribute()`'s `#if PORT_VIRTUALDIRECTORY` block
(`src/WebForms/UI/HtmlControls/HtmlForm.cs:285-345`) is still gated. Its `#else` fallback is a bare
`Context.Request.Path ?? "./"`, so it never appends `Page.ClientQueryString` (any page requested with a query
string, e.g. `?page=2`, renders a postback `<form action="...">` that silently drops it), never adjusts for
`Server.Transfer`/`RewritePath` (`Context.ServerExecuteDepth`/`CurrentExecutionFilePathObject`), and never applies
`Response.ApplyAppPathModifier` for cookieless sessions.

**Decision: document, do not un-gate yet.** Phase 1's `PageWithForm` test only requests the root path with no query
string, so the bare fallback passes it trivially — the roadmap previously read as if this gate had been resolved by
Phase 1, which it hadn't (fixed in the roadmap doc). `Server.Transfer`/`Execute` cross-page posting is already
explicitly deferred in this doc's "Explicitly deferred" list, but the query-string loss is a plain, everyday
scenario, not a Transfer/Execute edge case — a future fixture (e.g. a page requested with `?foo=bar` asserting the
rendered form action) should drive un-gating this properly.

## Phase 1: registered async tasks (`Page.RegisterAsyncTask`) don't run when a page is dispatched via the plain synchronous `IHttpHandler.ProcessRequest`

**Gap:** The synchronous `Page.ProcessRequest(bool, bool)` (`src/WebForms/UI/Page.cs`, reached from
`IHttpHandler.ProcessRequest(HttpContext)` — exercised by `HostedTestBase.RunPageViaSyncHandler`) only runs
`FrameworkInitialize` + `ProcessRequestMainAsync` + `ProcessRequestCleanup`; it never creates/executes
`_asyncTaskManager` tasks. Only the `HttpContext`-based `ProcessRequestAsync(HttpContext)` overload (used by the
normal async-handler dispatch that `HttpHandlerEndpointFactory`/endpoint routing always prefers for a `Page`, since
`Page` implements `IHttpAsyncHandler`) calls `_asyncTaskManager.ExecuteTasksAsync`.

**Decision: document, do not implement yet.** This matches the classic Framework code this was ported from: the
dead `#if PORT_SYNC_PROCESS` block this replaced (see `git show b27ae16~1:src/WebForms/UI/Page.cs`) never called
the async task manager either — synchronous dispatch and async-task execution were always separate concerns in
Framework. The gap only bites a page that both registers an async task *and* is dispatched through the
non-standard synchronous entry point directly (bypassing normal async-handler dispatch, as `RunPageViaSyncHandler`
does for testing) — no production code path in this repo does that today. Revisit if a real caller needs it.

## Phase 2 (AJAX): `SetFocus` during an async UpdatePanel postback is unsupported

**Gap:** `PageRequestManager.ProcessFocus` (`src/Extensions/UI/PageRequestManager.cs:543-577`) throws
`NotImplementedException("Focus not supported")` behind `#if PORT_FOCUS`'s `#else` branch (line ~572) whenever a
control's focus was requested (via `ScriptManager.SetFocus(...)`) during an async postback. `_requireFocusScript`
is only ever set from that explicit `SetFocus` call path (`PageRequestManager.cs:731-733`), so this does not fire
on ordinary UpdatePanel partial-postback rendering — confirmed by `UpdatePanelTests.AsyncPostBackRendersUpdatedPanelContentAsDelta`
(`test/Webforms.Tests/UpdatePanelTests.cs`), which exercises the full async-postback pipeline without hitting it.

**Decision: document, do not un-gate yet.** No test in this repo currently requires focus-management support, and
the gated implementation depends on `_owner.GetScriptResourceUrl` for `Focus.js` (already wired for other scripts),
so un-gating is mechanically straightforward if a future fixture needs it — but per the porting methodology, gates
are only resolved once a real failing test demonstrates the need.

## Phase 2 (AJAX): `IPage.Response` references a type that doesn't exist in SystemWebAdapters

**Gap:** `IPage.Response` (`src/Extensions/UI/IPage.cs:59-63`) and its implementation `PageWrapper.Response`
(`src/Extensions/UI/PageWrapper.cs:103-109`) are gated behind `PORT_IPAGE` and typed `HttpResponseInternalBase` —
a type that does not exist anywhere in this codebase or in `Microsoft.AspNetCore.SystemWebAdapters` (confirmed via
reflection against the referenced `2.0.0` package). It appears to be a stale/aspirational carryover from real
classic-Framework internals that was never actually portable to this stack.

**Decision: document, do not un-gate as-is.** If `IPage.Response` is ever wired up, it should mirror the existing
`IPage.Request` pattern (`PageWrapper.cs:95-101`, typed `HttpRequestBase`/backed by `HttpRequestWrapper`) and use
`HttpResponseBase`/`HttpResponseWrapper` instead of the fictional `HttpResponseInternalBase`. Nothing in this
codebase needs `IPage.Response` today: the two `PageRequestManager` call sites that used to depend on it
(`RenderFormCallback`'s `PORT_SWITCHWRITER` block, `RenderPageCallback`'s `PORT_SCRIPTREFERENCE` content-type/cache
block) were both re-implemented via `_owner.Page.Response` instead — `ScriptManager.Page` (inherited from
`Control`) already exposes the real, working `System.Web.HttpResponse`, so neither needed the broken `IPage`
wrapper (see `PageRequestManager.cs:809-833`, `:849-858`).

## Phase 2 (AJAX): secondary `ScriptManager`/`PageRequestManager` gates left in place

Investigated and confirmed off the UpdatePanel partial-rendering critical path, so left gated per the "only
un-gate once a failing test demands it" rule:

- `PORT_PAGEMTHODS` (`ScriptManager.cs:2023-2029`) — page-methods REST proxy generation, a separate feature from
  partial rendering. The un-gated code at `ScriptManager.cs:2021` already logs "EnablePageMethods requested but
  not implemented" when a page tries to use it.
- `PORT_IE` (`ScriptManager.cs:2296-2323`) — IE-specific `__historyFrame` `<iframe>` emission for the `EnableHistory`
  feature; downlevel-browser edge case, not exercised by any current test.
- `PORT_PROFILE` (`ScriptManager.cs:1202-1208`) — Profile/Authentication/Role service script configuration; covered
  by this repo's existing Membership/Forms-Auth/Roles/Profile deprioritization.
- `PORT_CUSTOMERROR` (`PageRequestManager.cs:116-136`) and the `PORT_SCRIPTREFERENCE` custom-errors check in
  `OnPageError` (`PageRequestManager.cs:494-498`) — both affect only async-postback *error* message formatting
  (custom-errors redirect detection), not the main render path; their `#else` branches degrade to "no custom
  errors" rather than throwing.

`PORT_SCRIPTREFERENCE` in `RenderPageCallback` (setting the delta response's content-type/cache headers) *was*
un-gated (see above) rather than left on this list — but along the way we found its own gated body referenced
`HttpCachePolicy.SetNoServerCaching()`, which doesn't exist on this codebase's `HttpCachePolicy`
(`Microsoft.AspNetCore.SystemWebAdapters` 2.0.0 only exposes `SetCacheability`/`SetLastModified`/`SetMaxAge`/
`SetExpires`/`SetOmitVaryStar` — confirmed via reflection) — so it could never have compiled if un-gated as
written. The real fix uses `SetCacheability(HttpCacheability.NoCache)` instead. The same nonexistent
`SetNoServerCaching`/`SetNoStore` calls also appear inside the separate, still fully-dead `#if PORT_OUTPUTCACHE`
block in `src/WebForms/UI/Page.cs:3876-4195` (output-caching support, unrelated to this phase, not un-gated) — if
that block is ever revisited, its cache-header calls will need the same substitution.
- Two unconditional (non-gated) `NotImplementedException()` throws in `ScriptManager.cs`'s private nested
  `StatePersister` class (`Load()`/`Save()` overrides, lines ~2503/2507) back the `EnableHistory` /
  `AddHistoryPoint` feature (client-side back/forward navigation state), not partial rendering. Out of scope for
  this phase; revisit only if `EnableHistory` support is requested.
- `ScriptManager.Visible`'s setter (`ScriptManager.cs:891-901`) unconditionally throws `NotImplementedException()`
  (no gate, no message) — consistent with `[NonVisualControl]` semantics (setting `Visible` on a non-rendering
  control is meaningless in classic ASP.NET AJAX too), so left as-is. Note it's a bare, message-less throw unlike
  its sibling guarded setters in the same file (which all throw `InvalidOperationException(AtlasWeb.*)`); worth
  tidying up if this file gets touched again, but not a functional gap since no code here sets `ScriptManager.Visible`.

## `test08` (`scripts.aspx`) fixture note — was stale, not a product gap

`test/Compiler.Dynamic.Tests/assets/test08/scripts.aspx._0.html` (the golden fixture for the `ScriptManager`
script-registration/bundling test) predated two unrelated prior renames: the assembly rename to `CoreWebForms.*`
(`#455`/`#456`) and an embedded-script-resource URL scheme change (`__webforms/_scripts2?s=...` →
`/__webforms/resource?s=...`). The `Assert.Inconclusive("Currently broken on CI")` skip masked this drift. Un-skipped,
diffed against live output (confirmed byte-stable across 3 runs), and regenerated from the real captured output —
no product-code change was needed.

**Follow-up (found via actual CI, not local runs):** the embedded resource URL token
(`/__webforms/resource?s=<base64>`) encodes the rendering assembly's full name, including its `Version`. A local
dev build is unstamped (always `1.0.0.0`); a real CI build is stamped by GitVersion (e.g. `0.2.0.0`), so a golden
fixture built and verified only locally still diverges the moment it runs in CI — this is almost certainly the
actual reason `test08` was originally marked `"Currently broken on CI"` in the first place, and the same issue
affects `test14`'s resource URL (`Menu`'s `Focus.js`/popout-image resource references). Fixed properly in
`DynamicCompilationTests.cs` via `RedactResourceTokens`, which redacts the whole opaque `resource?s=...` token
(not just the version segment — the value has no other meaningfully-asserted content) for every fixture's
comparison, mirroring the existing `RedactViewState` pattern. Both golden `.html` fixtures now store the literal
`(dynamic)` placeholder for these tokens instead of a captured value. **Lesson for future fixtures:** verify new
golden `.html` files against an actual CI run, not just repeated local runs — local-only byte-stability (as
established practice here) proves determinism *within one environment*, but not parity *across* environments
when a value depends on build-time versioning.

## Non-deterministic ViewState content (test fixture note, not a product gap)

`test/Compiler.Dynamic.Tests/assets/test14` (`sitemapdemo.aspx`) renders a `Menu` bound to a `SiteMapDataSource`
whose `Web.sitemap` has nodes without a `url` attribute. `XmlSiteMapProvider.ConvertFromXmlNode`
(`src/WebForms/XmlSiteMapProvider.cs:908`) assigns those a fresh `Guid.NewGuid()` as their key on every site map
load — faithful classic-Framework behavior, not a WebFormsBridge bug — which flows into the rendered `__VIEWSTATE`
value and makes it different on every run. `DynamicCompilationTests.RedactViewState` masks the `__VIEWSTATE` field's
value before comparison so the fixture can still assert everything else byte-for-byte.
