using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Audit;

public sealed record RecordAuditEventInput(AuditEventInput Event) : IInput;
public sealed record RecordAuditEventOutput(bool Recorded);

public sealed class RecordAuditEventCommand(IAuditLogRepository auditLog)
    : IUseCase<RecordAuditEventInput, RecordAuditEventOutput>
{
    public async Task<ErrorOr<RecordAuditEventOutput>> Handle(RecordAuditEventInput input, CancellationToken ct)
    {
        await auditLog.Record(input.Event, ct);
        return new RecordAuditEventOutput(true);
    }
}
