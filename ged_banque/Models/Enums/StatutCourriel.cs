namespace ged_banque.Models.Enums
{
    public enum StatutCourriel
    {
        // En file, en attente du prochain passage de l'expéditeur.
        EnAttente = 0,

        // Pris en charge par un passage d'expédition en cours.
        EnCours = 1,

        Envoye = 2,

        // Abandonné après le nombre maximal de tentatives : la notification interne, elle,
        // reste disponible dans l'application.
        Echec = 3
    }
}
