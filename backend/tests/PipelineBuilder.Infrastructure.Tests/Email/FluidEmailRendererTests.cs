using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Infrastructure.Email;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Email;

[TestClass]
public sealed class FluidEmailRendererTests
{
    private FluidEmailRenderer _sut = null!;

    public FluidEmailRendererTests() => CreateSut();

    private void CreateSut() => _sut = new();

    [TestMethod]
    [DataRow(true, "Activate account")]
    [DataRow(false, "Reset password")]
    public void Render_When_AccountEmail_Then_ProducesTextAndHtmlWithTheLink(bool activation, string action)
    {
        var email = _sut.Render(activation ? EmailKind.AccountActivation : EmailKind.PasswordReset, new Dictionary<string, object> { ["link"] = "https://example.test/x?a=1&b=2" });

        email.Text.ShouldContain("https://example.test/x?a=1&b=2");
        email.Html.ShouldContain("href=\"https://example.test/x?a=1&amp;b=2\"");
        email.Html.ShouldContain(action);
        email.Html.ShouldContain("<h1");
    }

    [TestMethod]
    public void Render_When_RunFailureContainsMarkup_Then_EncodesHtmlButNotText()
    {
        var email = _sut.Render(EmailKind.RunFailed, new Dictionary<string, object>
        {
            ["pipelineName"] = "Nightly <export>\nBcc: x", ["pipelineId"] = "p1", ["link"] = "https://example.test/p",
            ["revision"] = 3, ["runId"] = "r1", ["environment"] = "test", ["trigger"] = "Manual",
            ["blockId"] = "csv", ["error"] = "<script>alert(1)</script>"
        });

        email.Subject.ShouldBe("Pipeline run failed: Nightly <export> Bcc: x");
        email.Html.ShouldContain("&lt;script&gt;alert(1)&lt;/script&gt;");
        email.Html.ShouldNotContain("<script>");
        email.Text.ShouldContain("Error: <script>alert(1)</script>");
        email.Html.ShouldContain("Open pipeline");
    }

    [TestMethod]
    public void Render_When_ATemplateVariableIsMissing_Then_Throws()
    {
        Should.Throw<Exception>(() => _sut.Render(EmailKind.PasswordReset, new Dictionary<string, object>()));
    }
}
