/*
  check-users.sql  -  read-only control of the accounts. FIRST result: ONE ROW PER PROBLEM, no row when everything is sound.
  SECOND result (information, not a problem): the accounts still on the default password of the first load, with the date
  it stops opening the account ("expiré" = an administrator must send a link).
  Run it after scripts/load-users.sql (or after any manual change of the account tables). It writes nothing.
*/
SET NOCOUNT ON;

SELECT Problem, Detail FROM
(
    -- A usable account (not an administrator, who may exist without an employee record) needs its employee record.
    SELECT N'Compte sans fiche employé' AS Problem, u.Email AS Detail
    FROM AspNetUsers u
    WHERE NOT EXISTS (SELECT 1 FROM Employes e WHERE e.UtilisateurId = u.Id)
      AND NOT EXISTS (SELECT 1 FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId
                      WHERE ur.UserId = u.Id AND r.NormalizedName = N'ADMINISTRATEURIT')

    UNION ALL
    SELECT N'Compte sans rôle', u.Email FROM AspNetUsers u
    WHERE NOT EXISTS (SELECT 1 FROM AspNetUserRoles ur WHERE ur.UserId = u.Id)

    UNION ALL
    SELECT N'Compte avec plusieurs rôles', u.Email FROM AspNetUsers u
    WHERE (SELECT COUNT(*) FROM AspNetUserRoles ur WHERE ur.UserId = u.Id) > 1

    UNION ALL
    SELECT N'Champs normalisés incohérents (NormalizedUserName / NormalizedEmail)', u.Email FROM AspNetUsers u
    WHERE u.NormalizedUserName COLLATE Latin1_General_BIN <> UPPER(u.UserName) COLLATE Latin1_General_BIN
       OR u.NormalizedEmail COLLATE Latin1_General_BIN <> UPPER(u.Email) COLLATE Latin1_General_BIN
       OR u.NormalizedUserName IS NULL OR u.NormalizedEmail IS NULL

    UNION ALL
    SELECT N'Cachet de sécurité ou cachet de concurrence absent', u.Email FROM AspNetUsers u
    WHERE ISNULL(u.SecurityStamp, N'') = N'' OR ISNULL(u.ConcurrencyStamp, N'') = N''

    UNION ALL
    SELECT N'Hash de mot de passe invalide (format Identity attendu)', u.Email FROM AspNetUsers u
    WHERE u.PasswordHash IS NOT NULL AND (u.PasswordHash NOT LIKE N'AQAAAA%' OR LEN(u.PasswordHash) < 60)

    UNION ALL
    SELECT N'Matricule vide ou avec des espaces', e.Matricule FROM Employes e
    WHERE LTRIM(RTRIM(e.Matricule)) = N'' OR e.Matricule <> LTRIM(RTRIM(e.Matricule))
) problems
ORDER BY Problem, Detail;

DECLARE @Now datetime2(7) = CAST(SYSDATETIMEOFFSET() AT TIME ZONE N'W. Central Africa Standard Time' AS datetime2(7));

SELECT u.Email AS [Compte],
       CASE WHEN u.InitialPasswordExpiresAt <= @Now THEN N'expiré : envoyer un lien'
            ELSE N'valable jusqu''au ' + CONVERT(nvarchar(16), u.InitialPasswordExpiresAt, 120) END AS [Mot de passe initial]
FROM AspNetUsers u
WHERE u.InitialPasswordExpiresAt IS NOT NULL
ORDER BY u.InitialPasswordExpiresAt, u.Email;
