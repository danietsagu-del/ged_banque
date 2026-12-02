using ged_banque.Options;
using ged_banque.Security;
using Microsoft.Extensions.Options;
namespace ged_banque.Services
{
    // Implémentation locale : simule le futur serveur de fichiers avec un dossier local
    // structuré en 3 espaces (Documents/Archives/Temporaire). Le jour où le vrai serveur
    // de fichiers de la banque est disponible, il suffit de pointer StockageFichiers:CheminRacine
    // vers son chemin réseau (ex: \\bqfileserver01\ged_partage) dans appsettings.json —
    // cette classe fonctionne alors SANS AUCUNE modification, du moment que le compte de
    // service de l'application a les droits d'écriture/lecture sur ce partage.
    public class StockageFichiersLocal : IStockageFichiers
    {
        public string CheminRacine { get; }

        public StockageFichiersLocal(IOptions<FileStorageOptions> options, IHostEnvironment environment)
        {
            // Racine configurable : dossier local en développement, chemin réseau du
            // serveur de fichiers en production. AUCUN chemin n'est écrit en dur ailleurs
            // dans le code — tout passe par cette seule résolution.
            // Le repli sur le dossier de l'application n'est possible qu'en Development :
            // hors Development, StartupConfigurationValidator refuse de démarrer sans racine.
            CheminRacine = options.Value.RootPath is string chemin
                && !string.IsNullOrWhiteSpace(chemin)
                    ? chemin
                    : Path.Combine(environment.ContentRootPath, "GedBanque_serveurFichierSimule");

            // The folders are created at first use, never here: an unreachable share must not stop the site from
            // starting, nor its lists from working.
        }

        public async Task<string> EnregistrerAsync(IFormFile fichier, string espace, string? sousDossier = null, CancellationToken ct = default)
        {
            string nomFichierSecurise = $"{Guid.NewGuid()}{Path.GetExtension(fichier.FileName)}";

            // 1. Écriture d'abord dans Temporaire : si l'upload échoue en cours de route
            // (coupure réseau vers un futur partage distant, disque plein...), aucun
            // fichier partiel ne se retrouve dans un espace définitif.
            string dossierTemporaire = Path.Combine(CheminRacine, EspaceStockage.Temporaire);
            Directory.CreateDirectory(dossierTemporaire);
            string cheminTemporaire = Path.Combine(dossierTemporaire, nomFichierSecurise);

            try
            {
                using var flux = new FileStream(cheminTemporaire, FileMode.CreateNew);
                await fichier.CopyToAsync(flux, ct);
            }
            catch
            {
                // A partial file never stays behind.
                try { File.Delete(cheminTemporaire); } catch (IOException) { }
                throw;
            }

            // 2. Déplacement vers l'espace définitif demandé, avec sous-dossier optionnel
            // (ex: l'Id du document, pour garder l'organisation déjà en place).
            string cheminLogiqueCible = ConstruireCheminLogique(espace, sousDossier, nomFichierSecurise);
            string cheminPhysiqueCible = ResoudreCheminPhysique(cheminLogiqueCible);
            Directory.CreateDirectory(Path.GetDirectoryName(cheminPhysiqueCible)!);

            File.Move(cheminTemporaire, cheminPhysiqueCible, overwrite: false);

            return cheminLogiqueCible;
        }

        public async Task<byte[]> LireAsync(string cheminLogique, CancellationToken ct = default)
        {
            // FileShare.Delete: an archive (a move) or a purge may proceed while a read is in flight.
            await using var flux = new FileStream(ResoudreCheminPhysique(cheminLogique), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var memoire = new MemoryStream();
            await flux.CopyToAsync(memoire, ct);
            return memoire.ToArray();
        }

        public bool Existe(string cheminLogique)
        {
            // An unsafe or foreign path simply does not exist for the application.
            try { return File.Exists(ResoudreCheminPhysique(cheminLogique)); }
            catch (InvalidOperationException) { return false; }
        }

        public long ObtenirTaille(string cheminLogique)
        {
            // Like Existe: a path outside the storage root (an old absolute path, a foreign one) is a file that is not there for the
            // application, with a size of zero: it must never break a page (the supervision page sums the sizes of every version).
            try
            {
                string cheminPhysique = ResoudreCheminPhysique(cheminLogique);
                return File.Exists(cheminPhysique) ? new FileInfo(cheminPhysique).Length : 0;
            }
            catch (InvalidOperationException)
            {
                return 0;
            }
        }

        public async Task<string> DeplacerAsync(string cheminLogiqueActuel, string nouvelEspace, string? sousDossier = null, CancellationToken ct = default, string? nomFichierCible = null)
        {
            string cheminPhysiqueActuel = ResoudreCheminPhysique(cheminLogiqueActuel);
            if (!File.Exists(cheminPhysiqueActuel))
            {
                // Le fichier attendu n'est pas là : on le signale au lieu de renvoyer
                // l'ancien chemin comme si tout s'était bien passé. Renvoyer un succès
                // silencieux laissait l'appelant enregistrer un chemin périmé et marquer
                // l'opération réussie, rendant le document inaccessible sans aucune trace.
                throw new FileNotFoundException(
                    $"Fichier introuvable dans le stockage : « {cheminLogiqueActuel} ».", cheminPhysiqueActuel);
            }

            // On reconstruit le chemin de destination à partir du SEUL nom de fichier,
            // jamais en découpant l'ancien chemin : un fichier enregistré avec l'ancien
            // système (chemin absolu complet en base) ferait exploser cette découpe et
            // produirait une arborescence aberrante. Le sous-dossier (ex: Id du document)
            // est fourni explicitement par l'appelant, qui le connaît déjà.
            string nomFichier = string.IsNullOrWhiteSpace(nomFichierCible)
                ? Path.GetFileName(cheminPhysiqueActuel)
                : Path.GetFileName(nomFichierCible); // GetFileName : neutralise un éventuel chemin injecté
            string cheminLogiqueNouveau = ConstruireCheminLogique(nouvelEspace, sousDossier, nomFichier);
            string cheminPhysiqueNouveau = ResoudreCheminPhysique(cheminLogiqueNouveau);

            Directory.CreateDirectory(Path.GetDirectoryName(cheminPhysiqueNouveau)!);

            if (!string.Equals(cheminPhysiqueActuel, cheminPhysiqueNouveau, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(cheminPhysiqueActuel, cheminPhysiqueNouveau, overwrite: false);
            }

            await Task.CompletedTask;
            return cheminLogiqueNouveau;
        }

        public async Task<string> CopierDepuisCheminPhysiqueAsync(string cheminPhysiqueSource, string espace, string? sousDossier = null, CancellationToken ct = default)
        {
            if (!File.Exists(cheminPhysiqueSource))
                throw new FileNotFoundException("Fichier source introuvable.", cheminPhysiqueSource);

            string nomFichierSecurise = $"{Guid.NewGuid()}{Path.GetExtension(cheminPhysiqueSource)}";

            string dossierTemporaire = Path.Combine(CheminRacine, EspaceStockage.Temporaire);
            Directory.CreateDirectory(dossierTemporaire);
            string cheminLogiqueCible = ConstruireCheminLogique(espace, sousDossier, nomFichierSecurise);
            string cheminPhysiqueCible = ResoudreCheminPhysique(cheminLogiqueCible);
            Directory.CreateDirectory(Path.GetDirectoryName(cheminPhysiqueCible)!);

            // Copied next to its destination under a ".partial" name, then renamed: nobody sees a half-written file.
            string cheminPartiel = Path.Combine(Path.GetDirectoryName(cheminPhysiqueCible)!, $"{Guid.NewGuid()}.partial");
            try
            {
                await using (var source = new FileStream(cheminPhysiqueSource, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                await using (var destination = new FileStream(cheminPartiel, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await source.CopyToAsync(destination, ct);
                }

                File.Move(cheminPartiel, cheminPhysiqueCible, overwrite: false);
            }
            catch
            {
                try { File.Delete(cheminPartiel); } catch (IOException) { }
                throw;
            }

            return cheminLogiqueCible;
        }

        public Stream OuvrirLecture(string cheminLogique)
            => new FileStream(ResoudreCheminPhysique(cheminLogique), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

        public (Stream Flux, string CheminLogique) CreerFichierTemporaire(string nomFichier, string? sousDossier = null)
        {
            string nomSecurise = Path.GetFileName(nomFichier);
            string sousDossierSecurise = string.IsNullOrWhiteSpace(sousDossier)
                ? string.Empty
                : Path.GetFileName(sousDossier); // un seul niveau, jamais de "../"
            string cheminLogique = ConstruireCheminLogique(
                EspaceStockage.Temporaire,
                string.IsNullOrEmpty(sousDossierSecurise) ? null : sousDossierSecurise,
                nomSecurise);
            string cheminPhysique = ResoudreCheminPhysique(cheminLogique);
            Directory.CreateDirectory(Path.GetDirectoryName(cheminPhysique)!);

            var flux = new FileStream(cheminPhysique, FileMode.Create, FileAccess.Write, FileShare.None);
            return (flux, cheminLogique);
        }

        public bool Supprimer(string cheminLogique)
        {
            string cheminPhysique = ResoudreCheminPhysique(cheminLogique);
            if (!File.Exists(cheminPhysique)) return false;

            File.Delete(cheminPhysique);
            return true;
        }

        public bool SupprimerDossierParentSiVide(string cheminLogique)
        {
            string? dossier = Path.GetDirectoryName(ResoudreCheminPhysique(cheminLogique));
            if (string.IsNullOrEmpty(dossier) || !Directory.Exists(dossier)) return false;

            // Only a sub-folder STRICTLY under the root is ever removed (never the root, never a space folder's parent).
            if (!SafePaths.IsUnderRoot(CheminRacine, dossier) || SafePaths.IsReparsePoint(dossier)) return false;
            string dossierNormalise = Path.GetFullPath(dossier);
            if (Directory.EnumerateFileSystemEntries(dossierNormalise).Any()) return false;

            Directory.Delete(dossierNormalise);
            return true;
        }

        public IEnumerable<StoredFileInfo> ListerFichiers(string? espace = null)
        {
            var dossier = string.IsNullOrWhiteSpace(espace) ? CheminRacine : Path.Combine(CheminRacine, espace);
            if (!Directory.Exists(dossier)) yield break;

            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            foreach (var fichier in new DirectoryInfo(dossier).EnumerateFiles("*", options))
            {
                string relatif = Path.GetRelativePath(CheminRacine, fichier.FullName).Replace(Path.DirectorySeparatorChar, '/');
                yield return new StoredFileInfo(relatif, fichier.Length, fichier.LastWriteTimeUtc);
            }
        }

        public bool AppartientAEspace(string cheminLogique, string espace)
        {
            if (string.IsNullOrWhiteSpace(cheminLogique)) return false;
            if (Path.IsPathRooted(cheminLogique)) return false; // ancien chemin absolu : hors espaces

            string normalise = NormaliserSeparateurs(cheminLogique).TrimStart('/');
            return normalise.StartsWith($"{espace}/", StringComparison.OrdinalIgnoreCase);
        }

        private string ConstruireCheminLogique(string espace, string? sousDossier, string nomFichier)
        {
            string chemin = string.IsNullOrWhiteSpace(sousDossier)
                ? $"{espace}/{nomFichier}"
                : $"{espace}/{sousDossier}/{nomFichier}";
            return chemin;
        }

        private static string NormaliserSeparateurs(string chemin) => chemin.Replace('\\', '/');

        private string ResoudreCheminPhysique(string cheminLogique)
        {
            // Compatibilité ascendante : les fichiers enregistrés AVANT cette refonte ont
            // un chemin ABSOLU stocké en base (comportement historique de l'application).
            // On les sert tels quels plutôt que de casser tous les documents déjà publiés.
            string physical = Path.IsPathRooted(cheminLogique)
                ? cheminLogique
                : Path.Combine(CheminRacine, NormaliserSeparateurs(cheminLogique).Replace('/', Path.DirectorySeparatorChar));

            // Whatever the stored value, the file must be UNDER the storage root (no "..", no device or stream path).
            if (!SafePaths.IsUnderRoot(CheminRacine, physical))
                throw new InvalidOperationException("Chemin de stockage hors de la racine.");
            return physical;
        }
    }
}