using System.Net;
using System.Net.Sockets;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

public sealed class PipelineApiClient(HttpClient client, IOptions<PipelineApiOptions> options)
{
    private const int MaxPages = 100;
    private const int MaxRows = 100_000;
    private const int MaxResponseBytes = 10 * 1024 * 1024;

    public async Task<ApiSchemaDiscoveryRecord> Discover(HttpDataProvider api, IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        var uri = await SafeUri(api.Url, api.Id, options.Value,
            api.Authentication != "none" || api.Headers is { Count: > 0 }, ct);
        var token = await GetToken(api, options.Value, secrets, ct);
        using var request = new HttpRequestMessage(new HttpMethod(api.Method), uri);
        if (api.Method == "POST") request.Content = new StringContent(api.Body ?? "", Encoding.UTF8, "application/json");
        using var response = await SendApiRequest(request, api, token, secrets, ct);
        if (!response.IsSuccessStatusCode) throw new PipelineDataException($"API returned HTTP {(int)response.StatusCode}.", api.Id);
        var bytes = await ReadBounded(response.Content, ct);
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
        var format = DetectFormat(api.Format, contentType, bytes);
        var dataPaths = new HashSet<string>(StringComparer.Ordinal);
        List<Dictionary<string, string?>> sample = [];
        if (format == "xml")
        {
            var document = ParseXml(bytes, api.Id);
            CollectXmlPaths(document.Root, "", dataPaths);
            var dataPath = string.IsNullOrWhiteSpace(api.DataPath) ? dataPaths.Order(StringComparer.Ordinal).FirstOrDefault() ?? "" : api.DataPath;
            var data = string.IsNullOrWhiteSpace(dataPath) ? document.Root : SelectXml(document.Root, dataPath);
            var records = XmlRows(data).Take(100).ToArray();
            foreach (var record in records)
            {
                var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
                foreach (var attribute in record.Attributes()) fields["@" + attribute.Name.LocalName] = attribute.Value;
                foreach (var child in record.Elements()) fields[child.Name.LocalName] = child.Value;
                sample.Add(fields);
            }
        }
        else
        {
            JsonNode? document;
            try { document = JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }); }
            catch (JsonException ex) { throw new PipelineDataException("API returned invalid or excessively nested JSON.", api.Id, ex); }
            CollectJsonPaths(document, "", dataPaths);
            var dataPath = string.IsNullOrWhiteSpace(api.DataPath) ? dataPaths.Order(StringComparer.Ordinal).FirstOrDefault() ?? "" : api.DataPath;
            var data = Navigate(document, dataPath);
            var records = FlattenRows(data).Take(100).ToArray();
            foreach (var record in records)
            {
                if (record is JsonObject obj)
                {
                    var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
                    FlattenFields(obj, "", fields);
                    sample.Add(fields);
                }
                else sample.Add(new(StringComparer.Ordinal) { ["value"] = record is null ? null : Scalar(record) });
            }
        }
        var names = sample.SelectMany(row => row.Keys).Distinct(StringComparer.Ordinal);
        var columns = names.Select(name => SchemaDiscovery.Infer(name, sample.Select(row => row.GetValueOrDefault(name)).ToArray())).ToArray();
        if (columns.Length is < 1 or > 200) throw new PipelineDataException("API sample needs 1 to 200 scalar columns.", api.Id);
        return new ApiSchemaDiscoveryRecord(columns, dataPaths.Order(StringComparer.Ordinal).ToArray());
    }

    public async Task Write(HttpDataProvider api, byte[] body, IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        try
        {
            var uri = await SafeUri(api.Url, api.Id, options.Value,
                api.Authentication != "none" || api.Headers is { Count: > 0 }, ct);
            var token = await GetToken(api.Id, api.Authentication, api.OAuthTokenUrl, api.ClientId, api.ClientSecret, api.Scope,
                options.Value, secrets, ct);
            using var request = new HttpRequestMessage(new HttpMethod(api.Method), uri) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Options.Set(ApiRequestContext.OptionKey, new ApiRequestContext(api.Id, api.Authentication, api.Username, api.Password,
                api.Authentication == "oauth2" ? token : api.Token, api.ApiKeyName, api.ApiKey, api.Headers, secrets));
            using var response = await Send(request, api.Id, ct);
            if (!response.IsSuccessStatusCode) throw new PipelineDataException($"API returned HTTP {(int)response.StatusCode}.", api.Id);
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException)
        {
            throw new PipelineDataException("API write request failed. Check destination connectivity and retry later.", api.Id, ex);
        }
    }

    private static void CollectJsonPaths(JsonNode? node, string path, HashSet<string> paths)
    {
        if (node is JsonArray array)
        {
            if (path.Length > 0) paths.Add(path);
            foreach (var item in array) CollectJsonPaths(item, path, paths);
        }
        else if (node is JsonObject obj)
        {
            foreach (var property in obj) CollectJsonPaths(property.Value,
                string.IsNullOrEmpty(path) ? property.Key : $"{path}.{property.Key}", paths);
        }
    }

    private static void CollectXmlPaths(XElement? element, string path, HashSet<string> paths)
    {
        if (element is null) return;
        var children = element.Elements().ToArray();
        foreach (var group in children.GroupBy(child => child.Name.LocalName, StringComparer.Ordinal))
        {
            var childPath = string.IsNullOrEmpty(path) ? group.Key : $"{path}/{group.Key}";
            if (group.Count() > 1 && !string.IsNullOrEmpty(path)) paths.Add(path);
            CollectXmlPaths(group.First(), childPath, paths);
        }
    }

    public async IAsyncEnumerable<Dictionary<string, object?>> Read(HttpDataProvider api, IReadOnlyDictionary<string, string> secrets,
        [EnumeratorCancellation] CancellationToken ct,
        Func<CancellationToken, Task<bool>>? stopRequested = null)
    {
        using var totalTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        totalTimeout.CancelAfter(TimeSpan.FromMinutes(10));
        ct = totalTimeout.Token;
        var uri = await SafeUri(api.Url, api.Id, options.Value,
            api.Authentication != "none" || api.Headers is { Count: > 0 }, ct);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = 0;
        var token = await GetToken(api, options.Value, secrets, ct);

        for (var page = 0; page < MaxPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            if (!visited.Add(uri.AbsoluteUri)) throw new PipelineDataException("HATEOAS pagination cycle detected.", api.Id);
            using var request = new HttpRequestMessage(new HttpMethod(page == 0 ? api.Method : "GET"), uri);
            if (page == 0 && api.Method == "POST") request.Content = new StringContent(api.Body ?? "", Encoding.UTF8, "application/json");
            using var response = await SendApiRequest(request, api, token, secrets, ct);
            if (!response.IsSuccessStatusCode) throw new PipelineDataException($"API returned HTTP {(int)response.StatusCode}.", api.Id);
            var bytes = await ReadBounded(response.Content, ct);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            var format = DetectFormat(api.Format, contentType, bytes);
            Uri? next;
            IEnumerable<Dictionary<string, object?>> records;
            if (format == "xml")
            {
                var document = ParseXml(bytes, api.Id);
                records = XmlRecords(document, api);
                next = api.UseLinkHeader ? ParseLink(response.Headers, uri) : null;
                next ??= string.IsNullOrWhiteSpace(api.NextPath) ? null : XmlNext(document, api.NextPath, uri);
            }
            else
            {
                JsonNode? document;
                try { document = JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }); }
                catch (JsonException ex) { throw new PipelineDataException("API returned invalid or excessively nested JSON.", api.Id, ex); }
                var data = Navigate(document, api.DataPath);
                records = JsonRecords(data, api);
                next = api.UseLinkHeader ? ParseLink(response.Headers, uri) : null;
                next ??= string.IsNullOrWhiteSpace(api.NextPath) ? null : JsonNext(document, api.NextPath, uri);
            }
            foreach (var row in records)
            {
                if (stopRequested is not null && await stopRequested(ct)) yield break;
                if (++rows > MaxRows) throw new PipelineDataException($"API exceeded the {MaxRows} row limit.", api.Id);
                yield return row;
            }
            if (next is null) yield break;
            var candidate = await SafeUri(next.AbsoluteUri, api.Id, options.Value,
                api.Authentication != "none" || api.Headers is { Count: > 0 }, ct);
            if (!SameOrigin(candidate, uri))
                throw new PipelineDataException("Pagination link changed origin; credentials were not forwarded.", api.Id);
            uri = candidate;
        }
        throw new PipelineDataException($"API exceeded the {MaxPages} page limit.", api.Id);
    }

    private Task<string?> GetToken(HttpDataProvider api, PipelineApiOptions options, IReadOnlyDictionary<string, string> secrets,
        CancellationToken ct) =>
        GetToken(api.Id, api.Authentication, api.OAuthTokenUrl, api.ClientId, api.ClientSecret, api.Scope, options, secrets, ct);

    private async Task<string?> GetToken(string blockId, string authentication, string? oauthTokenUrl, string? clientId,
        string? clientSecret, string? configuredScope, PipelineApiOptions options, IReadOnlyDictionary<string, string> secrets,
        CancellationToken ct)
    {
        if (authentication != "oauth2") return null;
        var tokenUrl = await SafeUri(Secret(oauthTokenUrl, secrets, blockId), blockId, options, hasCredentials: true, ct: ct);
        clientId = Secret(clientId, secrets, blockId);
        clientSecret = Secret(clientSecret, secrets, blockId);
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            throw new PipelineDataException("OAuth Client Credentials are missing.", blockId);
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret
        };
        var scope = Secret(configuredScope, secrets, blockId);
        if (!string.IsNullOrWhiteSpace(scope)) form["scope"] = scope;
        using var request = new HttpRequestMessage(HttpMethod.Post, tokenUrl)
        {
            Content = new FormUrlEncodedContent(form)
        };
        using var response = await Send(request, blockId, ct);
        if (!response.IsSuccessStatusCode) throw new PipelineDataException($"OAuth token endpoint returned HTTP {(int)response.StatusCode}.", blockId);
        var bytes = await ReadBounded(response.Content, ct);
        try
        {
            var node = JsonNode.Parse(bytes);
            return node?["access_token"]?.GetValue<string>() is { Length: > 0 } value ? value
                : throw new PipelineDataException("OAuth response has no access_token.", blockId);
        }
        catch (JsonException ex) { throw new PipelineDataException("OAuth token endpoint returned invalid JSON.", blockId, ex); }
    }

    private Task<HttpResponseMessage> SendApiRequest(HttpRequestMessage request, HttpDataProvider api, string? token,
        IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        request.Options.Set(ApiRequestContext.OptionKey, new ApiRequestContext(api.Id,
            api.Authentication, api.Username, api.Password, api.Authentication == "oauth2" ? token : api.Token,
            api.ApiKeyName, api.ApiKey, api.Headers, secrets));
        return Send(request, api.Id, ct);
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request, string blockId, CancellationToken ct)
    {
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (TimeoutRejectedException ex)
        {
            throw new PipelineDataException("API request exceeded its timeout.", blockId, ex);
        }
        catch (BrokenCircuitException ex)
        {
            throw new PipelineDataException("API circuit is open after repeated failures.", blockId, ex);
        }
        catch (RateLimiterRejectedException ex)
        {
            throw new PipelineDataException("API request concurrency limit was reached.", blockId, ex);
        }
    }

    private static async Task<Uri> SafeUri(string? value, string blockId, PipelineApiOptions options,
        bool hasCredentials, CancellationToken ct)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length > 0)
            throw new PipelineDataException("API URL must be a public HTTP or HTTPS destination without embedded credentials.", blockId);
        var isAllowlisted = ApiInputHttpClientRegistration.IsAllowedHost(uri.Host, options);
        if (uri.Scheme == "http")
        {
            if (hasCredentials)
                throw new PipelineDataException("API credentials and custom headers require HTTPS.", blockId);
            if (!isAllowlisted)
                throw new PipelineDataException("HTTP API destinations must be explicitly allowlisted.", blockId);
            return uri;
        }
        if (isAllowlisted) return uri;
        var addresses = IPAddress.TryParse(uri.Host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(uri.DnsSafeHost, ct);
        if (addresses.Length == 0 || addresses.Any(ApiInputHttpClientRegistration.IsPrivate))
            throw new PipelineDataException("API destination resolves to a private or local network address; configure PipelineApi__AllowedHosts to permit it explicitly.", blockId);
        return uri;
    }

    private static async Task<byte[]> ReadBounded(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > MaxResponseBytes) throw new PipelineDataException("API response exceeds 10 MiB.");
        await using var input = await content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            if (output.Length + read > MaxResponseBytes) throw new PipelineDataException("API response exceeds 10 MiB.");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return output.ToArray();
    }

    private static JsonNode? Navigate(JsonNode? node, string path)
    {
        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (node is JsonObject obj) node = obj[part];
            else if (node is JsonArray array && int.TryParse(part, out var index) && index >= 0 && index < array.Count) node = array[index];
            else return null;
        }
        return node;
    }

    private static IEnumerable<Dictionary<string, object?>> JsonRecords(JsonNode? node, HttpDataProvider api)
    {
        var records = FlattenRows(node);
        foreach (var item in records)
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var column in api.Schema)
            {
                var value = item is JsonValue && column.Name == "value" ? item : Navigate(item, column.Name);
                row[column.Name] = RowConversion.Convert(value is null ? null : Scalar(value), column, null, 1, api.Id);
            }
            yield return row;
        }
    }

    private static IEnumerable<JsonNode?> FlattenRows(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            foreach (var child in array)
                foreach (var row in FlattenRows(child)) yield return row;
        }
        else yield return node;
    }

    private static void FlattenFields(JsonObject value, string prefix, Dictionary<string, string?> fields)
    {
        foreach (var property in value)
        {
            var name = string.IsNullOrEmpty(prefix) ? property.Key : $"{prefix}.{property.Key}";
            if (property.Value is JsonObject nested) FlattenFields(nested, name, fields);
            else if (property.Value is JsonValue or null) fields[name] = property.Value is null ? null : Scalar(property.Value);
        }
    }

    private static string Scalar(JsonNode value) => value is JsonValue scalar
        ? scalar.ToJsonString().Trim('"') : value.ToJsonString();

    private static string DetectFormat(string requested, string contentType, byte[] bytes)
    {
        if (requested != "auto") return requested;
        if (contentType.Contains("xml", StringComparison.OrdinalIgnoreCase)) return "xml";
        if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase)) return "json";
        return Encoding.UTF8.GetString(bytes).TrimStart().StartsWith('<') ? "xml" : "json";
    }

    private static XDocument ParseXml(byte[] bytes, string blockId)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxResponseBytes });
            var document = XDocument.Load(reader);
            if (document.Root is not null)
            {
                var elements = new Stack<(XElement Element, int Depth)>();
                elements.Push((document.Root, 1));
                while (elements.TryPop(out var item))
                {
                    if (item.Depth > 64) throw new PipelineDataException("XML response exceeds the 64-level nesting limit.", blockId);
                    foreach (var child in item.Element.Elements()) elements.Push((child, item.Depth + 1));
                }
            }
            return document;
        }
        catch (XmlException ex) { throw new PipelineDataException("API returned invalid or unsafe XML.", blockId, ex); }
    }

    private static IEnumerable<Dictionary<string, object?>> XmlRecords(XDocument document, HttpDataProvider api)
    {
        var element = string.IsNullOrWhiteSpace(api.DataPath) ? document.Root : SelectXml(document.Root, api.DataPath);
        var nodes = XmlRows(element);
        foreach (var item in nodes)
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var column in api.Schema)
            {
                var field = XmlField(item, column.Name) ?? (column.Name == "value" ? item.Value : null);
                row[column.Name] = RowConversion.Convert(field, column, null, 1, api.Id);
            }
            yield return row;
        }
    }

    private static IEnumerable<XElement> XmlRows(XElement? element)
    {
        if (element is null) return [];
        var children = element.Elements().ToArray();
        return children.Length > 0 && children.Select(child => child.Name).Distinct().Count() == 1 ? children : [element];
    }

    private static Uri? JsonNext(JsonNode? root, string path, Uri current)
    {
        var value = Navigate(root, path);
        if (value is null) return null;
        return Uri.TryCreate(current, Scalar(value), out var uri) ? uri : null;
    }
    private static Uri? XmlNext(XDocument root, string path, Uri current)
    {
        var node = SelectXml(root.Root, path);
        return Uri.TryCreate(current, node?.Value, out var uri) ? uri : null;
    }
    private static XElement? SelectXml(XElement? root, string path)
    {
        if (root is null) return null;
        var current = root;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && NameMatches(root, parts[0])) parts = parts[1..];
        foreach (var part in parts)
        {
            var name = part.Contains(':') ? part[(part.IndexOf(':') + 1)..] : part;
            current = current.Elements().FirstOrDefault(element => element.Name.LocalName == name);
            if (current is null) return null;
        }
        return current;
    }
    private static bool NameMatches(XElement element, string name) => element.Name.LocalName == (name.Contains(':') ? name[(name.IndexOf(':') + 1)..] : name);
    private static string? XmlField(XElement item, string path)
    {
        if (path.StartsWith('@')) return item.Attributes().FirstOrDefault(a => a.Name.LocalName == path[1..])?.Value;
        var element = SelectXml(item, path);
        return element?.Value;
    }
    private static Uri? ParseLink(HttpResponseHeaders headers, Uri current)
    {
        if (!headers.TryGetValues("Link", out var values)) return null;
        foreach (var part in values.SelectMany(v => v.Split(',')))
            if (part.Contains("rel=\"next\"", StringComparison.OrdinalIgnoreCase) && part.IndexOf('<') is var start && start >= 0 && part.IndexOf('>') is var end && end > start)
                return new Uri(current, part[(start + 1)..end]);
        return null;
    }

    private static bool SameOrigin(Uri left, Uri right) =>
        left.Scheme.Equals(right.Scheme, StringComparison.OrdinalIgnoreCase) &&
        left.Host.Equals(right.Host, StringComparison.OrdinalIgnoreCase) && left.Port == right.Port;

    private static string? Secret(string? reference, IReadOnlyDictionary<string, string> secrets, string blockId) =>
        PipelineSecretResolver.ResolveExpression(reference, secrets, blockId);
}
