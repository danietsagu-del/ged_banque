namespace ged_banque.Security;

/// <summary>Repeated lockouts of the same account last longer each time (15 min, 30 min, 1 h ... never more than 24 h).</summary>
public static class LockoutPolicy
{
    public static readonly TimeSpan Base = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan Maximum = TimeSpan.FromHours(24);

    /// <param name="previousLockouts">Lockouts since the last successful sign-in (0 for the first one).</param>
    public static TimeSpan Duration(int previousLockouts)
    {
        var doubled = Base * Math.Pow(2, Math.Clamp(previousLockouts, 0, 10));
        return doubled > Maximum ? Maximum : doubled;
    }
}
