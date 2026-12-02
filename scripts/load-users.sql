/*
  load-users.sql  -  FIRST LOAD of the bank's users, by INSERT, with one default password for everybody.

  What it does, in ONE transaction (all or nothing), for every line of the data section:
    - a login account (AspNetUsers) with the default password (hash given below), e-mail confirmed, "must change password" ON:
      the person changes it at the first sign-in, before reaching anything else. The default password is valid for
      @DefaultPasswordValidityDays days only (7 by default): past that date the account is refused until an administrator
      sends a link; and once the person has chosen their own password, the default one can never be chosen again;
    - its role (AspNetUserRoles): AgentBancaire when the line gives none (Editeur and RH are accepted, never AdministrateurIT);
    - its employee record (Employes): the matricule of the line when it gives one, otherwise the next EMP-NNNN of the
      application (same numbering as the "Create user" screen, same lock, so the site and this script never clash);
    - one line in the audit journal (AuditLogs) for the whole load.

  Nothing is written until every check passes; a refused load lists ALL the problems, line by line, and writes nothing.

  HOW TO RUN (the person running it needs write rights on these tables, e.g. the database administrator):
    1. Produce the hash of the default password, on the application server, in the application folder:
         set GED_DEFAULT_PASSWORD=<the default password>
         ged_banque.exe --hash-password            (prints one line starting with AQAAAA)
       The password itself is never written in this script, in the CSV or in the repository.
    2. Paste that line in @PasswordHash below, check @AllowedDomains (same value as Account:AllowedEmailDomains).
    3. Put the users in the DATA section (between the BEGIN DATA / END DATA lines).
    4. Run the script as it is: @DryRun = 1 checks everything, lists what WOULD be created and writes nothing.
    5. Set @DryRun = 0 and run it again to load. Take a database backup before.
    6. Run scripts/check-users.sql afterwards: it must return no row.
  The application does not have to be stopped.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

------------------------------------------------------------------------------------------------------------------
-- 1. SETTINGS
------------------------------------------------------------------------------------------------------------------
DECLARE @PasswordHash   nvarchar(max) = N'<HASH_A_RENSEIGNER>';      -- output of: ged_banque.exe --hash-password
DECLARE @AllowedDomains nvarchar(max) = N'africagoldenbank.com';     -- comma separated; empty = no restriction
DECLARE @SkipExisting   bit           = 0;                           -- 1 = lines whose e-mail already has an account are skipped (listed) instead of refusing the load
DECLARE @DryRun         bit           = 1;                           -- 1 = check and report only; 0 = write
DECLARE @DefaultPasswordValidityDays int = 7;                        -- the default password stops opening the account after this many days (1 to 365)

------------------------------------------------------------------------------------------------------------------
-- 2. DATA  (one line per person; RoleName NULL = AgentBancaire; Matricule NULL = generated EMP-NNNN)
------------------------------------------------------------------------------------------------------------------
CREATE TABLE #Import
(
    Line          int IDENTITY(1, 1) NOT NULL PRIMARY KEY,
    LastName      nvarchar(400)  NULL,
    FirstName     nvarchar(400)  NULL,
    Email         nvarchar(400)  NULL,
    DirectionCode nvarchar(100)  NULL,
    RoleName      nvarchar(100)  NULL,
    Matricule     nvarchar(1000) NULL,
    DirectionId   uniqueidentifier NULL,
    RoleId        nvarchar(450)  NULL,
    UserId        nvarchar(450)  NULL,
    EmployeId     uniqueidentifier NULL
);

-- BEGIN DATA
-- INSERT INTO #Import (LastName, FirstName, Email, DirectionCode, RoleName, Matricule) VALUES
--     (N'Dupont', N'Jean',  N'jean.dupont@africagoldenbank.com',  N'AUD',    NULL,       NULL),
--     (N'Martin', N'Awa',   N'awa.martin@africagoldenbank.com',   N'COMPTA', N'Editeur', N'BQ-00123'),
--     (N'Ngono',  N'Paul',  N'paul.ngono@africagoldenbank.com',   N'DCH',    N'RH',      NULL);
-- END DATA

------------------------------------------------------------------------------------------------------------------
-- 3. CHECKS AND LOAD (one transaction)
------------------------------------------------------------------------------------------------------------------
CREATE TABLE #Problems (Line int NULL, Problem nvarchar(500) NOT NULL);

BEGIN TRANSACTION;

-- The same lock as the application's matricule numbering: a user created on the site meanwhile cannot take the same number.
DECLARE @LockResult int;
EXEC @LockResult = sp_getapplock @Resource = N'matricule-number', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000;
IF @LockResult < 0
    THROW 50010, N'Le verrou de numérotation des matricules est indisponible : réessayez dans quelques instants.', 1;

-- Normalise what was typed.
UPDATE #Import SET
    LastName      = LTRIM(RTRIM(LastName)),
    FirstName     = LTRIM(RTRIM(FirstName)),
    Email         = LOWER(LTRIM(RTRIM(Email))),
    DirectionCode = UPPER(LTRIM(RTRIM(DirectionCode))),
    RoleName      = NULLIF(LTRIM(RTRIM(RoleName)), N''),
    Matricule     = NULLIF(LTRIM(RTRIM(Matricule)), N'');
UPDATE #Import SET RoleName = N'AgentBancaire' WHERE RoleName IS NULL;

-- Role and direction are looked up by name / code (the roles are created by the application at its first start).
UPDATE i SET RoleName = r.Name, RoleId = r.Id
FROM #Import i JOIN AspNetRoles r ON r.NormalizedName = UPPER(i.RoleName);
UPDATE i SET DirectionId = d.Id
FROM #Import i JOIN Directions d ON UPPER(d.Code) = i.DirectionCode;

-- Lines whose account already exists: skipped and listed, or refused below.
IF @SkipExisting = 1
BEGIN
    SELECT i.Line AS [Ligne], i.Email AS [Adresse], N'ignorée : un compte existe déjà' AS [Remarque]
    FROM #Import i
    WHERE EXISTS (SELECT 1 FROM AspNetUsers u WHERE u.NormalizedEmail = UPPER(i.Email) OR u.NormalizedUserName = UPPER(i.Email));

    DELETE i FROM #Import i
    WHERE EXISTS (SELECT 1 FROM AspNetUsers u WHERE u.NormalizedEmail = UPPER(i.Email) OR u.NormalizedUserName = UPPER(i.Email));
END;

IF NOT EXISTS (SELECT 1 FROM #Import)
    INSERT #Problems (Line, Problem) VALUES (NULL, N'Aucune ligne à charger.');

IF @PasswordHash IS NULL OR @PasswordHash LIKE N'<%' OR @PasswordHash NOT LIKE N'AQAAAA%' OR LEN(@PasswordHash) < 60
    INSERT #Problems (Line, Problem) VALUES (NULL,
        N'Hash du mot de passe absent ou invalide : le produire avec « ged_banque.exe --hash-password » et le coller dans @PasswordHash.');

IF @DefaultPasswordValidityDays IS NULL OR @DefaultPasswordValidityDays NOT BETWEEN 1 AND 365
    INSERT #Problems (Line, Problem) VALUES (NULL, N'@DefaultPasswordValidityDays doit être compris entre 1 et 365.');

IF NOT EXISTS (SELECT 1 FROM AspNetRoles WHERE NormalizedName = N'AGENTBANCAIRE')
    INSERT #Problems (Line, Problem) VALUES (NULL, N'Les rôles n''existent pas encore : démarrer l''application une première fois.');

INSERT #Problems (Line, Problem)
SELECT Line, N'Nom ou prénom absent.' FROM #Import WHERE ISNULL(LastName, N'') = N'' OR ISNULL(FirstName, N'') = N'';

INSERT #Problems (Line, Problem)
SELECT Line, N'Nom ou prénom trop long (200 caractères au plus).' FROM #Import WHERE LEN(LastName) > 200 OR LEN(FirstName) > 200;

INSERT #Problems (Line, Problem)
SELECT Line, N'Adresse e-mail absente.' FROM #Import WHERE ISNULL(Email, N'') = N'';

-- A plain address: lower case letters, digits and . _ + - around ONE @, a dot in the domain (binary collation: strict ASCII ranges;
-- the hyphen comes first in the set, anywhere else T-SQL reads it as the start of a range).
INSERT #Problems (Line, Problem)
SELECT Line, N'Adresse e-mail invalide : ' + Email
FROM #Import
WHERE Email <> N'' AND
(
       LEN(Email) > 254
    OR Email COLLATE Latin1_General_BIN LIKE N'%[^-a-z0-9.@_+]%'
    OR LEN(Email) - LEN(REPLACE(Email, N'@', N'')) <> 1
    OR LEFT(Email, 1) IN (N'@', N'.') OR RIGHT(Email, 1) = N'.'
    OR Email LIKE N'%..%' OR Email LIKE N'%@.%' OR Email LIKE N'%.@%' OR Email LIKE N'%@'
    OR CHARINDEX(N'.', SUBSTRING(Email, CHARINDEX(N'@', Email) + 1, 400)) = 0
);

IF LTRIM(RTRIM(@AllowedDomains)) <> N''
    INSERT #Problems (Line, Problem)
    SELECT Line, N'Domaine non autorisé : ' + SUBSTRING(Email, CHARINDEX(N'@', Email) + 1, 400)
    FROM #Import i
    WHERE Email LIKE N'%@%' AND NOT EXISTS
    (
        SELECT 1 FROM STRING_SPLIT(@AllowedDomains, N',') s
        WHERE LTRIM(RTRIM(REPLACE(s.value, N'@', N''))) = SUBSTRING(i.Email, CHARINDEX(N'@', i.Email) + 1, 400)
    );

INSERT #Problems (Line, Problem)
SELECT Line, N'Adresse en double dans les données : ' + Email
FROM #Import WHERE Email <> N'' AND Email IN (SELECT Email FROM #Import GROUP BY Email HAVING COUNT(*) > 1);

INSERT #Problems (Line, Problem)
SELECT i.Line, N'Un compte existe déjà pour : ' + i.Email
FROM #Import i
WHERE i.Email <> N'' AND EXISTS (SELECT 1 FROM AspNetUsers u WHERE u.NormalizedEmail = UPPER(i.Email) OR u.NormalizedUserName = UPPER(i.Email));

INSERT #Problems (Line, Problem)
SELECT Line, N'Direction inconnue : ' + ISNULL(DirectionCode, N'(vide)') FROM #Import WHERE DirectionId IS NULL;

INSERT #Problems (Line, Problem)
SELECT Line, N'Rôle inconnu : ' + RoleName FROM #Import WHERE RoleId IS NULL;

INSERT #Problems (Line, Problem)
SELECT Line, N'Rôle non chargeable par ce script (les administrateurs se créent depuis l''application) : ' + RoleName
FROM #Import WHERE RoleName = N'AdministrateurIT';

INSERT #Problems (Line, Problem)
SELECT Line, N'Matricule invalide (lettres, chiffres, . _ / - seulement, 100 caractères au plus) : ' + Matricule
FROM #Import
WHERE Matricule IS NOT NULL AND (LEN(Matricule) > 100 OR Matricule COLLATE Latin1_General_BIN LIKE N'%[^-A-Za-z0-9._/]%');

INSERT #Problems (Line, Problem)
SELECT Line, N'Matricule en double dans les données : ' + Matricule
FROM #Import WHERE Matricule IS NOT NULL AND Matricule IN (SELECT Matricule FROM #Import WHERE Matricule IS NOT NULL GROUP BY Matricule HAVING COUNT(*) > 1);

INSERT #Problems (Line, Problem)
SELECT i.Line, N'Ce matricule existe déjà : ' + i.Matricule
FROM #Import i WHERE i.Matricule IS NOT NULL AND EXISTS (SELECT 1 FROM Employes e WHERE e.Matricule = i.Matricule);

IF EXISTS (SELECT 1 FROM #Problems)
BEGIN
    SELECT Line AS [Ligne], Problem AS [Problème] FROM #Problems ORDER BY Line, Problem;
    DECLARE @ProblemCount int = (SELECT COUNT(*) FROM #Problems);
    DECLARE @Refusal nvarchar(400) = N'Chargement refusé : ' + CAST(@ProblemCount AS nvarchar(10))
        + N' problème(s), listés ci-dessus. Rien n''a été écrit.';
    THROW 50001, @Refusal, 1;
END;

-- Matricules: the line's own when given, otherwise the next EMP-NNNN after the highest one in use (the application does
-- the same: the highest EMP- number plus one, four digits at least). The numbers given by the file count as in use.
DECLARE @LastNumber bigint = ISNULL((
    SELECT MAX(n) FROM
    (
        SELECT TRY_CAST(SUBSTRING(Matricule, 5, 50) AS bigint) AS n FROM Employes WHERE Matricule LIKE N'EMP-%'
        UNION ALL
        SELECT TRY_CAST(SUBSTRING(Matricule, 5, 50) AS bigint) FROM #Import WHERE Matricule LIKE N'EMP-%'
    ) numbers), 0);

;WITH Missing AS (SELECT Line, ROW_NUMBER() OVER (ORDER BY Line) AS Rn FROM #Import WHERE Matricule IS NULL)
UPDATE i SET Matricule = N'EMP-' + FORMAT(@LastNumber + m.Rn, N'D4')
FROM #Import i JOIN Missing m ON m.Line = i.Line;

IF EXISTS (SELECT 1 FROM #Import GROUP BY Matricule HAVING COUNT(*) > 1)
   OR EXISTS (SELECT 1 FROM #Import i JOIN Employes e ON e.Matricule = i.Matricule)
    THROW 50003, N'Numérotation des matricules incohérente : chargement annulé, rien n''a été écrit.', 1;

UPDATE #Import SET UserId = LOWER(CONVERT(nvarchar(36), NEWID())), EmployeId = NEWID();

-- The application stores local time (West Central Africa), whatever the time zone of the database server.
DECLARE @Now datetime2(7) = CAST(SYSDATETIMEOFFSET() AT TIME ZONE N'W. Central Africa Standard Time' AS datetime2(7));

INSERT INTO AspNetUsers
    (Id, UserName, NormalizedUserName, Email, NormalizedEmail, EmailConfirmed, PasswordHash, SecurityStamp, ConcurrencyStamp,
     PhoneNumber, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnd, LockoutEnabled, AccessFailedCount, EstActif, EmailChangedAt,
     MustChangePassword, SetupLinkExpiresAt, SetupLinkIssuedAt, SetupLinkTokenHash, SetupLinkUsedAt, LockoutCount,
     InitialPasswordExpiresAt, InitialPasswordHash)
SELECT
    UserId, Email, UPPER(Email), Email, UPPER(Email), 1, @PasswordHash,
    REPLACE(CONVERT(nvarchar(36), NEWID()), N'-', N''), LOWER(CONVERT(nvarchar(36), NEWID())),
    NULL, 0, 0, NULL, 1, 0, 1, NULL,
    1, NULL, NULL, NULL, NULL, 0,
    DATEADD(DAY, @DefaultPasswordValidityDays, @Now), @PasswordHash
FROM #Import;

INSERT INTO AspNetUserRoles (UserId, RoleId) SELECT UserId, RoleId FROM #Import;

INSERT INTO Employes (Id, Matricule, Nom, Prenom, UtilisateurId, DirectionId, CreeParEmployeId, DateCreation, DateDerniereMAJ)
SELECT EmployeId, Matricule, LastName, FirstName, UserId, DirectionId, NULL, @Now, NULL FROM #Import;

DECLARE @Created int = (SELECT COUNT(*) FROM #Import);

-- AuditLogs.TypeAction 18 = AccountCreated, Resultat 0 = success (the application's enums).
INSERT INTO AuditLogs (Id, DateHeure, EmployeId, Acteur, TypeAction, DocumentId, Cible, Details, Resultat, DateCreation, DateDerniereMAJ)
VALUES (NEWID(), @Now, NULL, N'Chargement SQL initial', 18, NULL, N'Chargement initial des utilisateurs',
        CAST(@Created AS nvarchar(10)) + N' compte(s) créé(s) par scripts/load-users.sql (mot de passe par défaut à changer à la première connexion).',
        0, @Now, NULL);

-- Final control, still inside the transaction: every line has exactly its account, its employee record and its role.
IF (SELECT COUNT(*) FROM AspNetUsers u JOIN #Import i ON i.UserId = u.Id) <> @Created
   OR (SELECT COUNT(*) FROM Employes e JOIN #Import i ON i.EmployeId = e.Id AND e.UtilisateurId = i.UserId) <> @Created
   OR (SELECT COUNT(*) FROM AspNetUserRoles r JOIN #Import i ON i.UserId = r.UserId AND i.RoleId = r.RoleId) <> @Created
    THROW 50002, N'Contrôle final en échec : chargement annulé, rien n''a été écrit.', 1;

SELECT i.Line AS [Ligne], i.Email AS [Adresse], i.Matricule AS [Matricule], i.RoleName AS [Rôle], i.DirectionCode AS [Direction]
FROM #Import i ORDER BY i.Line;

IF @DryRun = 1
BEGIN
    ROLLBACK TRANSACTION;
    PRINT N'SIMULATION terminée : ' + CAST(@Created AS nvarchar(10)) + N' compte(s) seraient créés. Rien n''a été écrit. Passer @DryRun à 0 pour charger.';
END
ELSE
BEGIN
    COMMIT TRANSACTION;
    PRINT N'CHARGEMENT terminé : ' + CAST(@Created AS nvarchar(10)) + N' compte(s) créé(s). Lancer scripts/check-users.sql : il ne doit renvoyer aucune ligne.';
END;
