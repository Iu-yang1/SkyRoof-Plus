namespace SkyRoof.Remote.Ipc;

public static class PassScheduleSelection
{
    public static ScheduledPass? Choose(PassSchedulePlan plan, long utcMs, string activeId,
        Func<ScheduledPass, double>? elevation = null)
    {
        var visible = plan.Passes.Where(p => p.StartUtcMs <= utcMs && utcMs < p.EndUtcMs).ToArray();
        var active = visible.FirstOrDefault(p => p.Id == activeId);
        if (plan.HighestElevation)
        {
            ArgumentNullException.ThrowIfNull(elevation);
            return ChooseHighest(visible, elevation, active,
                plan.HasElevationHysteresisDegrees ? plan.ElevationHysteresisDegrees : 2);
        }
        if (plan.FinishCurrent && active is not null) return active;
        return visible.OrderByDescending(p => p.Priority).ThenBy(p => p.StartUtcMs)
            .ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
    }

    public static T? ChooseHighest<T>(IEnumerable<T> visible, Func<T, double> elevation,
        T? active, double hysteresis) where T : class
    {
        if (!double.IsFinite(hysteresis) || hysteresis < 0)
            throw new ArgumentOutOfRangeException(nameof(hysteresis));
        var ranked = visible.Select(p => (Pass: p, Elevation: elevation(p)))
            .Where(p => double.IsFinite(p.Elevation)).OrderByDescending(p => p.Elevation).ToArray();
        if (ranked.Length == 0) return null;
        var best = ranked[0];
        var current = ranked.FirstOrDefault(p => ReferenceEquals(p.Pass, active));
        return current.Pass is not null && best.Elevation - current.Elevation <= hysteresis
            ? current.Pass : best.Pass;
    }
}
