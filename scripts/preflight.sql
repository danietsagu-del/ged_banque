/*
  PREFLIGHT REPORT - READ ONLY (plan item 0.7).

  Run it on the anonymized COPY of the production database (never needed to run it on the live one for the plan).
  It changes nothing: it only creates a temporary table (#Findings) that disappears at the end of the session.

  Result sets
    1. Summary: one row per category, with the number of rows found, the item that fixes it, the owner of the
       decision and the usual remedy. A row with Count = 0 needs no decision.
    2. Detail: up to 100 rows per category that has findings (identifiers, never document contents).

  Every row with Count > 0 needs a written decision before the item named in "Blocks" starts
  (see scripts/preflight-remedies.md).

  Settings (edit before running if needed)
*/
SET NOCOUNT ON;

-- E-mail domains accepted for accounts (the plan setting Account:AllowedEmailDomains).
DECLARE @AllowedDomains TABLE (Domain nvarchar(256) NOT NULL);
INSERT INTO @AllowedDomains (Domain) VALUES (N'africagoldenbank.com');

-- Maximum lengths planned for the audit columns (plan item 1.pre). Details stays nvarchar(max) but is reported
-- above this size too, so that the column length chosen by the migration is never below the existing maximum.
DECLARE @MaxActeur  int = 256;
DECLARE @MaxCible   int = 256;
DECLARE @MaxDetails int = 4000;

CREATE TABLE #Findings
(
    Code     varchar(40)   NOT NULL,
    Category nvarchar(220) NOT NULL,
    [Count]  int           NOT NULL,
    Blocks   varchar(40)   NOT NULL,   -- item that cannot start while a decision is missing
    Owner    nvarchar(60)  NOT NULL,   -- who decides
    Remedy   nvarchar(400) NOT NULL
);

-- 1. Restricted documents without any authorized direction ------------------------------------------------
INSERT INTO #Findings
SELECT 'RESTRICTED_NO_DIRECTION', N'Restricted documents (VisibleParTous = 0) with no authorized direction',
       COUNT(*), '1.1', N'Business owner',
       N'Authorize at least one direction, or make the document visible to all. Otherwise it becomes admin-only after 1.1.'
FROM [Documents] d
WHERE d.[VisibleParTous] = 0
  AND NOT EXISTS (SELECT 1 FROM [DocumentDirectionAcces] a WHERE a.[DocumentsAutorisesId] = d.[Id]);

-- 2. Identity users without Employe ---------------------------------------------------------------------------
INSERT INTO #Findings
SELECT 'USER_WITHOUT_EMPLOYE', N'Identity users without an Employe row',
       COUNT(*), '1.1', N'IT administrator',
       N'Create the Employe row (matricule and direction) or deactivate the account. Such users are refused everywhere after 1.1.'
FROM [AspNetUsers] u
WHERE NOT EXISTS (SELECT 1 FROM [Employes] e WHERE e.[UtilisateurId] = u.[Id]);

INSERT INTO #Findings
SELECT 'ADMIN_WITHOUT_EMPLOYE', N'AdministrateurIT users without an Employe row',
       COUNT(*), '1.1', N'IT administrator',
       N'Create the Employe row now (the seed repairs only the seed administrator). An admin without Employe cannot process access requests.'
FROM [AspNetUsers] u
JOIN [AspNetUserRoles] ur ON ur.[UserId] = u.[Id]
JOIN [AspNetRoles] r ON r.[Id] = ur.[RoleId] AND r.[Name] = N'AdministrateurIT'
WHERE NOT EXISTS (SELECT 1 FROM [Employes] e WHERE e.[UtilisateurId] = u.[Id]);

-- 3. E-mail integrity --------------------------------------------------------------------------------------------
INSERT INTO #Findings
SELECT 'DUPLICATE_EMAIL', N'E-mail addresses used by more than one account (case-insensitive)',
       COUNT(*), '1.4', N'IT administrator',
       N'Merge or deactivate the duplicates. The unique-email migration of 1.4 stops with an error while duplicates exist.'
FROM (SELECT UPPER([Email]) AS E FROM [AspNetUsers] WHERE [Email] IS NOT NULL
      GROUP BY UPPER([Email]) HAVING COUNT(*) > 1) x;

INSERT INTO #Findings
SELECT 'NORMALIZED_EMAIL_MISMATCH', N'Accounts whose NormalizedEmail differs from UPPER(Email)',
       COUNT(*), '1.4', N'IT administrator',
       N'Fix NormalizedEmail (UserManager.UpdateNormalizedEmailAsync). The unique filtered index relies on it.'
FROM [AspNetUsers]
WHERE [Email] IS NOT NULL
  AND ([NormalizedEmail] IS NULL OR [NormalizedEmail] COLLATE Latin1_General_BIN2 <> UPPER([Email]) COLLATE Latin1_General_BIN2);

INSERT INTO #Findings
SELECT 'EMAIL_OUTSIDE_ALLOWED_DOMAINS', N'Accounts whose e-mail domain is not in the allowed list',
       COUNT(*), '1.5', N'Security officer',
       N'Replace the address by a bank address, or deactivate the account. The account rules refuse other domains.'
FROM [AspNetUsers] u
WHERE u.[Email] IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM @AllowedDomains d
                  WHERE LOWER(SUBSTRING(u.[Email], CHARINDEX(N'@', u.[Email]) + 1, 256)) = LOWER(d.[Domain]));

-- 4. Accepted access requests without dates ---------------------------------------------------------------------
INSERT INTO #Findings
SELECT 'ACCEPTED_WITHOUT_DATES', N'Accepted access requests without DateMiseADisposition or DateExpirationAcces',
       COUNT(*), '1.9', N'Business owner',
       N'Repaired by 1.9 (expiry = processing date + duration when still in the window, otherwise revoked). Decide for old ones.'
FROM [DemandesAcces]
WHERE [Statut] = 1 AND ([DateMiseADisposition] IS NULL OR [DateExpirationAcces] IS NULL);

-- 5. Stored paths outside the three spaces ------------------------------------------------------------------------
-- Logical paths must start with document/, archive/ or temporaire/ (either slash is tolerated here).
INSERT INTO #Findings
SELECT 'VERSION_PATH_OUTSIDE_SPACES', N'Version files stored outside document/ and archive/',
       COUNT(*), '1.6', N'IT administrator',
       N'Moved and updated by the migration tool of 1.6, run on the copy first. Coherence must be clean afterwards.'
FROM [Versions]
WHERE REPLACE([CheminFichier], N'\', N'/') NOT LIKE N'document/%'
  AND REPLACE([CheminFichier], N'\', N'/') NOT LIKE N'archive/%';

INSERT INTO #Findings
SELECT 'ZIP_PATH_OUTSIDE_SPACES', N'Archive ZIP files stored outside archive/',
       COUNT(*), '1.6', N'IT administrator',
       N'Same migration tool as above.'
FROM [ArchivesZip]
WHERE REPLACE([CheminFichier], N'\', N'/') NOT LIKE N'archive/%';

INSERT INTO #Findings
SELECT 'TEMP_PATH_OUTSIDE_SPACES', N'Temporary copies stored outside temporaire/',
       COUNT(*), '1.6', N'IT administrator',
       N'Same migration tool as above (or purge the copy if the request is no longer valid).'
FROM [DemandesAcces]
WHERE [CheminFichierTemporaire] IS NOT NULL
  AND REPLACE([CheminFichierTemporaire], N'\', N'/') NOT LIKE N'temporaire/%';

-- 6. Document references that do not match the whitelist of 1.6 -------------------------------------------
-- Whitelist: ^[A-Za-z0-9][A-Za-z0-9._-]{0,49}$  (binary collation: accents are never "letters" here).
INSERT INTO #Findings
SELECT 'REFERENCE_NOT_WHITELISTED', N'Document references that do not match [A-Za-z0-9][A-Za-z0-9._-]{0,49}',
       COUNT(*), '1.6', N'Business owner',
       N'KEPT as they are (legal identifiers). They are sanitized whenever they are used to build a file or ZIP entry name.'
FROM [Documents]
WHERE LEN([Reference]) > 50
   OR [Reference] COLLATE Latin1_General_BIN2 LIKE N'%[^-A-Za-z0-9._]%'
   OR LEFT([Reference], 1) COLLATE Latin1_General_BIN2 LIKE N'[^A-Za-z0-9]';

-- 7. Audit rows longer than the planned columns ----------------------------------------------------------------
INSERT INTO #Findings
SELECT 'AUDIT_TOO_LONG', N'AuditLogs rows with Acteur > ' + CAST(@MaxActeur AS nvarchar(10))
       + N', Cible > ' + CAST(@MaxCible AS nvarchar(10)) + N' or Details > ' + CAST(@MaxDetails AS nvarchar(10)) + N' characters',
       COUNT(*), '1.pre', N'DPO / security officer',
       N'Never truncated. The column length is chosen at least equal to the existing maximum (see the detail rows).'
FROM [AuditLogs]
WHERE LEN([Acteur]) > @MaxActeur OR LEN([Cible]) > @MaxCible OR LEN([Details]) > @MaxDetails;

-- 8. Archived documents and imported documents -----------------------------------------------------------------
INSERT INTO #Findings
SELECT 'ARCHIVED_WITH_ZIP', N'Archived documents that have a ZIP entry (mass archive)',
       COUNT(*), '2.1', N'IT administrator', N'Information: becomes ArchivedVia = Mass.'
FROM [Documents] d
WHERE d.[Statut] = 1 AND EXISTS (SELECT 1 FROM [EntreesArchiveZip] e WHERE e.[DocumentId] = d.[Id]);

INSERT INTO #Findings
SELECT 'ARCHIVED_WITHOUT_ZIP', N'Archived documents with no ZIP entry (archived one by one, or imported as archived)',
       COUNT(*), '2.1', N'IT administrator', N'Information: becomes ArchivedVia = Single or Import. No ZIP is expected for them.'
FROM [Documents] d
WHERE d.[Statut] = 1 AND NOT EXISTS (SELECT 1 FROM [EntreesArchiveZip] e WHERE e.[DocumentId] = d.[Id]);

INSERT INTO #Findings
SELECT 'ARCHIVED_SINGLE_AFTER_MASS', N'Documents archived one by one AFTER an earlier mass archive (their ZIP entry is stale)',
       COUNT(*), '2.1', N'IT administrator',
       N'Becomes ArchivedVia = Single with a stale-ZIP warning: the old ZIP entry is never used for access requests.'
FROM [Documents] d
WHERE d.[Statut] = 1 AND d.[DateArchivage] IS NOT NULL
  AND EXISTS (SELECT 1 FROM [EntreesArchiveZip] e JOIN [ArchivesZip] z ON z.[Id] = e.[ArchiveZipId]
              WHERE e.[DocumentId] = d.[Id] AND z.[DateArchivage] < d.[DateArchivage]);

INSERT INTO #Findings
SELECT 'IMPORTED_DOCUMENTS', N'Imported historical documents (EstImporte = 1)',
       COUNT(*), '1.7', N'Business owner',
       N'Information (Q8): they stay visible to all; the report below is handed to the bank for classification.'
FROM [Documents] WHERE [EstImporte] = 1;

-- Result set 1: summary ------------------------------------------------------------------------------------------
SELECT Code, [Count], Blocks, Owner, Category, Remedy
FROM #Findings
ORDER BY CASE WHEN [Count] > 0 THEN 0 ELSE 1 END, Blocks, Code;

-- Result set 2: details (up to 100 identifiers per category with findings) ------------------------------------
SELECT TOP 100 'RESTRICTED_NO_DIRECTION' AS Code, CAST(d.[Id] AS nvarchar(50)) AS Id, d.[Reference] AS Info
FROM [Documents] d
WHERE d.[VisibleParTous] = 0
  AND NOT EXISTS (SELECT 1 FROM [DocumentDirectionAcces] a WHERE a.[DocumentsAutorisesId] = d.[Id])
UNION ALL
SELECT TOP 100 'USER_WITHOUT_EMPLOYE', u.[Id], u.[Email]
FROM [AspNetUsers] u
WHERE NOT EXISTS (SELECT 1 FROM [Employes] e WHERE e.[UtilisateurId] = u.[Id])
UNION ALL
SELECT TOP 100 'DUPLICATE_EMAIL', CAST(COUNT(*) AS nvarchar(20)) + N' accounts', UPPER([Email])
FROM [AspNetUsers] WHERE [Email] IS NOT NULL GROUP BY UPPER([Email]) HAVING COUNT(*) > 1
UNION ALL
SELECT TOP 100 'EMAIL_OUTSIDE_ALLOWED_DOMAINS', u.[Id], u.[Email]
FROM [AspNetUsers] u
WHERE u.[Email] IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM @AllowedDomains d
                  WHERE LOWER(SUBSTRING(u.[Email], CHARINDEX(N'@', u.[Email]) + 1, 256)) = LOWER(d.[Domain]))
UNION ALL
SELECT TOP 100 'ACCEPTED_WITHOUT_DATES', CAST([Id] AS nvarchar(50)), N'Demande_' + CAST([Numero] AS nvarchar(20))
FROM [DemandesAcces]
WHERE [Statut] = 1 AND ([DateMiseADisposition] IS NULL OR [DateExpirationAcces] IS NULL)
UNION ALL
SELECT TOP 100 'VERSION_PATH_OUTSIDE_SPACES', CAST([Id] AS nvarchar(50)), [CheminFichier]
FROM [Versions]
WHERE REPLACE([CheminFichier], N'\', N'/') NOT LIKE N'document/%'
  AND REPLACE([CheminFichier], N'\', N'/') NOT LIKE N'archive/%'
UNION ALL
SELECT TOP 100 'REFERENCE_NOT_WHITELISTED', CAST([Id] AS nvarchar(50)), [Reference]
FROM [Documents]
WHERE LEN([Reference]) > 50
   OR [Reference] COLLATE Latin1_General_BIN2 LIKE N'%[^-A-Za-z0-9._]%'
   OR LEFT([Reference], 1) COLLATE Latin1_General_BIN2 LIKE N'[^A-Za-z0-9]'
UNION ALL
SELECT TOP 100 'AUDIT_TOO_LONG', CAST([Id] AS nvarchar(50)),
       N'Acteur=' + CAST(LEN([Acteur]) AS nvarchar(20)) + N' Cible=' + CAST(LEN([Cible]) AS nvarchar(20))
       + N' Details=' + CAST(LEN([Details]) AS nvarchar(20))
FROM [AuditLogs]
WHERE LEN([Acteur]) > @MaxActeur OR LEN([Cible]) > @MaxCible OR LEN([Details]) > @MaxDetails
UNION ALL
-- Imported documents: the list handed to the bank for classification (Q8).
SELECT TOP 100 'IMPORTED_DOCUMENTS', CAST(d.[Id] AS nvarchar(50)),
       d.[Reference] + N' | ' + d.[Titre] + N' | ' + t.[Nom] + N' | ' + dir.[Code]
FROM [Documents] d
JOIN [TypesDocument] t ON t.[Id] = d.[TypeDocumentId]
JOIN [Directions] dir ON dir.[Id] = d.[DirectionId]
WHERE d.[EstImporte] = 1;

DROP TABLE #Findings;
