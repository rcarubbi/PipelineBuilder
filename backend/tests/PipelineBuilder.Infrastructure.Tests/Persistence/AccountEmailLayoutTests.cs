using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Persistence;

[TestClass]
public sealed class AccountEmailLayoutTests
{
    [TestMethod]
    public void ToHtml_WhenBodyContainsHttpLink_ThenRendersEscapedCallToAction()
    {
        var html = AccountEmailLayout.ToHtml("Reset your password", "Use this link:\n\nhttps://example.test/reset?a=1&b=2");

        html.ShouldContain("<h1");
        html.ShouldContain("Reset your password");
        html.ShouldContain("Reset password");
        html.ShouldContain("href=\"https://example.test/reset?a=1&amp;b=2\"");
        html.ShouldContain("If you didn’t request this, you can safely ignore this email.");
    }

    [TestMethod]
    public void ToHtml_WhenActivationSubject_ThenLabelsCallToActionForActivation()
    {
        var html = AccountEmailLayout.ToHtml("Activate your Pipeline Builder account", "Activate your account:\nhttps://example.test/activate");

        html.ShouldContain("Activate account");
        html.ShouldNotContain("Continue securely");
    }

    [TestMethod]
    public void ToHtml_WhenContentContainsMarkupOrUnsafeUrl_ThenEncodesItAsText()
    {
        var html = AccountEmailLayout.ToHtml("Activate <account>", "<script>alert(1)</script>\njavascript:alert(1)");

        html.ShouldContain("Activate &lt;account&gt;");
        html.ShouldContain("&lt;script&gt;alert(1)&lt;/script&gt;");
        html.ShouldContain("javascript:alert(1)");
        html.ShouldNotContain("href=\"javascript:");
    }
}
