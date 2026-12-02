using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Options;
using ged_banque.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ged_banque.Data
{
    public static class DbInitializer
    {
        private const string SeedAdminMatricule = "ADM-0001";

        /// <summary>
        /// Brings the database up to date and seeds the reference data.
        /// Returns false when migrations are pending and may not be applied here
        /// (<see cref="DatabaseOptions.ApplyMigrationsOnStartup"/> is false): neither the seed nor any check ran,
        /// and the caller must not serve pages.
        /// </summary>
        public static async Task<bool> InitialiserAsync(IServiceProvider services)
        {
            var context = services.GetRequiredService<ApplicationDbContext>();
            var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("ged_banque.DbInitializer");
            var databaseOptions = services.GetRequiredService<IOptions<DatabaseOptions>>().Value;

            // Pending migrations are checked first, outside any transaction.
            var pending = (await context.Database.GetPendingMigrationsAsync()).ToList();
            if (pending.Count > 0)
            {
                if (!databaseOptions.ApplyMigrationsOnStartup)
                {
                    logger.LogCritical(
                        "{Count} pending migration(s) and Database:ApplyMigrationsOnStartup=false: the seed and the startup checks are skipped and the site answers 503 until the deployment bundle has been applied. Pending: {Migrations}",
                        pending.Count, string.Join(", ", pending));
                    return false;
                }

                await context.Database.MigrateAsync();
            }

            var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
            var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();

            //  Créer les 3 rôles s'ils n'existent pas encore
            foreach (var role in RoleNames.Toutes)
            {
                if (!await roleManager.RoleExistsAsync(role))
                    await roleManager.CreateAsync(new IdentityRole(role));
            }

            // Reference data is only seeded into EMPTY tables: whatever an administrator deleted or renamed
            // afterwards must never come back at the next start.
            var seedOptions = services.GetRequiredService<IOptions<SeedOptions>>().Value;

            // Example reference data: ONLY when Seed:ReferenceData is true (Development, tests). In production the administrator creates the
            // directions, the categories and the document types himself: nothing is ever seeded behind his back, and what he deletes
            // never comes back.
            if (seedOptions.ReferenceData && !await context.Directions.AnyAsync())
            {
                var directionsASemer = new (string Nom, string Code)[]
                {
                    ("Direction Juridique", "JUR"),
                    ("Direction du Capital Humain", "DCH"),
                    ("Direction Administrateur Générale", "ADG"),
                    ("Centre d'Écoute", "CE"),
                    ("Direction des Audits", "AUD"),
                    ("Direction des Opérations", "OPS"),
                    ("Direction de la Comptabilité", "COMPTA"),
                    ("Direction du Crédit", "CRED"),
                    ("Direction de la Conformité", "CONF"),
                    ("Direction Marketing", "MKT"),
                    ("Direction des systèmes d'information", "DOSI"),
                    ("Direction Générale Adjoint", "DGA"),
                };

                foreach (var (nom, code) in directionsASemer)
                    context.Directions.Add(new Direction { Nom = nom, Code = code });
                await context.SaveChangesAsync();
            }

            // Document types are seeded by CodeReference and never modified when they already exist.
            if (seedOptions.ReferenceData)
            {
                await SemerTypesAsync(context);

                if (!await context.Categories.AnyAsync())
                    await SemerCategoriesParTypeAsync(context);
            }

            await AlignerCompteursReferenceAsync(context);

            await SemerAdministrateurAsync(context, userManager, logger,
                services.GetRequiredService<IOptions<SeedOptions>>().Value, services.GetRequiredService<IHostEnvironment>());

            // A password that was leaked in the past is removed from every administrator at each start.
            await services.GetRequiredService<ILeakedPasswordScanner>().NeutralizeAdministratorsAsync();

            return true;
        }

        private static async Task SemerTypesAsync(ApplicationDbContext context)
        {
            var typesASemer = new (string Nom, string Description, string CodeReference, string Slug,
                string LibellePluriel, string LibelleCreation, string Icone)[]
            {
                (NomsTypeDocument.NoteDeService, "Note interne officielle diffusée aux agents.", "NSE",
                    "notes-de-service", "Notes de service", "Nouvelle note de service", "bi-journal-text"),
                (NomsTypeDocument.Procedure, "Procédure opérationnelle ou réglementaire de la banque.", "PRO",
                    "procedures", "Procédures", "Nouvelle procédure", "bi-clipboard-check"),
            };

            foreach (var (nom, description, code, slug, pluriel, creation, icone) in typesASemer)
            {
                // Present already: left untouched. A type an administrator renamed or re-coded still counts as present when its name
                // or its slug is the seeded one: re-creating it would break the unique indexes on Nom and Slug and keep the site "not ready".
                bool existe = await context.TypesDocument.AnyAsync(seeded => seeded.CodeReference == code || seeded.Nom == nom || seeded.Slug == slug);
                if (existe)
                    continue;

                context.TypesDocument.Add(new TypeDocument
                {
                    Nom = nom,
                    Description = description,
                    CodeReference = code,
                    EstEspaceDedie = true,
                    // The two seeded types (notes de service, procédures) are managed by human resources; a database created
                    // after the migration AddManagedByHumanResources gets the flag here (the migration found no row to update).
                    ManagedByHumanResources = true,
                    Slug = slug,
                    LibellePluriel = pluriel,
                    LibelleCreation = creation,
                    Icone = icone
                });
            }

            await context.SaveChangesAsync();
        }

        // Initial administrator (plan item 1.2). Created ONLY when no AdministrateurIT exists and the configured
        // e-mail belongs to no account, and WITHOUT a password: the first access goes through a link
        // (`--reset-admin <email> --print-link`). The seed never modifies an existing account.
        private static async Task SemerAdministrateurAsync(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            ILogger logger,
            SeedOptions seed,
            IHostEnvironment environment)
        {
            if ((await userManager.GetUsersInRoleAsync(RoleNames.AdministrateurIT)).Count > 0)
                return;

            string email = (seed.AdminEmail ?? string.Empty).Trim();
            if (email.Length == 0)
            {
                if (environment.IsProduction())
                    throw new InvalidOperationException(
                        "The database has no administrator and Seed:AdminEmail is not set: nobody could ever sign in. " +
                        "Set Seed:AdminEmail (and Seed:AdminDirectionCode) for the first start.");

                logger.LogWarning("No administrator exists and Seed:AdminEmail is not set: none was created.");
                return;
            }

            if (await userManager.FindByEmailAsync(email) != null)
            {
                logger.LogCritical(
                    "No administrator exists but the address configured in Seed:AdminEmail already belongs to an account: nothing was created or changed. Use the emergency command to restore access.");
                return;
            }

            var direction = await context.Directions.FirstOrDefaultAsync(d => d.Code == seed.AdminDirectionCode);
            if (direction == null && !string.IsNullOrWhiteSpace(seed.AdminDirectionName) && !string.IsNullOrWhiteSpace(seed.AdminDirectionCode))
            {
                // No reference data was seeded: the administrator's direction is the one direction that has to exist.
                direction = new Direction { Nom = seed.AdminDirectionName.Trim(), Code = seed.AdminDirectionCode.Trim().ToUpperInvariant() };
                context.Directions.Add(direction);
                await context.SaveChangesAsync();
                logger.LogWarning("The direction {Code} of the initial administrator was created: every other direction is created from the application.", direction.Code);
            }

            if (direction == null)
            {
                logger.LogError("Seed:AdminDirectionCode {Code} matches no direction: the initial administrator was not created.", seed.AdminDirectionCode);
                return;
            }

            await using var transaction = await context.Database.BeginTransactionAsync();

            var admin = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                EstActif = true,
                MustChangePassword = true
            };

            var created = await userManager.CreateAsync(admin); // no password
            if (!created.Succeeded)
                throw new InvalidOperationException(
                    "Seed admin creation failed: " + string.Join(", ", created.Errors.Select(e => e.Code)));

            var inRole = await userManager.AddToRoleAsync(admin, RoleNames.AdministrateurIT);
            if (!inRole.Succeeded)
                throw new InvalidOperationException(
                    "Seed admin role assignment failed: " + string.Join(", ", inRole.Errors.Select(e => e.Code)));

            // ADM-0001 unless another employee already holds it. The shared matricule generator opens its own
            // transaction, which cannot be nested here.
            var matricule = SeedAdminMatricule;
            if (await context.Employes.AnyAsync(e => e.Matricule == SeedAdminMatricule))
            {
                var existing = await context.Employes
                    .Where(e => e.Matricule.StartsWith("ADM-"))
                    .Select(e => e.Matricule)
                    .ToListAsync();
                var highest = existing
                    .Select(m => int.TryParse(m["ADM-".Length..], out var n) ? n : 0)
                    .DefaultIfEmpty(0)
                    .Max();
                matricule = $"ADM-{highest + 1:D4}";
            }

            context.Employes.Add(new Employe
            {
                Matricule = matricule,
                Nom = "Administrateur",
                Prenom = "Système",
                UtilisateurId = admin.Id,
                DirectionId = direction.Id
            });
            await context.SaveChangesAsync();
            await transaction.CommitAsync();

            logger.LogWarning("The initial administrator was created without a password: issue a first-access link with the emergency command.");
        }

        private static async Task SemerCategoriesParTypeAsync(ApplicationDbContext context)
        {
            await SemerCategoriesPourTypeAsync(context, "NSE", new (string Nom, string Description)[]
            {
                ("Affectation", "Changement d'affectation ou de poste."),
                ("Démission", "Annonce ou suivi d'une démission."),
                ("Jour férié", "Information relative à un jour férié."),
                ("Communication", "Communication interne générale."),
                ("Autre", "Note de service ne relevant d'aucune autre catégorie."),
            });

            await SemerCategoriesPourTypeAsync(context, "PRO", new (string Nom, string Description)[]
            {
                ("Juridique", "Procédures juridiques et contentieux."),
                ("Opérations", "Procédures opérationnelles de caisse et de traitement."),
                ("Conformité", "Procédures de conformité, KYC et LCB-FT."),
                ("Crédit", "Procédures d'instruction et de suivi du crédit."),
                ("Autre", "Procédure ne relevant d'aucune autre catégorie."),
            });
        }

        private static async Task SemerCategoriesPourTypeAsync(
            ApplicationDbContext context,
            string codeReference,
            (string Nom, string Description)[] categories)
        {
            var type = await context.TypesDocument.FirstOrDefaultAsync(t => t.CodeReference == codeReference);
            if (type == null)
                return;

            foreach (var (nom, description) in categories)
            {
                bool existe = await context.Categories.AnyAsync(c =>
                    c.TypeDocumentId == type.Id && c.Nom == nom);
                if (!existe)
                {
                    context.Categories.Add(new Categorie
                    {
                        Nom = nom,
                        Description = description,
                        TypeDocumentId = type.Id
                    });
                }
            }

            await context.SaveChangesAsync();
        }

        private static async Task AlignerCompteursReferenceAsync(ApplicationDbContext context)
        {
            var types = await context.TypesDocument.ToListAsync();
            foreach (var type in types)
            {
                if (string.IsNullOrWhiteSpace(type.CodeReference))
                    continue;

                string prefix = type.CodeReference + "-";
                var references = await context.Documents
                    .Where(d => !d.EstImporte && d.Reference.StartsWith(prefix))
                    .Select(d => d.Reference)
                    .ToListAsync();

                int max = type.DernierNumero;
                foreach (var reference in references)
                {
                    string suffix = reference.Length > prefix.Length ? reference[prefix.Length..] : string.Empty;
                    if (int.TryParse(suffix, out int numero) && numero > max)
                        max = numero;
                }

                if (max > type.DernierNumero)
                    type.DernierNumero = max;
            }

            await context.SaveChangesAsync();
        }
    }
}
