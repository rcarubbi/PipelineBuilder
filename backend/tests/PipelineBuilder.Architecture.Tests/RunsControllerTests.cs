using System.Security.Claims;
using ErrorOr;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Presentation.Controllers;
using PipelineBuilder.Presentation.Models;
using Shouldly;

namespace PipelineBuilder.Architecture.Tests;

[TestClass]
public sealed class RunsControllerTests
{
    [TestMethod]
    public async Task Start_WhenAuthenticatedUserStartsRun_ThenPassesEmailAsTriggeredBy()
    {
        var start = new CapturingStartUseCase();
        var controller = new RunsController(start, new UnusedUseCase<GetRunInput, GetRunOutput>(),
            new UnusedUseCase<CancelRunInput, CancelRunOutput>(), new UnusedUseCase<GetRunHistoryInput, GetRunHistoryOutput>(),
            new UnusedUseCase<RetryRunInput, RetryRunOutput>(), new UnusedUseCase<StopRunInput, StopRunOutput>(),
            new UnusedUseCase<GetPipelineWorkerSettingsInput, PipelineWorkerSettingsOutput>(),
            new UnusedUseCase<UpdatePipelineWorkerSettingsInput, PipelineWorkerSettingsOutput>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.Email, "operator@example.test")], "test"))
                }
            }
        };

        await controller.Start(new StartRunRequest(Guid.NewGuid(), 1, "production"), CancellationToken.None);

        start.Input.ShouldNotBeNull();
        start.Input.TriggeredBy.ShouldBe("operator@example.test");
    }

    private sealed class CapturingStartUseCase : IUseCase<StartRunInput, StartRunOutput>
    {
        public StartRunInput? Input { get; private set; }

        public Task<ErrorOr<StartRunOutput>> Handle(StartRunInput input, CancellationToken ct)
        {
            Input = input;
            var run = new RunRecord(Guid.NewGuid(), input.PipelineId, input.Revision, input.Environment, "Queued",
                DateTimeOffset.UtcNow, null, null, 0, 0, null, null, TriggeredBy: input.TriggeredBy);
            return Task.FromResult<ErrorOr<StartRunOutput>>(new StartRunOutput(run));
        }
    }

    private sealed class UnusedUseCase<TInput, TOutput> : IUseCase<TInput, TOutput> where TInput : IInput
    {
        public Task<ErrorOr<TOutput>> Handle(TInput input, CancellationToken ct) =>
            throw new InvalidOperationException("This use case is not called by this test.");
    }
}
