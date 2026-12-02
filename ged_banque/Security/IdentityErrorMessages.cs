using Microsoft.AspNetCore.Identity;

namespace ged_banque.Security;

/// <summary>French messages for the Identity errors a user can meet when choosing a password (the built-in ones are English).</summary>
public static class IdentityErrorMessages
{
    public static string ToFrench(IdentityError error) => error.Code switch
    {
        "PasswordMismatch" => "Le mot de passe actuel est incorrect.",
        "PasswordTooShort" => "Le mot de passe est trop court (8 caractères minimum).",
        "PasswordRequiresNonAlphanumeric" => "Le mot de passe doit contenir au moins un caractère spécial.",
        "PasswordRequiresDigit" => "Le mot de passe doit contenir au moins un chiffre.",
        "PasswordRequiresUpper" => "Le mot de passe doit contenir au moins une majuscule.",
        "PasswordRequiresLower" => "Le mot de passe doit contenir au moins une minuscule.",
        "PasswordRequiresUniqueChars" => "Le mot de passe doit contenir davantage de caractères différents.",
        LeakedPasswordValidator.ErrorCode => error.Description, // already French
        InitialPasswordValidator.ErrorCode => error.Description, // already French
        _ => "Le mot de passe n'a pas pu être enregistré."
    };
}
