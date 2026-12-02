namespace ged_banque.Models.Enums
{
    
    // Types d'anomalies que le système peut détecter et journaliser .
   
    public enum TypeAnomalie
    {
        ReferenceDoublon = 0,
        FichierInterdit = 1,
        AccesNonAutorise = 2,
        DocumentObsolete = 3,
        TentativeModification = 4,

        // Appended by plan item 1.2.
        LeakedPasswordRemoved = 5,
        IncoherenceStockage = 6,

        // The real-time antivirus no longer blocks the EICAR test file (periodic self-test): uploads are refused meanwhile.
        AntivirusInactif = 7,
        // The file received does not match the SHA-256 the browser computed (ClientFingerprint): a type of its own, so its
        // per-hour dedup never hides another anomaly of the same request.
        EmpreinteNonConforme = 8
    }
}
