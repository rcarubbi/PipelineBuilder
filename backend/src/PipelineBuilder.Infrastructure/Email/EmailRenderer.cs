using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Fluid;

namespace PipelineBuilder.Infrastructure.Email;

internal enum EmailKind { AccountActivation, PasswordReset, RunFailed }

internal sealed record RenderedEmail(string Subject, string Text, string Html);

internal interface IEmailRenderer
{
    RenderedEmail Render(EmailKind kind, IReadOnlyDictionary<string, object> values);
}

/// <summary>Renders each message from embedded Liquid templates: a subject, a text body and an HTML body inside one shared layout.</summary>
internal sealed class FluidEmailRenderer : IEmailRenderer
{
    private const string ApplicationName = "Pipeline Builder";
    private const string LayoutName = "layout.html";
    private static readonly HtmlEncoder HtmlEncoding = HtmlEncoder.Create(UnicodeRanges.All);
    private static readonly TemplateOptions Options = new TemplateOptionsBuilder().WithStrictVariables().Build();

    private sealed record Definition(string Name, string Subject);

    private static readonly IReadOnlyDictionary<EmailKind, Definition> Definitions = new Dictionary<EmailKind, Definition>
    {
        [EmailKind.AccountActivation] = new("account-activation", $"Activate your {ApplicationName} account"),
        [EmailKind.PasswordReset] = new("password-reset", $"Reset your {ApplicationName} password"),
        [EmailKind.RunFailed] = new("run-failed", "Pipeline run failed: {{ pipelineName }}")
    };

    private readonly Dictionary<EmailKind, IFluidTemplate> _subjects;
    private readonly Dictionary<EmailKind, IFluidTemplate> _texts;
    private readonly Dictionary<EmailKind, IFluidTemplate> _bodies;
    private readonly IFluidTemplate _layout;

    public FluidEmailRenderer()
    {
        var parser = new FluidParser();
        IFluidTemplate Parse(string source, string name) => parser.TryParse(source, out var template, out var error)
            ? template
            : throw new InvalidOperationException($"Email template '{name}' is invalid: {error}");
        _subjects = Definitions.ToDictionary(item => item.Key, item => Parse(item.Value.Subject, item.Value.Name + ".subject"));
        _texts = Definitions.ToDictionary(item => item.Key, item => Parse(Load(item.Value.Name + ".txt"), item.Value.Name + ".txt"));
        _bodies = Definitions.ToDictionary(item => item.Key, item => Parse(Load(item.Value.Name + ".html"), item.Value.Name + ".html"));
        _layout = Parse(Load(LayoutName), LayoutName);
    }

    public RenderedEmail Render(EmailKind kind, IReadOnlyDictionary<string, object> values)
    {
        var subject = Run(_subjects[kind], values, NullEncoder.Default).ReplaceLineEndings(" ").Trim();
        var content = Run(_bodies[kind], values, HtmlEncoding);
        var layoutValues = new Dictionary<string, object> { ["title"] = subject, ["content"] = content };
        return new(subject, Run(_texts[kind], values, NullEncoder.Default).Trim(), Run(_layout, layoutValues, HtmlEncoding));
    }

    private static string Run(IFluidTemplate template, IReadOnlyDictionary<string, object> values, TextEncoder encoder)
    {
        var context = new TemplateContext(Options);
        foreach (var (name, value) in values) context.SetValue(name, value);
        return template.Render(context, encoder);
    }

    private static string Load(string name)
    {
        using var stream = typeof(FluidEmailRenderer).Assembly.GetManifestResourceStream($"{name}.liquid")
            ?? throw new InvalidOperationException($"Email template '{name}.liquid' is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
