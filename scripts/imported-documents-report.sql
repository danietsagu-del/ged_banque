-- Rapport en LECTURE SEULE (plan 1.7, décision Q8) : documents importés historiquement, restés visibles par tous.
-- À exécuter sur la copie puis en production ; le résultat est remis à la banque, qui reclasse les documents
-- sensibles par l'interface (aucune donnée n'est modifiée par ce script ni par l'application).
SET NOCOUNT ON;

SELECT d.[Reference],
       d.[Titre],
       t.[Nom]   AS [Type],
       dir.[Nom] AS [Direction],
       d.[DateCreation] AS [DateImport],
       CASE WHEN d.[VisibleParTous] = 1 THEN N'Tous' ELSE N'Directions autorisées' END AS [Visibilite]
FROM [Documents] d
JOIN [TypesDocument] t ON t.[Id] = d.[TypeDocumentId]
JOIN [Directions] dir  ON dir.[Id] = d.[DirectionId]
WHERE d.[EstImporte] = 1 AND d.[VisibleParTous] = 1
ORDER BY t.[Nom], dir.[Nom], d.[Reference];
