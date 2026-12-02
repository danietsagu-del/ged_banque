namespace ged_banque.Security;

/// <summary>
/// Rules on an administrator's edit of an account that are not a matter of form validation.
/// </summary>
public static class AccountChangeRules
{
    /// <summary>How long after a change of address an account may not be promoted administrator.</summary>
    public static readonly TimeSpan PromotionDelayAfterEmailChange = TimeSpan.FromHours(24);

    public const string PromotionRefused =
        "Promotion refusée : l'adresse de ce compte change ou a changé il y a moins de 24 heures. Changez d'abord l'adresse, puis promouvez le compte 24 heures plus tard.";

    /// <summary>
    /// A promotion sends a password link to the account's address at once. Allowed in the same edit as a change of address, or
    /// right after one, it would hand an administrator account to whoever controls the new address, without the 24-hour delay
    /// that the other links respect. So a promotion waits until the address has been stable for 24 hours.
    /// </summary>
    public static bool PromotionWaitsForTheAddress(bool promoted, string? oldEmail, string newEmail, DateTime? emailChangedAt, DateTime now) =>
        promoted
        && (!string.Equals(oldEmail, newEmail, StringComparison.OrdinalIgnoreCase)
            || (emailChangedAt is { } changed && changed > now - PromotionDelayAfterEmailChange));
}
