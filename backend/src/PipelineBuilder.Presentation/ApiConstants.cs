namespace PipelineBuilder.Presentation;

public static class ApiRoutes
{
    public const string Versioned = "api/v{version:apiVersion}";
    public const string Pipelines = Versioned + "/pipelines";
    public const string Runs = Versioned + "/runs";
    public const string Files = Versioned + "/files";
    public const string Schemas = Versioned + "/schemas";
    public const string ProviderPlugins = Versioned + "/provider-plugins";
    public const string Schedules = Versioned + "/schedules";
    public const string Accounts = Versioned + "/auth/users";
    public const string Authentication = Versioned + "/auth";
    public const string Csrf = Versioned + "/auth/csrf";
    public const string Audit = Versioned + "/audit";
}

public static class AuthorizationPolicies
{
    public const string PipelineRead = "PipelineRead";
    public const string PipelineOperator = "PipelineOperator";
    public const string PipelineAdmin = "PipelineAdmin";
    public const string PasswordReset = "password-reset";
}

public static class AuthenticationSchemes
{
    public const string LocalOrSwaggerBasic = "LocalOrSwaggerBasic";
    public const string SwaggerBasic = "SwaggerBasic";
    public const string Basic = "Basic";
    public const string Bearer = "Bearer";
}
