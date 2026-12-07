using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using Shouldly;

namespace PipelineBuilder.Application.Tests.UseCases.Runs;

[TestClass]
public sealed class UpdatePipelineWorkerSettingsCommandTests
{
    [TestMethod]
    public async Task Handle_WhenPersistenceFails_ThenDoesNotChangeLiveCapacity()
    {
        var settings = new Mock<IPipelineWorkerSettings>();
        var persistence = new Mock<IWorkerSettingsPersistence>();
        persistence.Setup(store => store.Save(4, 5, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Write failed."));
        var command = new UpdatePipelineWorkerSettingsCommand(settings.Object, persistence.Object);

        await Should.ThrowAsync<InvalidOperationException>(() => command.Handle(new(4, 5), CancellationToken.None));

        settings.Verify(current => current.Update(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        ((object)new UpdatePipelineWorkerSettingsInput(4, 5) is ITransactionalInput).ShouldBeFalse();
    }
}
