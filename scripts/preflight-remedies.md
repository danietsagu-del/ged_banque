# Contrôle préalable des données existantes — remèdes et décisions

Élément 0.7 du plan de mise en production. Le rapport `scripts/preflight.sql` est **en lecture seule** : il
s'exécute sur la **copie anonymisée** de la base de production (livrée par la banque, élément 0.6) et ne modifie rien.

## Mode d'emploi

1. Exécuter `scripts/preflight.sql` sur la copie (SSMS, ou `sqlcmd -S <serveur> -d <base> -E -i scripts/preflight.sql`).
2. Le premier résultat est le **résumé** : une ligne par catégorie, avec le nombre de lignes trouvées. Une catégorie à `0` n'appelle aucune décision.
3. Le second résultat liste jusqu'à 100 identifiants par catégorie (jamais de contenu de document).
4. Pour **chaque catégorie à plus de 0**, remplir la colonne « Décision écrite » ci-dessous (date, nom, choix), puis conserver ce fichier rempli avec le rapport.
5. Le critère de l'élément 0.7 est atteint quand **chaque ligne a une décision écrite** : soit corrigée maintenant, soit corrigée par l'élément indiqué.

**Condition d'entrée** : 0.7 doit être terminé avant de commencer 1.1, 1.4, 1.6, 1.7, 1.9 et 1.13.

## Catégories

| Code | Ce que le rapport trouve | Conséquence si on ne fait rien | Remède habituel | Qui décide | Bloque | Décision écrite (date, nom, choix) |
|---|---|---|---|---|---|---|
| `RESTRICTED_NO_DIRECTION` | Documents restreints (non visibles par tous) sans aucune direction autorisée | Après 1.1, visibles des seuls administrateurs | Autoriser au moins une direction, ou rendre le document visible par tous | Responsable métier | 1.1 | |
| `USER_WITHOUT_EMPLOYE` | Comptes Identity sans ligne `Employe` | Refusés partout après 1.1 | Créer l'`Employe` (matricule, direction) ou désactiver le compte | Administrateur IT | 1.1 | |
| `ADMIN_WITHOUT_EMPLOYE` | Administrateurs sans `Employe` | Ne peuvent pas traiter les demandes d'accès | Créer l'`Employe` maintenant (le seed ne répare que l'admin initial) | Administrateur IT | 1.1 | |
| `DUPLICATE_EMAIL` | Adresses utilisées par plusieurs comptes (sans tenir compte de la casse) | La migration d'unicité de 1.4 s'arrête avec une erreur | Fusionner ou désactiver les doublons | Administrateur IT | 1.4 | |
| `NORMALIZED_EMAIL_MISMATCH` | `NormalizedEmail` différent de `UPPER(Email)` | L'index unique de 1.4 serait faux | Recalculer `NormalizedEmail` (`UserManager.UpdateNormalizedEmailAsync`) | Administrateur IT | 1.4 | |
| `EMAIL_OUTSIDE_ALLOWED_DOMAINS` | Comptes dont le domaine n'est pas dans la liste autorisée | Refusés par les règles de création et de modification (1.5) | Remplacer par l'adresse bancaire, ou désactiver | Responsable sécurité | 1.5 | |
| `ACCEPTED_WITHOUT_DATES` | Demandes acceptées sans date de mise à disposition ou d'expiration | Considérées invalides dès 1.1 | Réparées par 1.9 : expiration = traitement + durée si dans la fenêtre, sinon révoquées | Responsable métier | 1.9 | |
| `VERSION_PATH_OUTSIDE_SPACES` | Fichiers de versions hors `document/` et `archive/` | Refusés par le confinement des chemins (1.6) | Outil de migration de 1.6 (déplacement + mise à jour), d'abord sur la copie | Administrateur IT | 1.6 | |
| `ZIP_PATH_OUTSIDE_SPACES` | ZIP d'archives hors `archive/` | Idem | Même outil | Administrateur IT | 1.6 | |
| `TEMP_PATH_OUTSIDE_SPACES` | Copies temporaires hors `temporaire/` | Idem | Même outil, ou purge si la demande n'est plus valide | Administrateur IT | 1.6 | |
| `REFERENCE_NOT_WHITELISTED` | Références ne respectant pas `[A-Za-z0-9][A-Za-z0-9._-]{0,49}` | Aucune : elles sont **conservées** (identifiants légaux) | Assainies chaque fois qu'elles servent à construire un nom de fichier ou d'entrée ZIP | Responsable métier | 1.6 | |
| `AUDIT_TOO_LONG` | Lignes d'audit dépassant les longueurs prévues | Aucune : **jamais tronquées** ; la longueur de colonne choisie est ≥ au maximum existant | Valider la longueur retenue avec le DPO | DPO / responsable sécurité | 1.pre | |
| `ARCHIVED_WITH_ZIP` | Documents archivés présents dans un ZIP | Information | Deviendront `ArchivedVia = Mass` | Administrateur IT | 2.1 | |
| `ARCHIVED_WITHOUT_ZIP` | Documents archivés sans entrée ZIP | Information | Deviendront `Single` ou `Import` ; aucun ZIP attendu | Administrateur IT | 2.1 | |
| `ARCHIVED_SINGLE_AFTER_MASS` | Documents ré-archivés seuls après un archivage de masse (entrée ZIP périmée) | Information | `Single` avec avertissement « ZIP périmé » ; l'ancienne entrée n'est jamais utilisée | Administrateur IT | 2.1 | |
| `IMPORTED_DOCUMENTS` | Documents importés (`EstImporte`) | Information (Q8) | Restent visibles par tous ; la liste détaillée est remise à la banque pour classement | Responsable métier | 1.7 | |

## Réglages du script

En tête de `scripts/preflight.sql` :

- `@AllowedDomains` : domaines de courriel acceptés (par défaut `africagoldenbank.com`) ; doit refléter `Account:AllowedEmailDomains`.
- `@MaxActeur`, `@MaxCible`, `@MaxDetails` : longueurs prévues pour l'audit (256, 256, 4000).

## Vérification du script

Le script est testé automatiquement (`PreflightScriptTests`) : base propre → toutes les catégories à 0 ; base avec un cas de chaque catégorie → chacune détectée ; le rapport ne modifie aucune donnée.
