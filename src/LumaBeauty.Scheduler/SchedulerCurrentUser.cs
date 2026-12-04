using LumaBeauty.Application.Common;

namespace LumaBeauty.Scheduler;

/// <summary>
/// Nobody is signed in to a scheduled job. The use cases the shared registration scans for need an <see cref="ICurrentUser"/>
/// to be constructible (the scraper's own never asks who is calling), so this host answers "no one".
/// </summary>
public sealed class SchedulerCurrentUser : ICurrentUser
{
    public string? Id => null;

    public string? Role => null;

    public bool IsAuthenticated => false;

    public bool IsAdmin => false;
}
