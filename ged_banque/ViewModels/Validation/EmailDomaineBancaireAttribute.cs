using System.ComponentModel.DataAnnotations;
using ged_banque.Options;
using Microsoft.Extensions.Options;

namespace ged_banque.ViewModels.Validation
{
    // The address must belong to one of the bank's domains (Account:AllowedEmailDomains). An empty list means
    // "no restriction": the start-up check makes at least one domain mandatory outside Development.
    public class EmailDomaineBancaireAttribute : ValidationAttribute
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            // [Required] and [EmailAddress] handle empty or malformed values: this attribute only judges the domain.
            if (value is not string email || string.IsNullOrWhiteSpace(email))
                return ValidationResult.Success;

            var domains = (validationContext.GetService(typeof(IOptions<AccountOptions>)) as IOptions<AccountOptions>)?.Value.AllowedEmailDomains ?? [];
            if (domains.Length == 0)
                return ValidationResult.Success;

            int at = email.LastIndexOf('@');
            string domain = at < 0 ? string.Empty : email[(at + 1)..].Trim();
            return domains.Any(d => string.Equals(d.TrimStart('@'), domain, StringComparison.OrdinalIgnoreCase))
                ? ValidationResult.Success
                : new ValidationResult("L'adresse email doit appartenir à un domaine autorisé de la banque.");
        }
    }
}
