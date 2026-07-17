// MIT License.

using System.Web.UI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WebForms.Tests;

[TestClass]
public class WebConfigTests : HostedTestBase
{
    [TestMethod]
    public async Task SystemWebAttributesAreFlattenedIntoConfiguration()
    {
        // Arrange
        const string webConfigXml = """
            <configuration>
              <system.web>
                <pages enableSessionState="True" />
              </system.web>
            </configuration>
            """;

        // Act
        using var host = await CreateHostAsync<EmptyPage>(webConfigXml: webConfigXml);
        var configuration = host.Services.GetRequiredService<IConfiguration>();

        // Assert
        Assert.AreEqual("True", configuration["system.web:pages:enableSessionState"]);
    }

    [TestMethod]
    public async Task RepeatedSystemWebElementsAreFlattenedAsIndexedArray()
    {
        // Arrange
        const string webConfigXml = """
            <configuration>
              <system.web>
                <compilation>
                  <assemblies>
                    <add assembly="Foo" />
                    <add assembly="Bar" />
                  </assemblies>
                </compilation>
              </system.web>
            </configuration>
            """;

        // Act
        using var host = await CreateHostAsync<EmptyPage>(webConfigXml: webConfigXml);
        var configuration = host.Services.GetRequiredService<IConfiguration>();

        // Assert
        Assert.AreEqual("Foo", configuration["system.web:compilation:assemblies:add:0:assembly"]);
        Assert.AreEqual("Bar", configuration["system.web:compilation:assemblies:add:1:assembly"]);
    }

    [TestMethod]
    public async Task RunPageAcceptsWebConfigXmlWithoutAffectingRenderedOutput()
    {
        // Arrange
        const string webConfigXml = """
            <configuration>
              <system.web>
                <pages enableSessionState="True" />
              </system.web>
            </configuration>
            """;

        // Act
        var result = await RunPage<EmptyPage>(webConfigXml: webConfigXml);

        // Assert
        Assert.AreEqual(string.Empty, result);
    }

    private sealed class EmptyPage : Page
    {
    }
}
