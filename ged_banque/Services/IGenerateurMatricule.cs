namespace ged_banque.Services
{
    public interface IGenerateurMatricule
    {
        // Génère le matricule unique au format EMP-0001, EMP-0002, ...
        Task<string> GenererAsync(CancellationToken cancellationToken = default);
    }
}
