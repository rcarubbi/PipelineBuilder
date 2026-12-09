namespace PipelineBuilder.Domain.Pipelines;

public static class ProviderSettings
{
    public const string HttpGet = "GET";
    public const string HttpPost = "POST";
    public const string HttpPut = "PUT";
    public const string HttpPatch = "PATCH";
    public const string HttpScheme = "http";
    public const string HttpsScheme = "https";
    public const string HttpFormatAuto = "auto";
    public const string HttpFormatJson = "json";
    public const string HttpFormatXml = "xml";
    public const string AuthenticationNone = "none";
    public const string AuthenticationBasic = "basic";
    public const string AuthenticationBearer = "bearer";
    public const string AuthenticationApiKey = "apiKey";
    public const string AuthenticationOAuth2 = "oauth2";

    public const string SslDisable = "Disable";
    public const string SslPrefer = "Prefer";
    public const string SslRequire = "Require";
    public const string SslVerifyCA = "VerifyCA";
    public const string SslVerifyFull = "VerifyFull";

    public const string SqlWriteInsert = "Insert";
    public const string SqlWriteUpsert = "Upsert";
    public const string SqlDestinationDirect = "Direct";
    public const string SqlDestinationStaging = "Staging";
    public const string SqlDefaultSchema = "public";
    public const string SqlServerDefaultSchema = "dbo";
    public const string MongoWriteInsert = "Insert";
    public const string MongoWriteUpsert = "Upsert";

    public const string MessageAcknowledgmentAfterDownstreamCommit = "AfterDownstreamCommit";
    public const string MessageAcknowledgmentOnReceipt = "OnReceipt";
    public const string MessageInvalidFail = "Fail";
    public const string MessageInvalidWarnAndSkip = "WarnAndSkip";
}

public static class HttpHeaderNames
{
    public const string Authorization = "Authorization";
    public const string ApiKey = "api-key";
}

public static class PipelineValues
{
    public const string InvalidRowFail = "Fail";
    public const string InvalidRowSkip = "Skip";
    public const string AggregateWholeRun = "wholeRun";
    public const string AggregateRunning = "running";
    public const string AggregateCount = "Count";
    public const string AggregateSum = "Sum";
    public const string AggregateMin = "Min";
    public const string AggregateMax = "Max";
    public const string LookupFail = "Fail";
    public const string LookupKeep = "Keep";
    public const string LookupSkip = "Skip";
    public const string JoinInner = "Inner";
    public const string JoinLeft = "Left";
    public const string ManagedFilePrefix = "managed:";
    public const string SecretReferencePrefix = "${secret.";
}
