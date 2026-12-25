using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Security;

namespace Scada.Server.Traceability.Policies;

public static class TraceabilityAccessPolicy
{
    public static bool CanConfigure(AccessContext access, TraceabilityJob job) =>
        access.CanTag(Permission.Configure, job.TriggerTagId);

    public static bool CanScan(AccessContext access, TraceabilityJob job) =>
        access.CanTag(Permission.Control, job.TriggerTagId);
}
