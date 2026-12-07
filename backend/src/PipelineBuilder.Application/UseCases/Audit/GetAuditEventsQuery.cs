using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Audit;

public sealed record GetAuditEventsInput(int Count) : IInput;
public sealed record GetAuditEventsOutput(AuditEventRecord[] Events);

public sealed class GetAuditEventsQuery(IAuditLogRepository auditLog) : IUseCase<GetAuditEventsInput, GetAuditEventsOutput>
{
    public async Task<ErrorOr<GetAuditEventsOutput>> Handle(GetAuditEventsInput input, CancellationToken ct) =>
        new GetAuditEventsOutput(await auditLog.GetRecent(input.Count, ct));
}
