# Déploiement et exploitation de ged_banque (IIS, un seul serveur)

Ce document est la **liste de contrôle** de l'exploitation. Chaque procédure doit pouvoir être déroulée sans le développeur
(plan, étape 3.8). Les durées cibles sont à confirmer sur le staging.

Fiches à faire signer par l'exploitation : `docs/fiches-exploitation.md`. État par rapport aux critères de sortie : `docs/criteres-sortie.md`.

## 1. Prérequis

- Windows Server + IIS, **.NET 10 Hosting Bundle**, module Application Initialization.
- Compte de service **gMSA** avec : Modify sur le partage de fichiers, le dossier des clés Data Protection, le dossier des
  journaux et le dossier d'analyse antivirus ; droit « Ouvrir une session en tant que tâche » ; droit d'exécuter `MpCmdRun.exe`.
- Login SQL (authentification Windows du gMSA) : `db_datareader`, `db_datawriter`, et `DENY UPDATE, DELETE` sur `AuditLogs`,
  `AnomaliesLog`. `READ_COMMITTED_SNAPSHOT` activé sur la base.
- Source Event Log : `New-EventLog -LogName Application -Source ged_banque`.
- Fuseau W. Central Africa, horloge synchronisée (NTP).
- Variables du pool (jamais dans un fichier du dépôt) : `ASPNETCORE_ENVIRONMENT=Production`, mot de passe SMTP,
  `ASPNETCORE_TEMP` sur le disque local.

### 1.1 Configuration IIS (plan 3.7)

- Appliquer : `scripts/iis/configure-iis.ps1 -SiteName ged_banque -AppPoolName ged_banque -TempPath D:\GedBanque\temp -ServiceAccount 'DOMAINE\gged$'`
  (idempotent). Il règle le pool (*No Managed Code*, 64 bits, `AlwaysRunning`, `idleTimeout=0`, `disallowOverlappingRotation=true`,
  recyclage périodique désactivé), `preloadEnabled`, les journaux W3C **sans** `cs-uri-query`, les variables du pool
  (`ASPNETCORE_ENVIRONMENT=Production`, `ASPNETCORE_TEMP` sur un disque local autre que C:) et le fuseau W. Central Africa.
- Vérifier : `scripts/iis/check-iis.ps1 -SiteName ged_banque -BaseUrl https://<site> [-RestartTest]` (lecture seule, code de sortie 0 = tout est bon).
  Il contrôle le pool, le site, `web.config`, les journaux, le fuseau, la synchronisation NTP (écart < 5 min : au-delà Kerberos vers SQL et SMB
  cassent), `/sante/vivant` et `/sante/pret`, et avec `-RestartTest` que l'application revient prête seule après un recyclage du pool.
- `web.config` (livré avec l'application) : hébergement `inprocess`, `shutdownTimeLimit=30` (l'application s'arrête d'elle-même en 25 s),
  `maxAllowedContentLength=110000000`, page française pour l'erreur IIS 404.13, journal stdout désactivé.
- Ce script n'a pas pu être exécuté sur le poste de développement (IIS absent) : son premier passage réel est celui du staging.

## 2. Réglages obligatoires en production

L'application **refuse de démarrer** si l'un d'eux manque (voir `appsettings.json`, clés `_Commentaire`) :
`StockageFichiers:CheminRacine`, `ImportationHistorique:CheminRacineFichiers`, `DataProtection:KeysPath` (disque local),
`Audit:MirrorFolder` (hors base), `Email:PublicBaseUrl`, `Account:AllowedEmailDomains`, `Security:AlertEmail`,
`Security:AdminNetworkRestriction=Enforced` + `Security:AdminAllowedNetworks` (le deuxième facteur n'est plus exigé : `Security:AdminMfaRequired` et `Security:HumanResourcesMfaRequired` valent `false`, `true` le réactive),
`Network:ProxyMode` (+ `KnownProxies` si `Proxied`), `Antivirus:Enabled=true`, `Database:ApplyMigrationsOnStartup=false`.

Le deuxième facteur n'étant plus exigé, **le réseau est la barrière principale des administrateurs** : le démarrage refuse toute plage de
`Security:AdminAllowedNetworks` plus large qu'un **/16** (IPv4) ou un **/48** (IPv6) — donc `0.0.0.0/0` — et écrit un avertissement à chaque
démarrage tant que `Security:AdminMfaRequired` vaut `false`. Complément : `Security:AdminAccountMaxFailuresPerHour` (20 par défaut) bloque
une heure un compte administrateur visé par des essais répartis sur plusieurs postes, en plus de la limite par adresse. **Décision à faire
signer par la sécurité** (voir `docs/criteres-sortie.md`).

Le réseau d'un administrateur est vérifié **à chaque requête**, pas seulement à la connexion : une session administrateur utilisée hors de
`Security:AdminAllowedNetworks` ferme toutes les sessions du compte (ligne d'audit « Session administrateur refusée »). Lister donc **toutes** les
plages d'où les administrateurs travaillent, IPv4 **et** IPv6 si les postes ont les deux, ainsi que le VPN : un poste qui passe d'une famille à
l'autre en cours de session serait déconnecté. Les limites de connexion comptent une adresse IPv6 par son réseau **/64** (un poste en possède
un entier) ; l'audit et les alertes gardent l'adresse exacte, sauf la ligne qui regroupe les échecs sur des comptes inconnus,
qui porte le réseau /64.

Autres réglages (valeurs par défaut sûres, mêmes en production) : `Announcements:MaxRecipientsPerDay` (200 destinataires notifiés par jour et
par personne), `Announcements:AllowExternalRecipients` (false : une notification par mail ne part qu'aux adresses des domaines de la
banque ; true : toute adresse, comptée dans l'audit ; décision de la banque), `Email:MaxTentatives` (8 essais espacés de 2, 4, 8, 16, 32 puis 60 minutes : environ 3 heures de panne du relais supportées),
`Email:ConservationTermineesMois` (12 : les courriels terminés qui ne dépendent d'aucune notification sont supprimés au-delà).

### 2.1 Fichier de configuration et secrets

- `appsettings.Production.json` (livré avec l'application) est un **modèle non secret**. Chaque valeur `<A_RENSEIGNER>` doit être
  remplacée ; tant qu'il en reste une, le site refuse de démarrer et le journal (fichier `startup-*.json` + Event Log) nomme la clé.
  `Network:ProxyMode` est volontairement `null` : à fixer à `Direct` ou `Proxied`. Après la création du premier administrateur,
  retirer la section `Seed` du fichier.
- **Aucune donnée d'exemple en production** (`Seed:ReferenceData=false`, déjà dans le modèle) : ni directions, ni catégories, ni types de
  documents ne sont créés. Seule la direction de rattachement du premier administrateur (`Seed:AdminDirectionCode` et
  `Seed:AdminDirectionName`) est créée, parce qu'un compte doit appartenir à une direction. L'administrateur crée ensuite tout le reste
  depuis le menu Paramétrage.
- Chaîne SQL : authentification Windows du gMSA, `Encrypt=True`, `Application Name=ged_banque`, `ConnectRetryCount` ≥ 1 avec un budget
  total de reconnexion < 100 s ; `TrustServerCertificate` interdit (installer la chaîne de la CA de la banque). Contrôlé au démarrage.
- **Antivirus (Kaspersky)** : `Antivirus:Engine=OnAccess` (déjà dans le modèle de production). Les téléversements sont écrits dans le dossier TEMP du pool
  (`TEMP` et `TMP` = `ASPNETCORE_TEMP`, posés par `configure-iis.ps1`), relus, et la protection en temps réel de Kaspersky les bloque (erreur Windows 225/226,
  accès refusé ou fichier retiré = menace ; le fichier est refusé, une anomalie est enregistrée et la boîte de sécurité alertée). **Au démarrage le fichier
  de test EICAR doit être bloqué** : sinon le site refuse de démarrer (protection inactive ou dossier exclu). Le même test est rejoué toutes les
  `Antivirus:SelfTestIntervalMinutes` (60 par défaut) : s'il échoue, les dépôts sont refusés jusqu'à ce qu'il réussisse de nouveau (voir le tableau des
  pannes). Prévenir l'équipe sécurité : une alerte EICAR par démarrage et par intervalle est normale (et une toutes les 2 minutes
  pendant une panne, le temps que le test réussisse de nouveau). Si la banque préfère la ligne de commande de Kaspersky : `Engine=CommandLine` avec `ScannerExecutable`, `ScannerArguments`
  (`{file}`), `CleanExitCodes` et `ThreatExitCodes` fournis par l'administrateur de l'antivirus (rien n'est deviné ; un autre code refuse le fichier).
- **Import historique** : les fichiers importés depuis le serveur de fichiers passent par la même porte que les téléversements (contenu, conteneur
  Office, antivirus de l'application sur la copie enregistrée) ; l'antivirus du serveur de fichiers de la banque reste utile sur la racine d'import
  (`ImportationHistorique:CheminRacineFichiers`). Aucune jonction ni lien symbolique sous cette racine n'est suivi.
- **Mot de passe SMTP** : uniquement en variable d'environnement du pool d'applications (`Email__MotDePasse`, et `Email__Utilisateur`),
  jamais dans un fichier. Restreindre les ACL de `applicationHost.config` aux administrateurs ; si un secret a été posé en variable
  d'environnement du pool, **purger `C:\inetpub\history`** (IIS y conserve des copies de la configuration).
- **Moindre privilège SQL** : exécuter `scripts/sql-least-privilege.sql` à l'installation puis après chaque bundle de
  migrations (le script est rejouable) (`db_datareader` + `db_datawriter`, et
  `DENY UPDATE, DELETE` sur `AuditLogs` et `AnomaliesLog`). Les migrations passent par le bundle, sous un
  compte privilégié.
- Base ou partage indisponible au démarrage : le site **ne plante pas**, répond « pas prêt » (503, `/sante/*` reste joignable) et
  retente toutes les 30 s jusqu'à ce que la base revienne ; une erreur fatale de démarrage est écrite dans `startup-*.json` et l'Event Log.

## 3. Première installation (checklist)

1. Appliquer les migrations avec le bundle (jamais au démarrage en production) sur une base vide.
2. Renseigner `Seed:AdminEmail`, `Seed:AdminDirectionCode` et `Seed:AdminDirectionName`, démarrer le site (l'administrateur est créé
   **sans mot de passe**, avec sa seule direction ; aucune autre direction, catégorie ni type n'existe).
3. Tâche planifiée (gMSA) : `ged_banque.exe --reset-admin <email> --print-link` ; ouvrir le lien (valable 1 h, usage unique).
4. Choisir le mot de passe et se connecter. (Le deuxième facteur n'est plus exigé ; s'il est réactivé par `Security:AdminMfaRequired=true`,
   enrôler l'application d'authentification et **conserver les codes de récupération**.)
5. Créer un **second** administrateur (il doit y en avoir au moins deux utilisables).
   **Créer ensuite, depuis le menu Paramétrage, les directions, les types de documents (avec leur code de référence, leur espace dédié et
   la gestion par le RH) puis leurs catégories** : le chargement des utilisateurs (§11.1) rattache chaque compte à une direction par son
   code, qui doit donc exister avant.
6. Une fois : `ged_banque.exe --scan-leaked-passwords` (hors heures d'ouverture).
7. Charger les utilisateurs de la banque : procédure du §11.1 (simulation, puis chargement, puis `scripts/check-users.sql`).
8. Contrôler `/sante/vivant` et `/sante/pret`.

## 4. Mise à jour (checklist)

1. `app_offline.htm` dans le dossier du site.
2. Sauvegarde SQL `WITH COPY_ONLY`.
3. Bundle de migrations, construit par la CI (artefact `efbundle`, `-r win-x64`, outil `dotnet-ef` épinglé dans `dotnet-tools.json`),
   lancé avec un compte **privilégié** (jamais le gMSA de l'application) : `efbundle.exe --connection "<chaîne SQL>"`.
   Le site ne migre jamais au démarrage. Échec à mi-chemin : restaurer la sauvegarde (section 6).
   Puis rejouer `scripts/sql-least-privilege.sql` (administrateur SQL, rejouable) : une migration peut créer une table en
   écriture seule, et `/sante/pret` répond 503 « audit » tant que le script ne l'a pas protégée.
   *Première installation uniquement* : `scripts/enable-rcsi.sql` (READ_COMMITTED_SNAPSHOT, `WITH ROLLBACK IMMEDIATE`, hors heures d'ouverture).
4. Pointer le site vers le nouveau dossier de version, retirer `app_offline.htm`.
5. Préchauffage puis `/sante/pret`.
6. **Retour arrière** : dossier précédent + restauration de la sauvegarde, puis section 6.

## 5. Procédure de secours (administrateur bloqué)

`ged_banque.exe --reset-admin <email> [--print-link] [--restore-admin-role]` par la tâche planifiée.
Le compte perd son mot de passe et son authentificateur ; un lien (1 h affiché, ou 24 h par e-mail) est le seul retour.
Les autres administrateurs et `Security:AlertEmail` sont alertés (SMTP direct + file) ; l'événement `BreakGlassUsed` est
audité avec l'utilisateur Windows et écrit dans l'Event Log. Sans `--restore-admin-role`, aucun rôle n'est jamais ajouté.

## 6. Après toute restauration de la base

Le site reste **fermé** (`app_offline.htm`) jusqu'à la fin de la liste :

1. `dotnet ged_banque.dll --check-audit-mirror` : compare la copie d'audit hors base (`Audit:MirrorFolder`) à la base restaurée.
   Code de sortie 5 (copie absente, tronquée ou sans le dernier événement de la base) : **tous les comptes non administrateurs
   sont désactivés** automatiquement ; revue manuelle obligatoire avant d'aller plus loin.
2. `--invalidate-admin-credentials` (supprime mot de passe et MFA de tous les administrateurs) puis `--rotate-stamps`
   (nouveau security stamp pour tous les comptes, liens de mot de passe annulés). Chaque usage est audité avec l'utilisateur Windows.
3. Revoir les événements postérieurs au point de restauration dans le fichier d'audit (comptes, blocages, archivages,
   demandes, imports, versions) et les ré-appliquer.
4. Page **Cohérence** : « Réparer », rattacher les versions perdues, contrôler les empreintes si le partage a été restauré.
5. `--reset-admin <email> --print-link` pour l'administrateur de l'exploitation, puis rouvrir le site.

## 7. Santé et supervision

- `/sante/vivant` : anonyme, sans dépendance (le processus répond).
- `/sante/pret` : réservé à la boucle locale et aux réseaux internes (`Security:AdminAllowedNetworks`) ; ailleurs la page n'existe pas (404).
  Réponse `pret` (200) ou `indisponible : <noms>` (503) avec : `migrations`, `base`, `rcsi` (READ_COMMITTED_SNAPSHOT absent,
  voir `scripts/enable-rcsi.sql`), `partage` (écriture impossible), `capacite` (partage ≥ seuil critique ; le seuil d'avertissement
  n'écrit qu'un avertissement dans le journal), `disque` (< 1 Gio libre sur le dossier temporaire, les clés ou la copie d'audit),
  `courriels` (un courriel non parti depuis plus d'1 h, ou 10 échecs définitifs en 24 h, e-mail actif). Mesures de disque en cache 5 min.
- La page **Supervision** n'a plus de parcours du partage : taille et nombre de fichiers sont mesurés en tâche de fond une fois par nuit
  (02:00) et après chaque démarrage, et la page affiche la date de la mesure.
- À configurer avec le responsable de l'exploitation : la sonde de supervision (appel toutes les minutes, alerte sur 503 ou absence
  de réponse — « SQL arrêté » doit parvenir au responsable en moins de 5 min), et le suivi de l'expiration des certificats (SQL, site).

## 8. Journaux

- Fichiers JSON `ged_banque-AAAAMMJJ.json` dans `Journalisation:Dossier` (un par jour, coupés à `MaxFileSizeMegabytes`, supprimés après
  `RetentionDays`). Dossier local, en **Modify** pour le gMSA, **hors** de la sauvegarde de la base (on s'en sert après une restauration).
- Erreurs aussi dans l'**Event Log** Windows (source `ged_banque`) : créer la source une fois avec `scripts/install-eventlog.ps1`.
- Copie d'audit (`Audit:MirrorFolder`) : autre dossier, autre rétention (≥ chaîne de sauvegarde + 1 mois), sans limite de taille,
  sauvegardée sur un autre volume.
- Jamais dans les journaux (test automatique) : mots de passe, jetons, liens de réinitialisation, contenus de fichiers, corps de courriels ;
  destinataires masqués (`j***@banque.com`), requêtes journalisées sans chaîne de requête. Rétention et ACL à valider avec le DPO
  (loi camerounaise n° 2024/017, secret bancaire).

## 9. Sécurité HTTP

- En-têtes sur toutes les réponses : `X-Content-Type-Options: nosniff`, `Referrer-Policy: same-origin`, `Permissions-Policy` (caméra, micro,
  géolocalisation… interdits), `X-Frame-Options: SAMEORIGIN` (l'aperçu PDF est affiché dans un cadre du site lui-même).
- **CSP** (pages HTML seulement) : `default-src 'self'; script-src 'self' 'nonce-…'; style-src 'self' 'unsafe-inline'; img-src 'self' data:;
  worker-src 'self' (le travailleur de pdf.js de la visionneuse) ; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'`. Réglage `Security:ContentSecurityPolicy` :
  `ReportOnly` (défaut : rien n'est bloqué, les violations arrivent sur `/csp-report` et sont journalisées en avertissement
  « CSP violation … ») puis `Enforce`. **Passage à `Enforce`** : après une recette sur staging sans aucune violation journalisée,
  en parcourant TOUTES les pages (dont l'aperçu d'un PDF dans Edge, la page Supervision et ses graphiques, la création de document,
  l'import, l'archivage en masse, la connexion, et l'enrôlement MFA si le deuxième facteur est activé).
  Le contrôle peut être fait par un vrai navigateur : `scripts/browser-check/` (Edge piloté par Playwright ; voir l'en-tête de `check.mjs`).
  Il a été exécuté en développement avec la CSP en `Enforce` : 19 vérifications sans aucune violation (aperçu PDF compris).
  À refaire sur staging, avec le certificat et le proxy réels.
- **HSTS** : `Security:HstsEnabled` (faux par défaut). À activer seulement quand le certificat interne est approuvé sur tous les postes :
  un navigateur qui a reçu l'en-tête refuse le site un an si le certificat n'est plus approuvé.
- Aucune ressource externe : la police Inter et Chart.js (page Supervision seulement) sont servis par le site.

## 10. Cohérence des fichiers et empreintes (plan 2.1)

- **Empreintes des lignes existantes** : `dotnet ged_banque.dll --fill-file-hashes [--dry-run]` (tâche planifiée, minimal host). À lancer
  d'abord sur la **copie** de la base de production (avec `--dry-run` pour voir), puis en production. Il ne fait que LIRE les fichiers ;
  un fichier absent ou illisible laisse sa ligne intacte et est listé. Relancer sans risque (idempotent).
- **Page Supervision > Cohérence** (administrateur) : inventaire complet par pages de 50. *Versions à problème* (fichier absent, vide, de taille
  anormale, chemin périmé → « Réparer », qui ne corrige que le chemin enregistré), *versions perdues* (fichier d'un document existant sans version :
  « Rattacher » avec un numéro saisi, version historique jamais active), *orphelins de création* (« Mettre en quarantaine » : déplacement dans `quarantaine/`,
  jamais de suppression), « Contrôler toutes les empreintes ». À parcourir après toute restauration de la base ou du partage.
- **Scan nocturne** (03:00, `BackgroundServices:StorageScanEnabled`) : lecture seule. Il enregistre chaque constat en anomalie ouverte (une fois),
  contrôle un trentième des empreintes (tout le stock en 30 jours) et balaie `temporaire/` (fichiers de plus de 24 h, sauf la copie d'une demande valide).
- Un téléchargement ou un aperçu qui trouve le fichier dans l'espace voisin (`document/` <-> `archive/`) le sert et enregistre une anomalie ; un fichier
  vide ou de taille différente de celle enregistrée est refusé (404) et signalé. Une copie extraite d'un ZIP dont l'empreinte diffère n'est jamais remise :
  repli sur la version active dans `archive/`.

## 11. Outils de données (copie de production d'abord, puis production)

- `--fill-file-hashes [--dry-run]` : empreintes SHA-256 et tailles des lignes existantes (section précédente).
- `--migrate-stored-paths [--dry-run]` (plan 1.6) : versions et ZIP dont le chemin enregistré est absolu ou hors de `document/`/`archive/` sont
  **copiés** dans le bon espace, la copie est vérifiée contre l'empreinte de la source, puis la ligne est mise à jour. L'original n'est jamais
  déplacé ni supprimé (à nettoyer à la main après contrôle de la page Cohérence). Fichier absent : ligne laissée intacte et listée.
- `--requeue-failed-emails [--since aaaa-mm-jj] [--dry-run]` : remet en file les **notifications par mail** définitivement en échec (relais en
  panne plus longtemps que la fenêtre de réessai), avec leur texte conservé ; par défaut les 7 derniers jours. Un courriel dont le document est
  bloqué, archivé ou inactif n'est pas remis. Les autres courriels en échec (liens de mot de passe, alertes) ont perdu leur contenu : ils sont
  seulement comptés.
- Disposition du partage : `document/`, `archive/`, `temporaire/` (et `quarantaine/`) doivent être de vrais dossiers du même partage : un lien
  (jonction, lien symbolique, lien DFS) est refusé (`/sante/pret` répond `emplacements`, et le démarrage le journalise en critique).
- Chaîne SQL : `MultipleActiveResultSets` doit rester **désactivé** en production (refusé au démarrage) : MARS désactive les points de
  sauvegarde d'EF. La suite de tests tourne sans MARS.

### 11.1 Chargement initial des utilisateurs (par INSERT)

Premier chargement des utilisateurs de la banque, **un seul mot de passe par défaut pour tous**. Ce mot de passe **n'ouvre aucune session** : à la
première connexion, l'application envoie à l'adresse du compte le lien de définition du mot de passe (24 h), et seul le titulaire de la boîte
peut terminer. Un collègue qui connaît le mot de passe commun ne peut donc pas ouvrir un compte qui n'est pas le sien. Pas de nouvel envoi si
un lien parti il y a moins de 15 minutes est encore valable. Il faut donc que la file des e-mails fonctionne **avant** de communiquer le mot de passe
par défaut (`Email:Actif` est de toute façon obligatoire hors Development). En Development sans e-mail, l'ancien comportement reste : le compte
est marqué « doit changer son mot de passe » et toute page y renvoie tant que ce n'est pas fait.

1. **Hash du mot de passe par défaut** (sur le serveur de l'application, dans son dossier, avec la même configuration que le site) :
   `set GED_DEFAULT_PASSWORD=<mot de passe par défaut>` puis `ged_banque.exe --hash-password`. La commande applique les règles de mot de passe du
   site (8 caractères, majuscule, chiffre, symbole, mot de passe divulgué refusé) et n'affiche **que le hash** (une ligne commençant par
   `AQAAAA`). Le mot de passe n'est écrit ni dans le script, ni dans le fichier, ni dans le dépôt : le communiquer aux utilisateurs par un autre canal.
2. **Données** : ouvrir `scripts/load-users.sql`, coller le hash dans `@PasswordHash`, vérifier `@AllowedDomains` (même valeur que
   `Account:AllowedEmailDomains`), puis saisir une ligne par personne entre `-- BEGIN DATA` et `-- END DATA` :
   nom, prénom, adresse e-mail, **code direction**, rôle, matricule.
   - rôle absent (`NULL`) = **AgentBancaire** ; `Editeur` et `RH` acceptés ; `AdministrateurIT` refusé (les administrateurs se créent depuis l'application) ;
   - matricule présent = **conservé tel quel** (lettres, chiffres, `.` `_` `/` `-`, unique) ; absent = **EMP-NNNN** suivant, comme à l'écran « Créer un compte »
     (même verrou : un compte créé sur le site pendant le chargement ne peut pas prendre le même numéro) ; les `EMP-` donnés par le fichier comptent comme déjà utilisés.
3. **Simulation d'abord** : le script est livré avec `@DryRun = 1` : il vérifie tout, liste ce qui serait créé et n'écrit rien. Un chargement refusé liste
   **tous** les problèmes, ligne par ligne (adresse invalide ou hors domaine, doublon dans les données ou en base, direction ou rôle inconnu, matricule
   en double ou déjà pris...) et n'écrit rien. `@SkipExisting = 1` ignore (en les listant) les lignes dont le compte existe déjà.
4. **Sauvegarde de la base**, puis `@DryRun = 0` et exécution par l'administrateur de base de données. Tout se fait dans **une seule transaction** :
   compte (`AspNetUsers`), rôle (`AspNetUserRoles`), fiche employé (`Employes`) et **une ligne du journal d'audit** pour l'ensemble. L'application n'a pas à être arrêtée.
5. **Contrôle** : `scripts/check-users.sql` (lecture seule) ne doit renvoyer **aucune ligne** (compte sans fiche ou sans rôle, champs normalisés
   incohérents, cachet manquant, hash invalide, matricule vide). Il peut être relancé à tout moment.
6. Essai conseillé : d'abord sur une **copie restaurée** de la base, avec quelques lignes, puis connexion d'un compte chargé (le lien de définition doit arriver dans sa boîte).
7. **Mot de passe par défaut limité dans le temps** : il n'ouvre plus le compte au bout de `@DefaultPasswordValidityDays` jours (7 par défaut) ; la page
   Utilisateurs marque alors le compte « Mot de passe initial expiré » : l'administrateur envoie un lien de réinitialisation. Une fois que la personne a
   choisi son mot de passe (ou reçu un lien), le mot de passe par défaut ne peut plus jamais être choisi. `check-users.sql` liste, en second résultat,
   les comptes encore sur le mot de passe par défaut et leur date limite.
8. **Restauration juste après le chargement** : la ligne d'audit du chargement n'a pas de copie hors base ; `--check-audit-mirror` l'ignore (acteur
   « Chargement SQL initial »), il ne désactive donc pas les comptes.

Le script et la commande sont couverts par `UserLoadScriptTests` et `HashPasswordCommandTests` (script exécuté sur une vraie base de l'application,
connexion puis changement de mot de passe d'une personne chargée, refus ligne par ligne).

### 11.2 Notifications par mail (suivi et reprise)

- Après une publication, le publieur saisit les adresses à notifier (50 au maximum, 200 par jour et par personne) : les messages sont mis en
  **file** (`CourrielsSortants`) et envoyés par le service de fond. Les adresses hors des domaines de la banque sont acceptées, comptées et
  tracées dans le journal d'audit ; la fiche du document ne redonne jamais les adresses (seulement combien n'ont aucun compte autorisé).
- **Historique** : menu ⋮ des listes, « Historique des notifications » (administrateur : tout ; éditeur : tout ce qu'il peut voir ; RH : ses types), avec
  adresses, texte et **état de l'envoi** (envoyés / en attente / en échec) tant que les courriels existent.
- Un message dont le document est **bloqué, archivé ou inactif** avant son départ est annulé (état « Annulé : … »).
- Panne du relais : 8 essais (environ 3 heures) puis échec définitif ; la reprise se fait avec `--requeue-failed-emails` (§11).
- Les courriels terminés sans notification (annonces, alertes) sont purgés au bout de `Email:ConservationTermineesMois` mois.

## 12. Incidents

| Incident | Premier réflexe |
|---|---|
| SQL arrêté | `/sante/pret` répond 503 « base » ; redémarrer SQL, puis vérifier la page Cohérence |
| Antivirus coupé en cours de route (moteur OnAccess) | `/sante/pret` répond 503 « antivirus », la page Supervision alerte, une anomalie et une alerte e-mail sont enregistrées ; les dépôts sont refusés ; le test est rejoué toutes les 2 minutes et tout revient seul quand l'antivirus bloque de nouveau EICAR |
| Journal d'audit modifiable | `/sante/pret` répond 503 « audit » et la page Supervision alerte : appliquer `scripts/sql-least-privilege.sql` (à faire AVANT la première vérification de `/sante/pret` d'une installation et après chaque bundle de migrations, sinon elle échoue) |
| Partage arrêté | `/sante/pret` répond 503 « partage » ; les listes restent consultables, pas les fichiers |
| Disque plein | page Supervision (seuils 85 % / 95 %), purger `temporaire/` |
| Certificat expiré | renouveler, puis recycler le pool |
| Administrateur bloqué | section 5 |

## 13. Sauvegardes

SQL en FULL + sauvegardes de journal ; partage sur le même calendrier, **sans `temporaire/`** ; clés Data Protection et fichier
d'audit hors base sur un autre volume. `archive/` suit la rétention légale de la banque : aucun chemin de code ne supprime d'archive.
