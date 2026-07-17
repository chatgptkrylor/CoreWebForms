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
