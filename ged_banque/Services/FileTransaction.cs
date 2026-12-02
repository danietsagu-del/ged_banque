using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;

namespace ged_banque.Services;

/// <summary>
/// Remembers the file operations of one business operation and undoes them, in reverse order, when the operation
/// fails after they were done (typically: files moved, then the database save refused). An undo that fails is a
/// storage inconsistency: logged Critical and recorded as an anomaly, never silently ignored.
/// </summary>
public sealed class FileTransaction(
    IStockageFichiers storage, ApplicationDbContext context, TimeProvider time, ILogger<FileTransaction> logger)
{
    private readonly Stack<(string Description, Func<Task> Undo)> _undo = new();

    public int PendingUndos => _undo.Count;

    /// <summary>Moves a file and remembers how to put it back. Returns the new logical path.</summary>
    public async Task<string> MoveAsync(string logicalPath, string targetSpace, string? subFolder, string? targetFileName = null, CancellationToken ct = default)
    {
        var parts = logicalPath.Replace('\\', '/').Split('/');
        bool legacyAbsolute = Path.IsPathRooted(logicalPath);
        string originalName = parts[^1];
        string originalSpace = parts[0];
        string? originalSubFolder = parts.Length > 2 ? string.Join('/', parts[1..^1]) : null;

        string moved = await storage.DeplacerAsync(logicalPath, targetSpace, subFolder, ct, targetFileName);
        _undo.Push(($"{logicalPath} -> {moved}", async () =>
        {
            if (legacyAbsolute) throw new InvalidOperationException("A legacy absolute path cannot be restored automatically.");
            await storage.DeplacerAsync(moved, originalSpace, originalSubFolder, default, originalName);
        }));
        return moved;
    }

    /// <summary>Registers an arbitrary undo (for example "delete the file I just wrote").</summary>
    public void OnRollback(string description, Func<Task> undo) => _undo.Push((description, undo));

    /// <summary>The operation succeeded: nothing to undo.</summary>
    public void Commit() => _undo.Clear();

    public async Task RollbackAsync()
    {
        while (_undo.Count > 0)
        {
            var (description, undo) = _undo.Pop();
            try
            {
                await undo();
            }
            catch (Exception ex)
            {
                logger.LogCritical(ex, "Storage inconsistency: the undo of '{Operation}' failed.", description);
                try
                {
                    context.AnomaliesLog.Add(new AnomalieLog
                    {
                        TypeAnomalie = TypeAnomalie.IncoherenceStockage,
                        Description = "Incohérence du stockage : l'annulation d'une opération sur fichier a échoué (détail dans le journal technique).",
                        DateHeure = time.GetLocalNow().DateTime,
                        EstResolue = false
                    });
                    await context.SaveChangesAsync();
                }
                catch (Exception inner)
                {
                    logger.LogCritical(inner, "The storage inconsistency could not be recorded either.");
                }
            }
        }
    }
}
