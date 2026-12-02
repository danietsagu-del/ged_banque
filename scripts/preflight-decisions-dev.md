# Contrôle préalable — décisions provisoires de développement

## Dérogation au plan (2026-11-08)

Le plan (étape 0.7) fait de l'exécution du rapport `scripts/preflight.sql` sur la **copie anonymisée de la production**
la condition d'entrée de 1.1, 1.4, 1.6, 1.7, 1.9 et 1.13.

L'application est encore en développement et la banque n'a pas livré de copie. Décision du responsable du projet :
**le développement continue avec des données fictives** (`tests/ged_banque.Tests/Infrastructure/LegacyDataSeeder.cs`), qui
contiennent un exemple de chaque catégorie du rapport.

Cette dérogation est **provisoire** :

- les décisions ci-dessous sont celles que **le code applique** ; elles ne remplacent pas la décision du métier sur des
  données réelles ;
- **avant toute mise en production**, le rapport doit être exécuté sur une vraie copie et chaque ligne trouvée doit recevoir
  une décision écrite dans `scripts/preflight-remedies.md` (critère de sortie n° 2 du plan) ;
- chaque migration qui ajoute une contrainte contient son propre contrôle préalable (`THROW` lisible) : elle s'arrête
  sans rien modifier plutôt que de corrompre ou tronquer des données réelles.

## Décisions appliquées par le code

| Code | Ce que fait le code (ou fera, à l'élément indiqué) | Élément | État |
|---|---|---|---|
| `RESTRICTED_NO_DIRECTION` | Un document restreint sans direction autorisée n'est visible que des administrateurs | 1.1 | **fait** (testé : matrice) |
| `USER_WITHOUT_EMPLOYE` | Un utilisateur sans `Employe` est refusé partout | 1.1 | **fait** (testé : matrice, HTTP) |
| `ADMIN_WITHOUT_EMPLOYE` | Le seed répare l'admin initial ; un autre admin sans `Employe` est signalé et doit être corrigé | 0.3 / 1.1 | **fait** (création refusée avec message ; lecture autorisée) |
| `DUPLICATE_EMAIL` | La migration d'unicité de 1.4 s'arrête avec un message lisible tant que des doublons existent | 1.4 | **fait** (migration testée) |
| `NORMALIZED_EMAIL_MISMATCH` | Même contrôle préalable dans la migration de 1.4 | 1.4 | **fait** (migration testée) |
| `EMAIL_OUTSIDE_ALLOWED_DOMAINS` | Refusé à la création et à la modification ; les comptes existants sont signalés | 1.5 | à faire |
| `ACCEPTED_WITHOUT_DATES` | Invalides dès 1.1 ; réparées par la migration de 1.9 (échéance recalculée, sinon révoquées) | 1.1 / 1.9 | invalides : **fait** en 1.1 (testé) ; réparation : à faire en 1.9 |
| `VERSION_PATH_OUTSIDE_SPACES`, `ZIP_PATH_OUTSIDE_SPACES`, `TEMP_PATH_OUTSIDE_SPACES` | Outil de migration des chemins de 1.6, exécuté sur la copie d'abord | 1.6 | à faire |
| `REFERENCE_NOT_WHITELISTED` | Conservées ; assainies à chaque construction d'un nom de fichier ou d'entrée ZIP | 1.6 | à faire |
| `AUDIT_TOO_LONG` | La migration `AddAuditLogMaxLengths` refuse de s'exécuter plutôt que tronquer (testée) | 1.pre | **fait** |
| `ARCHIVED_*` | Remplissage de `ArchivedVia` ; un ZIP périmé est signalé, jamais utilisé | 2.1 | à faire |
| `IMPORTED_DOCUMENTS` | Restent visibles par tous (Q8) ; la liste est remise à la banque | 1.7 | à faire |
