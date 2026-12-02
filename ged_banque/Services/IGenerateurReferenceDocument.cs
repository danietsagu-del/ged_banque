namespace ged_banque.Services
{
    public interface IGenerateurReferenceDocument
    {
        // Attribue le prochain numéro du type et renvoie une référence unique (ex. NSE-0001).
        Task<string> GenererAsync(Guid typeDocumentId, CancellationToken cancellationToken = default);
    }
}
