# Register CompilationSection as Options (Phase 3.3) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give `CompilationSection` an explicit `AddOptions<CompilationSection>()` registration, matching the existing `PagesSection` pattern, so sub-phase 3.5 has an obvious place to chain real `<compilation>` config binding.

**Architecture:** One line added to `AddWebFormsCompilationCore` in `src/Compiler.Dynamic/WebFormsCompilerExtensions.cs`, right after the existing `PagesSection` registration. No `.Configure(...)` chained — deliberately a no-behavior-change scaffold. One baseline test added to `test/Compiler.Dynamic.Tests` proving `IOptions<CompilationSection>` resolves through the real `AddDynamicPages()` DI chain.

**Tech Stack:** .NET 9, `Microsoft.Extensions.Options`, MSTest, plain generic `Host` (no `TestServer`/web host needed — confirmed empirically, see note in Task 1).

## Global Constraints

- Target framework: `net9.0` (no `TargetFrameworks` changes anywhere).
- No `.Configure(...)` chained onto `AddOptions<CompilationSection>()` in this plan — no `<compilation>` XML binding (that's sub-phase 3.5), no change to `CompilationSection`'s default values, no wiring of `Debug` to `IWebHostEnvironment.IsDevelopment()` (considered and explicitly deferred by the user).
- This entire plan is one PR (sub-phase 3.3), matching the cadence already used for 3.1 and 3.2.
- Reference: `docs/designs/CompilationSectionOptions.md` (approved design doc this plan implements) and `docs/compatibility-roadmap.md` (sub-phase 3.3 section).
- **Important framing for this task:** `AddOptions<CompilationSection>()` is observably a no-op today — `IOptions<CompilationSection>` already resolves with correct default values *before* this change, because `PagesSection`'s own `AddOptions<PagesSection>()` call (same file) already activates the generic Options infrastructure as a side effect. This was confirmed empirically (built the exact test below against the *unmodified* codebase — it already passes). This means the test in Task 1 cannot fail-then-pass in the usual TDD sense; it's written and verified passing both before and after the code change, and its purpose is establishing baseline coverage for sub-phase 3.5, not catching a regression in this line. Don't be alarmed when Step 2 below (intended as "verify it fails") instead passes — that's the expected, correct outcome; the note in Step 2 explains why.

---

### Task 1: Register `CompilationSection` and add a baseline coverage test

**Files:**
- Modify: `src/Compiler.Dynamic/WebFormsCompilerExtensions.cs`
- Create: `test/Compiler.Dynamic.Tests/CompilationSectionOptionsTests.cs`

**Interfaces:**
- Consumes: `System.Web.UI.CompilationSection` (`src/WebForms/Compilation/TemplateParser.cs`), `Microsoft.AspNetCore.Builder.WebFormsServiceExtensions.AddWebForms(this IServiceCollection, ...)` (`src/WebForms/WebFormsServiceExtensions.cs:38`), `Microsoft.Extensions.DependencyInjection.WebFormsCompilerExtensions.AddDynamicPages(this IWebFormsBuilder)` (`src/Compiler.Dynamic/WebFormsCompilerExtensions.cs:36`).
- Produces: `CompilationSection` is now resolvable via `IOptions<CompilationSection>` through an explicit, intentional registration (previously only incidental). No new public API — `AddWebFormsCompilationCore` stays `private`.

- [ ] **Step 1: Write the test**

Create `test/Compiler.Dynamic.Tests/CompilationSectionOptionsTests.cs`:

```csharp
// MIT License.

using System.Web.UI;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Compiler.Dynamic.Tests;

[TestClass]
public class CompilationSectionOptionsTests
{
    // This is a baseline coverage test, not a regression test: IOptions<CompilationSection> already
    // resolves with these default values before AddOptions<CompilationSection>() exists, because
    // PagesSection's own registration (same AddWebFormsCompilationCore method) already activates the
    // generic Options infrastructure as a side effect. It passes both before and after this change.
    // Its purpose is establishing that CompilationSection is a properly registered Options type
    // (zero test coverage existed for it before this) for sub-phase 3.5 to build real config-binding
    // assertions on top of.
    [TestMethod]
    public async Task CompilationSectionResolvesWithDefaultValues()
    {
        // Arrange/Act
        using var host = Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddWebForms().AddDynamicPages();
            })
            .Build();

        var options = host.Services.GetRequiredService<IOptions<CompilationSection>>();

        // Assert
        Assert.IsTrue(options.Value.Debug);
        Assert.IsFalse(options.Value.Explicit);
        Assert.IsFalse(options.Value.Strict);
        Assert.IsFalse(options.Value.Batch);

        await Task.CompletedTask;
    }
}
```

- [ ] **Step 2: Run it to confirm the current (pre-change) baseline**

Run: `~/.dotnet/dotnet test test/Compiler.Dynamic.Tests/Compiler.Dynamic.Tests.csproj --filter "ClassName=Compiler.Dynamic.Tests.CompilationSectionOptionsTests"`
Expected: `Passed! - Failed: 0, Passed: 1, Skipped: 0` — **already passes** against the unmodified codebase. This is correct and expected per the Global Constraints note above; it is not a sign the test is broken or unnecessary. Do not try to make it fail first — there is no code path that would make it fail without also breaking `PagesSection` (which is unrelated to this task).

- [ ] **Step 3: Add the `CompilationSection` registration**

In `src/Compiler.Dynamic/WebFormsCompilerExtensions.cs`, in the `AddWebFormsCompilationCore` method, the existing code ends with:

```csharp
            .Configure<IMetadataProvider>((options, metadata) =>
            {
                foreach (var control in metadata.ControlAssemblies)
                {
                    foreach (var tag in control.GetCustomAttributes<TagPrefixAttribute>())
                    {
                        options.DefaultTagNamespaceRegisterEntries.Add(new(tag.TagPrefix, tag.NamespaceName, control.FullName));
                    }
                }
            });
    }
```

Change it to add the new registration right after that block, still inside `AddWebFormsCompilationCore`:

```csharp
            .Configure<IMetadataProvider>((options, metadata) =>
            {
                foreach (var control in metadata.ControlAssemblies)
                {
                    foreach (var tag in control.GetCustomAttributes<TagPrefixAttribute>())
                    {
                        options.DefaultTagNamespaceRegisterEntries.Add(new(tag.TagPrefix, tag.NamespaceName, control.FullName));
                    }
                }
            });

        services.AddOptions<CompilationSection>();
    }
```

(Only the addition of the final `services.AddOptions<CompilationSection>();` line before the method's closing `}` — nothing else in the method changes.)

- [ ] **Step 4: Run the test again to confirm it still passes**

Run: `~/.dotnet/dotnet test test/Compiler.Dynamic.Tests/Compiler.Dynamic.Tests.csproj --filter "ClassName=Compiler.Dynamic.Tests.CompilationSectionOptionsTests"`
Expected: `Passed! - Failed: 0, Passed: 1, Skipped: 0` — same result as Step 2, confirming the new registration didn't change behavior (as intended) and didn't break anything.

- [ ] **Step 5: Run the full `Compiler.Dynamic.Tests` suite**

Run: `~/.dotnet/dotnet test test/Compiler.Dynamic.Tests/Compiler.Dynamic.Tests.csproj`
Expected: All tests pass, including the new `CompilationSectionOptionsTests` and every pre-existing test in `DynamicCompilationTests.cs` (confirms the new registration doesn't interfere with the existing dynamic-compilation test pages).

- [ ] **Step 6: Commit**

```bash
git add src/Compiler.Dynamic/WebFormsCompilerExtensions.cs test/Compiler.Dynamic.Tests/CompilationSectionOptionsTests.cs
git commit -m "Register CompilationSection as options"
```

---

### Task 2: Update the roadmap doc

**Files:**
- Modify: `docs/compatibility-roadmap.md`

- [ ] **Step 1: Mark sub-phase 3.3 done**

In `docs/compatibility-roadmap.md`, change the sub-phase 3.3 heading from:

```
**Sub-phase 3.3 — Register `CompilationSection` as real options** (prerequisite for 3.5)
```

to:

```
**Sub-phase 3.3 — Register `CompilationSection` as real options** (prerequisite for 3.5) — DONE
```

and add one sentence after the existing paragraph (matching the style used for 3.1/3.2's "DONE" entries): `services.AddOptions<CompilationSection>()` was added to `AddWebFormsCompilationCore` (`src/Compiler.Dynamic/WebFormsCompilerExtensions.cs`) with no `.Configure(...)` chained — confirmed empirically to be a no-behavior-change scaffold, since `PagesSection`'s own registration already activated the Options infrastructure; see `docs/designs/CompilationSectionOptions.md` and `test/Compiler.Dynamic.Tests/CompilationSectionOptionsTests.cs`.

- [ ] **Step 2: Commit**

```bash
git add docs/compatibility-roadmap.md
git commit -m "Mark Phase 3.3 done in the compatibility roadmap"
```

---

## Verification (end to end)

After all tasks:

1. `~/.dotnet/dotnet build WebFormsBridge.sln` — full solution builds with no errors.
2. `~/.dotnet/dotnet test test/Compiler.Dynamic.Tests/Compiler.Dynamic.Tests.csproj` — all tests pass, including the new `CompilationSectionOptionsTests`.
3. `~/.dotnet/dotnet test` (repo root, all test projects) — confirms nothing outside `Compiler.Dynamic.Tests` regressed.
