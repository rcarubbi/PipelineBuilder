using System.Net;
using System.Text;

namespace PipelineBuilder.Infrastructure.Persistence;

internal static class AccountEmailLayout
{
    public static string ToHtml(string subject, string textBody)
    {
        var content = new StringBuilder();
        var action = "Continue securely";
        if (subject.Contains("activate", StringComparison.OrdinalIgnoreCase))
            action = "Activate account";
        else if (subject.Contains("reset", StringComparison.OrdinalIgnoreCase))
            action = "Reset password";
        else if (subject.Contains("pipeline run failed", StringComparison.OrdinalIgnoreCase))
            action = "Open pipeline";
        foreach (var line in textBody.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("If you did not request this", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("If you were not expecting this email", StringComparison.OrdinalIgnoreCase))
                continue;

            if (Uri.TryCreate(line, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                var url = WebUtility.HtmlEncode(uri.AbsoluteUri);
                content.Append("<p style=\"margin:24px 0;text-align:center\"><a href=\"").Append(url)
                    .Append("\" style=\"display:inline-block;padding:14px 24px;border-radius:5px;background:#087e83;color:#ffffff;font-family:Arial,sans-serif;font-size:15px;font-weight:bold;text-decoration:none\">")
                    .Append(action)
                    .Append("</a></p>");
            }
            else
            {
                content.Append("<p style=\"margin:0 0 16px;color:#405a55;font-family:Arial,sans-serif;font-size:15px;line-height:1.6\">")
                    .Append(WebUtility.HtmlEncode(line))
                    .Append("</p>");
            }
        }

        return $"""
            <!doctype html>
            <html lang="en">
            <body style="margin:0;padding:32px 16px;background:#f1f4ee">
              <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="max-width:560px;margin:0 auto;border:1px solid #bdcbc2;border-radius:8px;background:#fafcf8">
                <tr><td style="padding:24px 32px;border-bottom:1px solid #dce6df;color:#075f64;font-family:Arial,sans-serif;font-size:14px;font-weight:bold;letter-spacing:.04em">PIPELINE BUILDER</td></tr>
                <tr><td style="padding:28px 32px 20px">
                  <h1 style="margin:0 0 20px;color:#18363a;font-family:Arial,sans-serif;font-size:24px;line-height:1.25">{WebUtility.HtmlEncode(subject)}</h1>
                  {content}
                </td></tr>
                <tr><td style="padding:18px 32px;border-top:1px solid #dce6df;color:#60736c;font-family:Arial,sans-serif;font-size:12px;line-height:1.6">If you didn’t request this, you can safely ignore this email.</td></tr>
              </table>
            </body>
            </html>
            """;
    }
}
