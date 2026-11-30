namespace SkyRoof.Remote.Ipc;

public static class PassScheduleSelection
{
    public static ScheduledPass? Choose(PassSchedulePlan plan, long utcMs, string activeId)
    {
        var visible = plan.Passes.Where(p => p.StartUtcMs <= utcMs && utcMs < p.EndUtcMs);
        if (plan.FinishCurrent && visible.FirstOrDefault(p => p.Id == activeId) is { } active)
            return active;
        return visible.OrderByDescending(p => p.Priority).ThenBy(p => p.StartUtcMs)
            .ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
    }
}
