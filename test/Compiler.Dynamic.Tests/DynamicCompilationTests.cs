// MIT License.

using System.Diagnostics;
using System.Net;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WebForms.Features;

namespace Compiler.Dynamic.Tests;

[TestClass]
public partial class DynamicCompilationTests
{
    private readonly TestContext _context;

    public DynamicCompilationTests(TestContext context)
    {
        _context = context;
    }

    [DataTestMethod]
    [DataRow("test01", "basic_page.aspx", "mapped-page")]
    [DataRow("test02", "code_behind.aspx")]
    [DataRow("test03", "page_with_master.aspx")]
    [DataRow("test04", "page_with_master.aspx", "other_page_with_master.aspx", "page_with_master.aspx")]
    [DataRow("test05", "error_page.aspx")]
    [DataRow("test06", "route_url_expressionbuilder.aspx")]
    [DataRow("test07", "redirect_page.aspx")]
    [DataRow("test08", "scripts.aspx")]
    [DataRow("test09", "basic_page_with_usercontrol.aspx")]
    [DataRow("test10", "loadusercontrol.aspx")]
    [DataRow("test11", "cspage.aspx")]
    [DataRow("test12", "folder/subfolder.aspx")]
    [DataRow("test13", "custom_base_property.aspx")]
    [DataRow("test14", "sitemapdemo.aspx")]
    [DataRow("test15", "ObjectDataSourceSample.aspx")]
    public async Task CompiledPageRuns(string test, params string[] pages)
    {
        if (test == "test13")
        {
            Assert.Inconclusive("Not implemented yet");
        }

        // Arrange
        using var cts = Debugger.IsAttached ? new CancellationTokenSource() : new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var contentProvider = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "assets", test));
        var expectedPages = pages
            .Select((page, index) => $"{NormalizePage(page)}._{index}.html")
            .Select(expectedHtmlPath =>
            {
                if (contentProvider.GetFileInfo(expectedHtmlPath) is { Exists: true } file)
                {
                    using var stream = file.CreateReadStream();
                    using var reader = new StreamReader(stream);

                    return reader.ReadToEnd();
                }

                return string.Empty;
            })
            .ToList();

        using var host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration((ctx, _) =>
            {
                ctx.HostingEnvironment.ContentRootFileProvider = contentProvider;
            })
            .ConfigureWebHost(app =>
            {
                app.UseTestServer();
                app.Configure(app =>
                {
                    app.UseRouting();
                    app.UseSession();
                    app.UseSystemWebAdapters();
                    app.Use((ctx, next) =>
                    {
                        if (ctx.GetEndpoint() is { })
                        {
                            Assert.IsNotNull(ctx.Features.Get<IWebFormsCompilationFeature>());
                        }

                        return next(ctx);
                    });
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapHttpHandlers();
                    });
                });
                app.ConfigureServices(services =>
                {
                    services.ConfigureHttpJsonOptions(options =>
                    {
                        options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
                        options.SerializerOptions.WriteIndented = true;
                    });

                    services.AddDistributedMemoryCache();
                    services.AddRouting();
                    services.AddSystemWebAdapters()
                        .AddWrappedAspNetCoreSession()
                        .AddRouting(routes =>
                        {
                            routes.MapPageRoute("MappedPage", "/mapped-page", pages[0]);

                            // for route builder test
                            routes.MapPageRoute("Test", "/test", pages[0]);
                        })
                        .AddWebForms()
                        .AddScriptManager()
                        .AddDynamicPages();
                    services.AddSingleton<IDataProtectionProvider, NoopDataProtector>();
                    if (test == "test14")
                    {
                        services.Configure<SiteMapOptions>(
                            options =>
                            {
                                options.DefaultProvider = "AspNetXmlSiteMapProvider";
                                options.Enabled = true;
                            });
                    }
                });
            })
            .Start();

        // Act
        var client = host.GetTestClient();

        for (int i = 0; i < pages.Length; i++)
        {
            var expectedHtml = expectedPages[i];
            var page = pages[i];

            string? result = null;
            var currentPage = page;

            do
            {
                using var response = await client.GetAsync(currentPage, cts.Token);

                if (response.StatusCode == HttpStatusCode.Found)
                {
                    currentPage = response.Headers.Location!.ToString();
                }
                else if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.InternalServerError)
                {
                    result = await response.Content.ReadAsStringAsync();
                }
                else
                {
                    await Task.Delay(250, cts.Token);
                }
            } while (result is null);

            var tempPath = Path.Combine(Path.GetTempPath(), $"{NormalizePage(page)}._{i}.html");
            File.WriteAllText(tempPath, result);
            _context.WriteLine($"Wrote result to {tempPath}");

            // test14 is the one fixture whose __VIEWSTATE content is inherently non-deterministic (see
            // RedactViewState); every other fixture's ViewState is fully deterministic (MAC is disabled via
            // NoopDataProtector below) and should keep being checked byte-for-byte like the rest of the page.
            if (test == "test14")
            {
                Assert.AreEqual(RedactViewState(RedactResourceTokens(expectedHtml.ReplaceLineEndings())), RedactViewState(RedactResourceTokens(result.ReplaceLineEndings())));
            }
            else
            {
                Assert.AreEqual(RedactResourceTokens(expectedHtml.ReplaceLineEndings()), RedactResourceTokens(result.ReplaceLineEndings()));
            }
        }
    }

    private static string NormalizePage(string path) => path.Replace("/", "__");

    // __VIEWSTATE itself is deterministic (MAC is disabled via NoopDataProtector below), but its *content* is not
    // when a page includes SiteMapNodes without a url attribute: XmlSiteMapProvider.ConvertFromXmlNode assigns
    // those a fresh Guid.NewGuid() as their key on every site map load (this is faithful classic-Framework
    // behavior, see test14/Web.sitemap's url-less "Home"/"Services" nodes), which flows into the Menu control's
    // ViewState. Redact the field's value so the fixture can still assert everything else exactly.
    private static string RedactViewState(string html) => ViewStateFieldRegex().Replace(html, "$1(dynamic)$2");

    [GeneratedRegex("""(name="__VIEWSTATE" id="__VIEWSTATE" value=")[^"]*(")""")]
    private static partial Regex ViewStateFieldRegex();

    // The embedded-script resource URL token (/__webforms/resource?s=<base64>) encodes the rendering
    // assembly's full name, including its Version - which is 1.0.0.0 in an unstamped local dev build but a
    // real GitVersion-computed value (e.g. 0.2.0.0) in CI. Redact the whole opaque token so fixtures compare
    // correctly in both environments; nothing about page correctness is asserted by pinning this specific
    // encoded value. This was the likely reason test08 was originally marked "Currently broken on CI" before
    // it got un-skipped - see docs/compatibility-gaps.md.
    private static string RedactResourceTokens(string html) => ResourceTokenRegex().Replace(html, "resource?s=(dynamic)");

    [GeneratedRegex("""resource\?s=[A-Za-z0-9_-]+""")]
    private static partial Regex ResourceTokenRegex();

    // Allows for data protection to be turned off for testing purposes.
    private sealed class NoopDataProtector : IDataProtector, IDataProtectionProvider
    {
        public IDataProtector CreateProtector(string purpose) => this;

        public byte[] Protect(byte[] plaintext) => plaintext;

        public byte[] Unprotect(byte[] protectedData) => protectedData;
    }
}
