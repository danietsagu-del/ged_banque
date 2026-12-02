using System.Data;
using ged_banque.Data;
using ged_banque.Models;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services
{
    public class GenerateurReferenceDocument : IGenerateurReferenceDocument
    {
        private readonly ApplicationDbContext _context;

        public GenerateurReferenceDocument(ApplicationDbContext context)
        {
            _context = context;
        }

        // Used alone it commits; called inside the transaction of a document creation it JOINS it (AmbientTransaction): a
        // failed creation then rolls the counter back too, so a rollback never leaves a hole in the numbers.
        public Task<string> GenererAsync(Guid typeDocumentId, CancellationToken cancellationToken = default) =>
            AmbientTransaction.RunAsync(_context, async () =>
            {
                // One application lock per type: two simultaneous creations cannot take the same number, and readers of
                // the table are never blocked.
                await SqlAppLock.AcquireAsync(_context, $"document-reference:{typeDocumentId:N}", cancellationToken: cancellationToken);

                var type = await ChargerTypeVerrouilleAsync(typeDocumentId, cancellationToken);
                if (type == null)
                    throw new InvalidOperationException("Type de document introuvable.");

                string code = (type.CodeReference ?? string.Empty).Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(code))
                {
                    throw new InvalidOperationException(
                        "Ce type de document n'a pas de code de référence. Configurez-le dans Types de documents.");
                }

                type.CodeReference = code;

                string reference;
                do
                {
                    type.DernierNumero++;
                    reference = $"{code}-{type.DernierNumero:D4}";
                }
                while (await _context.Documents.AnyAsync(d => d.Reference == reference, cancellationToken));

                await _context.SaveChangesAsync(cancellationToken);
                return reference;
            }, IsolationLevel.ReadCommitted, cancellationToken);

        private async Task<TypeDocument?> ChargerTypeVerrouilleAsync(Guid typeDocumentId, CancellationToken cancellationToken)
        {
            var dejaSuivi = _context.TypesDocument.Local.FirstOrDefault(t => t.Id == typeDocumentId);
            if (dejaSuivi != null)
            {
                await _context.Entry(dejaSuivi).ReloadAsync(cancellationToken);
                return dejaSuivi;
            }

            return await _context.TypesDocument.FirstOrDefaultAsync(t => t.Id == typeDocumentId, cancellationToken);
        }
    }
}
