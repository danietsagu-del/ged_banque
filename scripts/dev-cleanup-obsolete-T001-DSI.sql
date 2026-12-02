/*
  DEVELOPMENT DATABASES ONLY. NEVER RUN THIS AGAINST A SHARED, STAGING OR PRODUCTION DATABASE.

  Replaces the two clean-ups that used to run (and hard-delete data) at every application start:
    - SupprimerTypeObsoleteAsync   : type with CodeReference 'T001' and everything attached to it
    - SupprimerDirectionObsoleteAsync : direction 'DSI', merged into direction 'AUD'

  Everything runs in one transaction. If another table references the documents of the obsolete type
  (requests, notifications, archive entries...), a foreign key stops the script and nothing is changed.
*/
SET XACT_ABORT ON;
BEGIN TRANSACTION;

-- 1. Obsolete document type T001 and its documents -------------------------------------------------
DECLARE @typeId uniqueidentifier = (SELECT TOP 1 [Id] FROM [TypesDocument] WHERE [CodeReference] = 'T001');

IF @typeId IS NOT NULL
BEGIN
    DELETE FROM [DocumentDirectionAcces]
     WHERE [DocumentsAutorisesId] IN (SELECT [Id] FROM [Documents] WHERE [TypeDocumentId] = @typeId);
    DELETE FROM [Versions]
     WHERE [DocumentId] IN (SELECT [Id] FROM [Documents] WHERE [TypeDocumentId] = @typeId);
    DELETE FROM [AnomaliesLog]
     WHERE [DocumentId] IN (SELECT [Id] FROM [Documents] WHERE [TypeDocumentId] = @typeId);
    DELETE FROM [Documents] WHERE [TypeDocumentId] = @typeId;
    DELETE FROM [Categories] WHERE [TypeDocumentId] = @typeId;
    DELETE FROM [TypesDocument] WHERE [Id] = @typeId;
END;

-- 2. Obsolete direction DSI, merged into AUD ----------------------------------------------------------
DECLARE @obsoleteId uniqueidentifier = (SELECT TOP 1 [Id] FROM [Directions] WHERE [Code] = 'DSI');
DECLARE @targetId   uniqueidentifier = (SELECT TOP 1 [Id] FROM [Directions] WHERE [Code] = 'AUD');

IF @obsoleteId IS NOT NULL AND @targetId IS NOT NULL AND @obsoleteId <> @targetId
BEGIN
    UPDATE [Employes]  SET [DirectionId] = @targetId WHERE [DirectionId] = @obsoleteId;
    UPDATE [Documents] SET [DirectionId] = @targetId WHERE [DirectionId] = @obsoleteId;
    DELETE FROM [DocumentDirectionAcces] WHERE [DirectionsAutoriseesId] = @obsoleteId;
    DELETE FROM [Directions] WHERE [Id] = @obsoleteId;
END;

COMMIT TRANSACTION;
