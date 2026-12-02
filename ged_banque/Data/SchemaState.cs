namespace ged_banque.Data;

/// <summary>
/// Whether the database schema is complete and the startup seed/checks have run.
/// While it is false the site answers 503 to everything except the health endpoints
/// (it never serves pages on an incomplete schema or without its security checks).
/// </summary>
public sealed class SchemaState
{
    public bool IsReady { get; set; } = true;
}
