// MIT License.

using System.Web.UI;
using System.Web.UI.HtmlControls;
using System.Web.UI.WebControls;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WebForms.Tests;

[TestClass]
public class UpdatePanelTests : HostedTestBase
{
    [TestMethod]
    public async Task AsyncPostBackRendersUpdatedPanelContentAsDelta()
    {
        // Arrange/Act: click the button inside the UpdatePanel via an async (AJAX) postback.
        var result = await RunAsyncPostBack<AjaxPage>(new Dictionary<string, string>
        {
            ["Button1"] = "Click",
        }, services => services.AddSingleton<IDataProtectionProvider, NoopDataProtector>());

        // Assert: the response is the pipe-delimited delta format (PageRequestManager.EncodeString), not a full
        // HTML page, and it carries the panel's re-rendered content reflecting the postback event.
        Assert.IsTrue(result.Contains("|updatePanel|"), $"Expected an updatePanel delta segment. Actual: {result}");
        Assert.IsTrue(result.Contains("I am postback!"), $"Expected the delta payload to reflect the Button1 click updating Label1. Actual: {result}");
        Assert.IsFalse(result.Contains("<html"), $"Async postback response should not be a full HTML document. Actual: {result}");
    }

    // Mirrors samples/WebFormsSample/ajax.aspx: a ScriptManager + UpdatePanel containing a Label updated by a
    // Button's Click handler, driven entirely through an UpdatePanel async postback.
    private sealed class AjaxPage : Page
    {
        protected override void FrameworkInitialize()
        {
            base.FrameworkInitialize();

            var scriptManager = new ScriptManager { ID = "ScriptManager1", EnablePartialRendering = true };

            var label = new Label { ID = "Label1", Text = "Do ->" };
            var button = new Button { ID = "Button1", Text = "Click" };
            button.Click += (s, e) => label.Text = "I am postback!";

            var panel = new UpdatePanel { ID = "UpdatePanel1" };
            panel.ContentTemplateContainer.Controls.Add(label);
            panel.ContentTemplateContainer.Controls.Add(button);

            var form = new HtmlForm { ID = "form1" };
            form.Controls.Add(scriptManager);
            form.Controls.Add(panel);

            Controls.Add(form);
        }
    }
}
