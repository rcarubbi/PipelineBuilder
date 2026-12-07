using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.Application.Interfaces;

public interface IAuditLogRepository
{
    Task Record(AuditEventInput entry, CancellationToken ct);
    Task<AuditEventRecord[]> GetRecent(int count, CancellationToken ct);
}
