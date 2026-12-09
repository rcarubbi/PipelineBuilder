using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Audit;

public sealed record RecordAuditEventInput(AuditEventInput Event) : IInput;
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "S2094:Classes should not be empty",
    Justification = "The use-case contract requires a distinct success result with no payload.")]
public sealed record RecordAuditEventOutput;

public sealed class RecordAuditEventCommand(IAuditLogRepository auditLog)
    : IUseCase<RecordAuditEventInput, RecordAuditEventOutput>
{
    public async Task<ErrorOr<RecordAuditEventOutput>> Handle(RecordAuditEventInput input, CancellationToken ct)
    {
        await auditLog.Record(input.Event, ct);
        return new RecordAuditEventOutput();
    }
}
