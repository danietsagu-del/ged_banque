namespace ged_banque.Security;

/// <summary>
/// Credentials that were exposed in the past (the first administrator password was committed to the repository).
/// They are known ONLY so that they can be refused everywhere and removed from any account that still holds them.
/// This file is the single place where the value may appear: <c>scripts/check-secrets.sh</c> fails the build anywhere else.
/// </summary>
public static class LeakedCredentials
{
    public const string AdminPassword = "Admin@2026!";
}
