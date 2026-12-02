namespace ged_banque.Models.Enums
{
    public enum StatutLigneImport
    {
        Valide = 0,
        Erreur = 1,

        // Référence déjà présente dans la GED : la ligne est ignorée, pas en erreur.
        // C'est ce qui rend un nouveau parcours du serveur de fichiers rejouable sans
        // risque : seuls les fichiers réellement nouveaux sont proposés à l'importation.
        DejaImporte = 2
    }
}
