namespace ged_banque.Services
{
   
    public static class EspaceStockage
    {
        // Fichiers actifs : versions actives des documents, guide d'utilisation courant.
        public const string Documents = "document";

        // Fichiers archivés : déplacés ici lorsqu'un document passe au statut Archive.
        public const string Archives = "archive";

        // Zone tampon d'upload : écriture temporaire avant déplacement définitif.
        public const string Temporaire = "temporaire";

        // Fichiers orphelins mis de côté par un administrateur (jamais supprimés automatiquement).
        public const string Quarantaine = "quarantaine";
    }
}
