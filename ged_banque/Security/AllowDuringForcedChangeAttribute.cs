namespace ged_banque.Security;

/// <summary>
/// Marks an action that stays reachable while the signed-in user must change their password
/// (sign-in, sign-out, the password pages, the error pages). Every other page redirects to the change page.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
public sealed class AllowDuringForcedChangeAttribute : Attribute;
