using System.Net.Http.Headers;
using System.Text;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal sealed record ApiRequestContext(string BlockId, string Authentication, string? Username, string? Password,
    string? Token, string? ApiKeyName, string? ApiKey, Dictionary<string, string>? Headers, IReadOnlyDictionary<string, string> Secrets)
{
    public static readonly HttpRequestOptionsKey<ApiRequestContext> OptionKey = new("PipelineBuilder.ApiRequestContext");
}

internal sealed class ApiRequestAuthenticationHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Options.TryGetValue(ApiRequestContext.OptionKey, out var context))
        {
            if (context.Headers is not null)
                foreach (var header in context.Headers)
                    request.Headers.TryAddWithoutValidation(header.Key, ResolveSecret(header.Value, context.Secrets, context.BlockId));

            switch (context.Authentication)
            {
                case "basic":
                    var username = ResolveSecret(context.Username, context.Secrets, context.BlockId);
                    var password = ResolveSecret(context.Password, context.Secrets, context.BlockId);
                    if (username is null || string.IsNullOrWhiteSpace(password))
                        throw new PipelineDataException("Basic authentication credentials are missing.", context.BlockId);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));
                    break;
                case "bearer":
                    var token = ResolveSecret(context.Token, context.Secrets, context.BlockId);
                    if (string.IsNullOrWhiteSpace(token))
                        throw new PipelineDataException("Bearer token is missing.", context.BlockId);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    break;
                case "oauth2":
                    if (string.IsNullOrWhiteSpace(context.Token))
                        throw new PipelineDataException("OAuth access token is missing.", context.BlockId);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.Token);
                    break;
                case "apiKey":
                    if (string.IsNullOrWhiteSpace(context.ApiKeyName))
                        throw new PipelineDataException("API key header name is required.", context.BlockId);
                    request.Headers.TryAddWithoutValidation(context.ApiKeyName, ResolveSecret(context.ApiKey, context.Secrets, context.BlockId));
                    break;
            }
        }

        return base.SendAsync(request, cancellationToken);
    }

    private static string? ResolveSecret(string? reference, IReadOnlyDictionary<string, string> secrets, string blockId) =>
        PipelineSecretResolver.ResolveExpression(reference, secrets, blockId);
}
