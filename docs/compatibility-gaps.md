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

## Non-deterministic ViewState content (test fixture note, not a product gap)

`test/Compiler.Dynamic.Tests/assets/test14` (`sitemapdemo.aspx`) renders a `Menu` bound to a `SiteMapDataSource`
whose `Web.sitemap` has nodes without a `url` attribute. `XmlSiteMapProvider.ConvertFromXmlNode`
(`src/WebForms/XmlSiteMapProvider.cs:908`) assigns those a fresh `Guid.NewGuid()` as their key on every site map
load — faithful classic-Framework behavior, not a CoreWebForms bug — which flows into the rendered `__VIEWSTATE`
value and makes it different on every run. `DynamicCompilationTests.RedactViewState` masks the `__VIEWSTATE` field's
value before comparison so the fixture can still assert everything else byte-for-byte.
