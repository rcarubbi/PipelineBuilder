using Microsoft.AspNetCore.Identity;

namespace PipelineBuilder.Infrastructure.Persistence;

public sealed class PipelineUser : IdentityUser<Guid>
{
}
