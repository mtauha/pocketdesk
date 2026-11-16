using System.Reflection;
using Connector.Core.Hosting;
using Connector.Core.Locking;
using Connector.Core.Power;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Connector.Core.Status;

public sealed record StatusDto(bool Locked, bool RemotePaused, bool KeepDisplayOn, string AgentVersion);

public static class StatusEndpoints
{
    public static readonly string AgentVersion =
        typeof(StatusEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    public static RouteGroupBuilder MapStatus(this RouteGroupBuilder api)
    {
        api.MapGet("/status", (LockMonitor locks, RemoteAccessState remote, DisplayKeepAwake keepAwake) =>
            new StatusDto(locks.IsLocked, remote.IsPaused, keepAwake.IsActive, AgentVersion));
        return api;
    }
}
