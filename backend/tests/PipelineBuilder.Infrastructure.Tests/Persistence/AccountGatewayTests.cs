using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Infrastructure;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;
using Testcontainers.PostgreSql;
using System.Security.Claims;

namespace PipelineBuilder.Infrastructure.Tests.Persistence;

[TestClass]
[TestCategory("Docker")]
public sealed class AccountGatewayTests
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    [TestMethod]
    public async Task CreateInitialAdmin_WhenCalledConcurrently_ThenCreatesOnlyOneAdministrator()
    {
        await _postgres.StartAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.AddInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Pipelines"] = _postgres.GetConnectionString(),
            ["Cors:AllowedOrigins:0"] = "https://designer.example.test"
        }).Build(), new TestEnvironment());
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PipelineDbContext>().Initialize(CancellationToken.None);

        async Task<ErrorOr<PipelineBuilder.Application.Contracts.AccountRecord>> Create(string email)
        {
            await using var scope = provider.CreateAsyncScope();
            var accounts = scope.ServiceProvider.GetRequiredService<IAccountGateway>();
            return await accounts.CreateInitialAdmin(email, "Correct-Horse-123!", CancellationToken.None);
        }

        var results = await Task.WhenAll(
            Create("admin-one@example.test"),
            Create("admin-two@example.test"));

        results.Count(result => !result.IsError).ShouldBe(1);
        results.Single(result => !result.IsError).Value.Roles.ShouldContain(PipelineRoles.Admin);
        results.Single(result => !result.IsError).Value.EmailConfirmed.ShouldBeTrue();
        results.Single(result => result.IsError).Errors.ShouldContain(error => error.Code == "Account.InitialAdminExists");
        await using (var scope = provider.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IAccountGateway>().GetUsers(CancellationToken.None)).Length.ShouldBe(1);
    }

    [TestMethod]
    public async Task ChangePassword_WhenCurrentPasswordOrNewPasswordIsInvalid_ThenKeepsOldPassword()
    {
        await _postgres.StartAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddHttpContextAccessor();
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.AddInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Pipelines"] = _postgres.GetConnectionString(),
            ["Cors:AllowedOrigins:0"] = "https://designer.example.test"
        }).Build(), new TestEnvironment());
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PipelineDbContext>().Initialize(CancellationToken.None);

        string userId;
        await using (var scope = provider.CreateAsyncScope())
        {
            var created = await scope.ServiceProvider.GetRequiredService<IAccountGateway>()
                .CreateInitialAdmin("admin@example.test", "Correct-Horse-123!", CancellationToken.None);
            userId = created.Value.Id.ToString();
        }

        var http = new DefaultHttpContext { RequestServices = provider };
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId)], IdentityConstants.ApplicationScheme));
        provider.GetRequiredService<IHttpContextAccessor>().HttpContext = http;
        await using (var scope = provider.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<IAccountGateway>();
            (await accounts.AuthenticateBasic("admin@example.test", "Wrong-Password-123!", CancellationToken.None)).ShouldBeNull();
            var wrongCurrent = await accounts.ChangePassword(userId, "Wrong-Password-123!", "New-Correct-456!", CancellationToken.None);
            wrongCurrent.IsError.ShouldBeTrue();

            var weakNew = await accounts.ChangePassword(userId, "Correct-Horse-123!", "short", CancellationToken.None);
            weakNew.IsError.ShouldBeTrue();

            var changed = await accounts.ChangePassword(userId, "Correct-Horse-123!", "New-Correct-456!", CancellationToken.None);
            changed.IsError.ShouldBeFalse();
            var user = await scope.ServiceProvider.GetRequiredService<UserManager<PipelineUser>>().FindByIdAsync(userId);
            (await scope.ServiceProvider.GetRequiredService<UserManager<PipelineUser>>().CheckPasswordAsync(user!, "New-Correct-456!")).ShouldBeTrue();
            (await scope.ServiceProvider.GetRequiredService<UserManager<PipelineUser>>().CheckPasswordAsync(user!, "Correct-Horse-123!")).ShouldBeFalse();
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<PipelineUser>>();
            var token = await manager.GeneratePasswordResetTokenAsync(user!);
            var reset = await accounts.ResetPassword("admin@example.test", token, "Reset-Correct-789!", CancellationToken.None);
            reset.IsError.ShouldBeFalse();
            (await accounts.ResetPassword("admin@example.test", token, "Again-Correct-012!", CancellationToken.None)).IsError.ShouldBeTrue();
            (await manager.CheckPasswordAsync(user!, "Reset-Correct-789!")).ShouldBeTrue();
        }
    }

    [TestMethod]
    public async Task DeleteUser_WhenDeletingSelfOrLastAdministrator_ThenKeepsAccount()
    {
        await _postgres.StartAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.AddInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Pipelines"] = _postgres.GetConnectionString(),
            ["Cors:AllowedOrigins:0"] = "https://designer.example.test"
        }).Build(), new TestEnvironment());
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PipelineDbContext>().Initialize(CancellationToken.None);

        await using (var scope = provider.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<IAccountGateway>();
            var admin = (await accounts.CreateInitialAdmin("admin@example.test", "Correct-Horse-123!", CancellationToken.None)).Value;

            var selfDelete = await accounts.DeleteUser(admin.Id, admin.Id, CancellationToken.None);
            selfDelete.IsError.ShouldBeTrue();
            selfDelete.FirstError.Code.ShouldBe("Account.DeleteSelf");

            var lastAdminDelete = await accounts.DeleteUser(admin.Id, Guid.NewGuid(), CancellationToken.None);
            lastAdminDelete.IsError.ShouldBeTrue();
            lastAdminDelete.FirstError.Code.ShouldBe("Account.LastAdministrator");

            (await accounts.GetUsers(CancellationToken.None)).ShouldContain(user => user.Id == admin.Id);
        }
    }

    [TestMethod]
    public async Task DeleteUser_WhenAdministratorsDeleteEachOtherConcurrently_ThenKeepsOneAdministrator()
    {
        await _postgres.StartAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.AddInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Pipelines"] = _postgres.GetConnectionString(),
            ["Cors:AllowedOrigins:0"] = "https://designer.example.test",
            ["Email:FrontendUrl"] = "https://designer.example.test"
        }).Build(), new TestEnvironment());
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PipelineDbContext>().Initialize(CancellationToken.None);

        AccountRecord first;
        AccountRecord second;
        await using (var scope = provider.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<IAccountGateway>();
            first = (await accounts.CreateInitialAdmin("admin-one@example.test", "Correct-Horse-123!", CancellationToken.None)).Value;
            second = (await accounts.CreateUser("admin-two@example.test", "Correct-Horse-456!", PipelineRoles.Admin,
                CancellationToken.None)).Value;
        }

        async Task<ErrorOr<bool>> Delete(Guid id)
        {
            await using var scope = provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IAccountGateway>()
                .DeleteUser(id, Guid.NewGuid(), CancellationToken.None);
        }

        var results = await Task.WhenAll(Delete(first.Id), Delete(second.Id));

        results.Count(result => !result.IsError).ShouldBe(1);
        results.Single(result => result.IsError).FirstError.Code.ShouldBe("Account.LastAdministrator");
        await using var verificationScope = provider.CreateAsyncScope();
        var users = await verificationScope.ServiceProvider.GetRequiredService<IAccountGateway>().GetUsers(CancellationToken.None);
        users.Count(user => user.Roles.Contains(PipelineRoles.Admin, StringComparer.Ordinal)).ShouldBe(1);
    }

    [TestMethod]
    public async Task DeleteUser_WhenDeletingAnotherAccount_ThenDeletesItAndReportsMissingIds()
    {
        await _postgres.StartAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.AddInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Pipelines"] = _postgres.GetConnectionString(),
            ["Cors:AllowedOrigins:0"] = "https://designer.example.test",
            ["Email:FrontendUrl"] = "https://designer.example.test"
        }).Build(), new TestEnvironment());
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PipelineDbContext>().Initialize(CancellationToken.None);

        await using (var scope = provider.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<IAccountGateway>();
            var admin = (await accounts.CreateInitialAdmin("admin@example.test", "Correct-Horse-123!", CancellationToken.None)).Value;
            var member = (await accounts.CreateUser("member@example.test", "Correct-Horse-123!", PipelineRoles.Operator, CancellationToken.None)).Value;

            (await accounts.DeleteUser(member.Id, admin.Id, CancellationToken.None)).Value.ShouldBeTrue();
            (await accounts.GetUsers(CancellationToken.None)).ShouldNotContain(user => user.Id == member.Id);

            var missing = await accounts.DeleteUser(Guid.NewGuid(), admin.Id, CancellationToken.None);
            missing.IsError.ShouldBeTrue();
            missing.FirstError.Code.ShouldBe("Account.NotFound");
        }
    }

    [TestMethod]
    public async Task CreateUser_WhenEmailIsUnconfirmed_ThenBlocksSignInUntilActivation()
    {
        await _postgres.StartAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddHttpContextAccessor();
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.AddInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Pipelines"] = _postgres.GetConnectionString(),
            ["Cors:AllowedOrigins:0"] = "https://designer.example.test",
            ["Email:FrontendUrl"] = "https://designer.example.test",
            ["Email:SmtpHost"] = "127.0.0.1",
            ["Email:SmtpPort"] = "1"
        }).Build(), new TestEnvironment());
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PipelineDbContext>().Initialize(CancellationToken.None);

        await using (var scope = provider.CreateAsyncScope())
        {
            var gateway = scope.ServiceProvider.GetRequiredService<IAccountGateway>();
            var account = (await gateway.CreateUser("operator@example.test", "Operator-Password-123!", PipelineRoles.Operator, CancellationToken.None)).Value;
            account.EmailConfirmed.ShouldBeFalse();
            account.ActivationEmailQueued.ShouldBe(true);
            (await gateway.AuthenticateBasic("operator@example.test", "Operator-Password-123!", CancellationToken.None)).ShouldBeNull();

            var manager = scope.ServiceProvider.GetRequiredService<UserManager<PipelineUser>>();
            var user = await manager.FindByEmailAsync("operator@example.test");
            var outbox = scope.ServiceProvider.GetRequiredService<PipelineDbContext>().EmailOutbox;
            var activationEmail = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                outbox, item => item.To == "operator@example.test" && item.Subject.Contains("Activate"));
            activationEmail.Body.ShouldContain("https://designer.example.test/activate?email=operator%40example.test&token=");
            var token = await manager.GenerateEmailConfirmationTokenAsync(user!);
            (await gateway.ConfirmEmail("operator@example.test", token, CancellationToken.None)).IsError.ShouldBeFalse();
            (await gateway.AuthenticateBasic("operator@example.test", "Operator-Password-123!", CancellationToken.None)).ShouldNotBeNull();
            (await gateway.GetUsers(CancellationToken.None)).Single(item => item.Id == account.Id).EmailConfirmed.ShouldBeTrue();
        }
    }

    [TestCleanup]
    public async Task Cleanup() => await _postgres.DisposeAsync();

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "PipelineBuilder";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
