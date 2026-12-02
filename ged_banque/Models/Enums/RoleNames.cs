namespace ged_banque.Models.Enums
{
    
    // Ces constantes évitent les fautes de frappe partout où on écrit "Editeur", "AdministrateurIT"...
    // public pour être aussi utilisable dans les vues Razor (compilées dans un assembly séparé).
    public static class RoleNames
    {
        public const string AdministrateurIT = "AdministrateurIT";
        public const string Editeur = "Editeur";
        public const string AgentBancaire = "AgentBancaire";

        // Human resources: imports and publishes the document types flagged TypeDocument.ManagedByHumanResources
        // (notes de service, procédures) for every direction, but manages no account and no technical setting.
        public const string HumanResources = "RH";

        public static readonly string[] Toutes = { AdministrateurIT, Editeur, AgentBancaire, HumanResources };

        /// <summary>The name of a role as people read it (screens, menus): the constants above are identifiers, not words.</summary>
        public static string Label(string? role) => role switch
        {
            AdministrateurIT => "Administrateur IT",
            Editeur => "Éditeur",
            AgentBancaire => "Agent bancaire",
            HumanResources => "RH",
            _ => role ?? string.Empty
        };
    }
}