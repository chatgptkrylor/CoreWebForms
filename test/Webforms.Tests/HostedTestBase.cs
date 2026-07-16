// MIT License.

using System.Text.RegularExpressions;
using System.Web;
using System.Web.UI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SystemWebAdapters;
using Microsoft.AspNetCore.SystemWebAdapters.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WebForms.Tests;

public abstract partial class HostedTestBase
{
    protected async Task<string> RunPage<TPage>(Action<IServiceCollection>? servicesConfigure = null, string? path = null)
        where TPage : Page, new()
    {
        using var host = await CreateHostAsync<TPage>(servicesConfigure);
        using var client = host.GetTestClient();

        return await client.GetStringAsync(path ?? "/");
    }

    /// <summary>
    /// Bypasses endpoint routing's IHttpAsyncHandler-first dispatch (see HttpHandlerEndpointFactory) and calls
    /// the page's synchronous <see cref="IHttpHandler.ProcessRequest"/> directly, to exercise that code path.
    /// </summary>
    protected async Task<string> RunPageViaSyncHandler<TPage>(Action<IServiceCollection>? servicesConfigure = null, string? path = null)
        where TPage : Page, new()
    {
        using var host = await Host.CreateDefaultBuilder()
            .ConfigureWebHost(app =>
            {
                app.UseTestServer();
                app.Configure(app =>
                {
                    app.UseSession();
                    app.UseSystemWebAdapters();
                    app.Run(context =>
                    {
                        // System.Web's Response.Write is synchronous, and this bypasses the endpoint routing/
                        // response-buffering machinery that normally makes that safe against Kestrel/TestServer's
                        // response stream, so allow it explicitly for this direct call.
                        var bodyControl = context.Features.Get<IHttpBodyControlFeature>();
                        if (bodyControl is { })
                        {
                            bodyControl.AllowSynchronousIO = true;
                        }

                        IHttpHandler handler = new TPage();
                        context.Features.Set<IHttpHandlerFeature>(new HandlerFeature(handler));

                        var systemWebContext = context.AsSystemWeb();
                        handler.ProcessRequest(systemWebContext);
                        return Task.CompletedTask;
                    });
                });
                app.ConfigureServices(services =>
                {
                    services.AddDistributedMemoryCache();
                    services.AddSystemWebAdapters()
                        .AddWrappedAspNetCoreSession()
                        .AddWebForms();

                    servicesConfigure?.Invoke(services);
                });
            })
            .StartAsync();

        using var client = host.GetTestClient();

        return await client.GetStringAsync(path ?? "/");
    }

    /// <summary>
    /// Performs an initial GET to collect the rendered hidden fields (__VIEWSTATE, __EVENTVALIDATION, etc.), then
    /// POSTs them back along with <paramref name="formValues"/> to simulate a browser postback.
    /// </summary>
    protected async Task<string> RunPostBack<TPage>(IDictionary<string, string> formValues, Action<IServiceCollection>? servicesConfigure = null, string? path = null)
        where TPage : Page, new()
    {
        path ??= "/";
        using var host = await CreateHostAsync<TPage>(servicesConfigure);
        using var client = host.GetTestClient();

        var initialHtml = await client.GetStringAsync(path);

        var postData = new Dictionary<string, string>();
        foreach (Match match in HiddenFieldRegex().Matches(initialHtml))
        {
            postData[match.Groups["name"].Value] = match.Groups["value"].Value;
        }
        foreach (var (key, value) in formValues)
        {
            postData[key] = value;
        }

        using var response = await client.PostAsync(path, new FormUrlEncodedContent(postData));
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<IHost> CreateHostAsync<TPage>(Action<IServiceCollection>? servicesConfigure)
        where TPage : Page, new()
    {
        return await Host.CreateDefaultBuilder()
            .ConfigureWebHost(app =>
            {
                app.UseTestServer();
                app.Configure(app =>
                {
                    app.UseRouting();
                    app.UseSession();
                    app.UseSystemWebAdapters();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapHttpHandlers();
                    });
                });
                app.ConfigureServices(services =>
                {
                    services.AddDistributedMemoryCache();
                    services.AddRouting();
                    services.AddSystemWebAdapters()
                        .AddWrappedAspNetCoreSession()
                        .AddHttpHandler<TPage>("/")
                        .AddWebForms();

                    servicesConfigure?.Invoke(services);

                });
            })
            .StartAsync();
    }

    [GeneratedRegex("""<input type="hidden" name="(?<name>[^"]+)" id="[^"]*" value="(?<value>[^"]*)" />""")]
    private static partial Regex HiddenFieldRegex();

    private sealed class HandlerFeature(IHttpHandler handler) : IHttpHandlerFeature
    {
        public IHttpHandler? Current { get; set; } = handler;
        public IHttpHandler? Previous => null;
    }
}
