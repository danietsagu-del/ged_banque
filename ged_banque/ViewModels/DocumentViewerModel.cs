namespace ged_banque.ViewModels;

/// <summary>What the PDF viewer partial (_DocumentViewer) needs: the stream to read and the identity of the version, for its events.</summary>
public sealed record DocumentViewerModel(Guid DocumentId, Guid VersionId, int VersionNumber, string Title, string Source);
