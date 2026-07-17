# Register CompilationSection as options (Phase 3.3)

## Problem

`CompilationSection` (`src/WebForms/Compilation/TemplateParser.cs`) is consumed today via
`IOptions<CompilationSection>` (`BatchParser.Compilation`), but nothing ever calls
`services.AddOptions<CompilationSection>()`. It currently resolves only because `PagesSection`'s own
registration (`src/Compiler.Dynamic/WebFormsCompilerExtensions.cs`) happens to activate the generic Options
infrastructure as a side effect — there's no explicit, intentional registration point for `CompilationSection`
itself. Sub-phase 3.5 (`<compilation>` config wiring) needs a `.Configure(...)` call to bind real web.config
values onto this type; right now there's no obvious place for that to attach.

## Design

Add `services.AddOptions<CompilationSection>();` to `AddWebFormsCompilationCore` in
`src/Compiler.Dynamic/WebFormsCompilerExtensions.cs`, immediately after the existing
`services.AddOptions<PagesSection>()...` block. No `.Configure(...)` is chained — this sub-phase is
deliberately a no-behavior-change scaffold (confirmed with the user), matching the roadmap's scope note.
`CompilationSection`'s properties are `internal set`, and `WebForms.csproj` already grants
`InternalsVisibleTo("WebFormsBridge.Compiler.Dynamic")`, so this registration belongs in the same file/method
as `PagesSection`'s — no new visibility or project-reference changes needed.

## Testing

This call is observably a no-op today: `IOptions<CompilationSection>` already resolves with default values
before this change, because `PagesSection`'s registration already activates the generic Options
infrastructure. There is no regression test that can distinguish "before" from "after" for this specific
line.

Instead, add one baseline test in `test/Compiler.Dynamic.Tests` (the existing home for tests exercising
`AddDynamicPages()`'s DI wiring, e.g. `DynamicCompilationTests.cs`) that builds a minimal host with
`.AddDynamicPages()`, resolves `host.Services.GetRequiredService<IOptions<CompilationSection>>()`, and
asserts its default values (e.g. `Debug == true`, matching `CompilationSection`'s field initializer). This
establishes coverage for `CompilationSection` as a registered Options type — something that has zero test
coverage today — for sub-phase 3.5 to extend once real `<compilation>` XML binding lands, rather than
proving this line itself changed behavior.

## Non-goals

- No `<compilation>` web.config XML binding — that's sub-phase 3.5, which will use the harness from
  `docs/designs/WebConfigTestHarness.md`.
- No change to `CompilationSection`'s default values (e.g. `Debug`, `Batch`) — those stay exactly as their
  field initializers define today.
- No wiring of `CompilationSection.Debug` to `IWebHostEnvironment.IsDevelopment()` (considered and explicitly
  deferred by the user — that's real behavior, out of scope for a bare registration step).
