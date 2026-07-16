// MIT License.

using System.Web;
using System.Web.UI;
using System.Web.UI.HtmlControls;
using System.Web.UI.WebControls;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WebForms.Tests;

[TestClass]
public class PageTests : HostedTestBase
{
    [TestMethod]
    public async Task EmptyPage()
    {
        // Arrange/Act
        var result = await RunPage<Page1>();

        // Assert
        Assert.AreEqual(string.Empty, result);
    }

    [TestMethod]
    public async Task CustomRender()
    {
        // Arrange/Act
        var result = await RunPage<Page2>();

        // Assert
        Assert.AreEqual("hello", result);
    }

    [TestMethod]
    public async Task PageLoadAddControl()
    {
        // Arrange/Act
        var result = await RunPage<Page3>();

        // Assert
        Assert.AreEqual("hello", result);
    }

    [TestMethod]
    public async Task PageWithForm()
    {
        // Arrange/Act
        var result = await RunPage<Page4>(services => services.AddSingleton<IDataProtectionProvider, NoopDataProtector>());

        // Assert
        Assert.AreEqual(
            """
            <form method="post" action="/" id="ctl00">
            <div class="aspNetHidden">
            <input type="hidden" name="__VIEWSTATE" id="__VIEWSTATE" value="/wEPDwUBMGRk" />
            </div>
            <input name="ctl01" type="text" />
            <div class="aspNetHidden">

            	<input type="hidden" name="__VIEWSTATEGENERATOR" id="__VIEWSTATEGENERATOR" value="8F8BA9E8" />
            	<input type="hidden" name="__EVENTVALIDATION" id="__EVENTVALIDATION" value="/wEdAALp+G+lQzepScQVM6YXqLF18U64O7P3hu9FCADqHdzsag==" />
            </div></form>
            """.ReplaceLineEndings(),
            result.ReplaceLineEndings());
    }

    [TestMethod]
    public void EnableViewStateMac_CannotBeDisabled()
    {
        // Arrange
        var page = new Page1();

        // Act/Assert: disabling ViewState MAC validation is a known RCE vector (DevDiv #461378) and must
        // never be permitted, regardless of what a page/config tries to set it to.
        Assert.ThrowsException<HttpException>(() => page.EnableViewStateMac = false);
        Assert.IsTrue(page.EnableViewStateMac);
    }

    [TestMethod]
    public async Task SyncProcessRequestDoesNotThrow()
    {
        // Arrange/Act: calls IHttpHandler.ProcessRequest directly (bypassing the async-handler dispatch that
        // normal requests use) to confirm the synchronous entry point runs the page instead of throwing.
        var result = await RunPageViaSyncHandler<Page3>();

        // Assert
        Assert.AreEqual("hello", result);
    }

    [TestMethod]
    public async Task PostBackRaisesEventAndPersistsChangedValueViaViewState()
    {
        // Arrange/Act
        var result = await RunPostBack<Page5>(new Dictionary<string, string>
        {
            ["TextBox1"] = "hello",
            ["Button1"] = "Submit",
        });

        // Assert: the label only gets set inside the Button's Click handler, off the TextBox's post-back value,
        // so seeing it here proves both the postback event fired and the changed value round-tripped.
        Assert.IsTrue(result.Contains("""<span id="Label1">hello</span>"""), $"Expected the label to reflect the changed TextBox value. Actual: {result}");
    }

    // Allows for data protection to be turned off so ViewState/EventValidation output is deterministic for assertions.
    private sealed class NoopDataProtector : IDataProtector, IDataProtectionProvider
    {
        public IDataProtector CreateProtector(string purpose) => this;

        public byte[] Protect(byte[] plaintext) => plaintext;

        public byte[] Unprotect(byte[] protectedData) => protectedData;
    }

    private sealed class PageWithRoutingAPI : Page
    {
        protected override void FrameworkInitialize()
        {
            Controls.Add(new LiteralControl("hello"));
            Label lbl = new Label();
            Controls.Add(lbl);
            Controls[1].ID = Controls[0].GetRouteUrl("ProductsByCategoryRoute", new { categoryName = "MyTest" });
        }
    }
    private sealed class Page1 : Page
    {
    }

    private sealed class Page2 : Page
    {
        protected override void Render(HtmlTextWriter writer)
        {
            writer.Write("hello");
        }
    }

    private sealed class Page3 : Page
    {
        protected override void FrameworkInitialize()
        {
            Controls.Add(new LiteralControl("hello"));
        }
    }

    private sealed class Page4 : Page
    {
        protected override void FrameworkInitialize()
        {
            base.FrameworkInitialize();

            var form = new HtmlForm();
            form.Controls.Add(new TextBox());

            Controls.Add(form);
        }
    }

    private sealed class Page5 : Page
    {
        protected override void FrameworkInitialize()
        {
            base.FrameworkInitialize();

            var textBox = new TextBox { ID = "TextBox1" };
            var label = new Label { ID = "Label1" };
            var button = new Button { ID = "Button1", Text = "Submit" };
            button.Click += (s, e) => label.Text = textBox.Text;

            var form = new HtmlForm();
            form.Controls.Add(textBox);
            form.Controls.Add(label);
            form.Controls.Add(button);

            Controls.Add(form);
        }
    }

}
