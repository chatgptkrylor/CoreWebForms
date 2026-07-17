// MIT License.

using System.Text.RegularExpressions;
using System.Web;
using System.Web.UI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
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
    // Allows data protection to be turned off so ViewState/EventValidation output is deterministic for assertions.
    protected sealed class NoopDataProtector : IDataProtector, IDataProtectionProvider
    {
        public IDataProtector CreateProtector(string purpose) => this;

        public byte[] Protect(byte[] plaintext) => plaintext;

        public byte[] Unprotect(byte[] protectedData) => protectedData;
    }

    protected async Task<string> RunPage<TPage>(Action<IServiceCollection>? servicesConfigure = null, string? path = null, string? webConfigXml = null)
        where TPage : Page, new()
    {
        using var host = await CreateHostAsync<TPage>(servicesConfigure, webConfigXml);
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
                        .AddWebForms()
                        .AddScriptManager();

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
    protected async Task<string> RunPostBack<TPage>(IDictionary<string, string> formValues, Action<IServiceCollection>? servicesConfigure = null, string? path = null, string? webConfigXml = null)
        where TPage : Page, new()
    {
        path ??= "/";
        var (host, client, postData) = await PreparePostBackAsync<TPage>(formValues, servicesConfigure, path, webConfigXml);
        using var disposeHost = host;
        using var disposeClient = client;

        using var response = await client.PostAsync(path, new FormUrlEncodedContent(postData));
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>
    /// Like <see cref="RunPostBack{TPage}"/>, but marks the POST as an UpdatePanel async postback (the
    /// <c>__ASYNCPOST</c> form field and <c>X-MicrosoftAjax: Delta=true</c> header that
    /// <c>PageRequestManager.IsAsyncPostBackRequest</c> checks for), returning the pipe-delimited delta
    /// response body instead of a full HTML page.
    /// </summary>
    protected async Task<string> RunAsyncPostBack<TPage>(IDictionary<string, string> formValues, Action<IServiceCollection>? servicesConfigure = null, string? path = null, string? webConfigXml = null)
        where TPage : Page, new()
    {
        path ??= "/";
        var (host, client, postData) = await PreparePostBackAsync<TPage>(formValues, servicesConfigure, path, webConfigXml);
        using var disposeHost = host;
        using var disposeClient = client;
        postData["__ASYNCPOST"] = "true";

        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(postData),
        };
        request.Headers.Add("X-MicrosoftAjax", "Delta=true");

        using var response = await client.SendAsync(request);
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>
    /// Shared setup for <see cref="RunPostBack{TPage}"/>/<see cref="RunAsyncPostBack{TPage}"/>: hosts
    /// <typeparamref name="TPage"/>, performs the initial GET, and scrapes its rendered hidden fields
    /// (__VIEWSTATE, __EVENTVALIDATION, etc.) merged with <paramref name="formValues"/> into POST data. The
    /// caller owns disposing the returned <see cref="IHost"/> and <see cref="HttpClient"/>.
    /// </summary>
    private static async Task<(IHost Host, HttpClient Client, Dictionary<string, string> PostData)> PreparePostBackAsync<TPage>(IDictionary<string, string> formValues, Action<IServiceCollection>? servicesConfigure, string path, string? webConfigXml = null)
        where TPage : Page, new()
    {
        var host = await CreateHostAsync<TPage>(servicesConfigure, webConfigXml);
        var client = host.GetTestClient();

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

        return (host, client, postData);
    }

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
                        .AddWebForms()
                        .AddScriptManager();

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

    [GeneratedRegex("""<input type="hidden" name="(?<name>[^"]+)" id="[^"]*" value="(?<value>[^"]*)" />""")]
    private static partial Regex HiddenFieldRegex();

    private sealed class HandlerFeature(IHttpHandler handler) : IHttpHandlerFeature
    {
        public IHttpHandler? Current { get; set; } = handler;
        public IHttpHandler? Previous => null;
    }
}
