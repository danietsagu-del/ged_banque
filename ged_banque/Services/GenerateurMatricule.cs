using System.Data;
using ged_banque.Data;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services
{
    public class GenerateurMatricule : IGenerateurMatricule
    {
        private const string Prefixe = "EMP-";

        private readonly ApplicationDbContext _context;

        public GenerateurMatricule(ApplicationDbContext context)
        {
            _context = context;
        }

        public Task<string> GenererAsync(CancellationToken cancellationToken = default) =>
            // Joins the transaction already open on the context (the emergency command recreates an Employe inside
            // its own locked transaction); opens and commits one when used alone.
            AmbientTransaction.RunAsync(_context, async () =>
            {
                //  deux créations de compte simultanées ne peuvent pas se voir attribuer le même matricule.
                await SqlAppLock.AcquireAsync(_context, "matricule-number", cancellationToken: cancellationToken);

                // The highest EMP- number, computed by the database (not by reading every matricule into memory). A value that is not a
                // number, or too large for a bigint, counts for nothing; bigint keeps "EMP-2147483647" + 1 from overflowing.
                long dernierNumero = await _context.Database
                    .SqlQuery<long?>($"SELECT MAX(TRY_CAST(SUBSTRING([Matricule], {Prefixe.Length + 1}, 50) AS bigint)) AS [Value] FROM [Employes] WHERE [Matricule] LIKE {Prefixe + "%"}")
                    .SingleAsync(cancellationToken) ?? 0;

                string matricule;
                do
                {
                    dernierNumero++;
                    matricule = $"{Prefixe}{dernierNumero:D4}";
                }
                while (await _context.Employes.AnyAsync(e => e.Matricule == matricule, cancellationToken));

                return matricule;
            }, IsolationLevel.ReadCommitted, cancellationToken);
    }
}
