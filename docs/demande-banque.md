# Prérequis à fournir par la banque (plan 0.6) — liste à signer

À remplir par la DSI et le responsable métier, puis à signer. **Aucune donnée réelle de la production ne doit être envoyée par e-mail ni
poussée dans un dépôt** : la copie de la base et du partage est livrée sur le staging, par un canal interne de la banque.
Cette liste est la condition d'entrée du staging (fiches d'exploitation) et du rapport de préparation des données (`scripts/preflight.sql`).

## 1. Environnement de staging (miroir de la production)

| ☐ | Élément | À fournir | Valeur / remarque |
|---|---|---|---|
| ☐ | Serveur de staging | Windows Server + IIS, .NET 10 Hosting Bundle, module Application Initialization installés | |
| ☐ | Compte de service | **gMSA** du pool d'applications | |
| ☐ | Droit | « Ouvrir une session en tant que tâche » pour le gMSA (commande de secours en tâche planifiée) | |
| ☐ | Groupe AD | groupe contenant le gMSA (**SID** pour `DataProtection:ProtectionDescriptor`, clés protégées par DPAPI-NG) | |
| ☐ | SQL Server | instance + base `ged_banque` ; login Windows du gMSA ; compte **privilégié distinct** pour le bundle de migrations ; chaîne de la CA de la banque installée (pas de `TrustServerCertificate`) | |
| ☐ | Partage de fichiers | UNC dédié ; droits **Modify** pour le gMSA ; `document/`, `archive/`, `temporaire/` sur **le même partage**, sans lien DFS ni jonction | |
| ☐ | Disque local | dossiers : clés Data Protection, journaux, copie d'audit (autre volume que la base), dossier TEMP du pool (analyse antivirus) ; droits Modify pour le gMSA | |
| ☐ | Certificat | certificat HTTPS interne du site, approuvé sur les postes (condition pour activer HSTS) | |
| ☐ | Nom de site | FQDN (`AllowedHosts`, `Email:PublicBaseUrl`) | |
| ☐ | SMTP | relais autorisé pour l'application (hôte, port, SSL, expéditeur) ; mot de passe remis séparément, jamais par écrit dans un fichier | |
| ☐ | Pare-feu | ouvertures : postes → site (HTTPS) ; site → SQL ; site → partage (SMB) ; site → SMTP ; sonde de supervision → `/sante/pret` | |

## 2. Informations à communiquer

| ☐ | Question | Pourquoi | Réponse |
|---|---|---|---|
| ☐ | **Antivirus : édition de Kaspersky** (Endpoint Security for Windows ou Security for Windows Server) et protection en temps réel **active** sur le serveur IIS ? Le dossier TEMP du pool sera-t-il **hors exclusions** ? | l'application s'appuie sur la protection à l'accès (`Antivirus:Engine=OnAccess`) et refuse de démarrer si le fichier de test EICAR n'est pas bloqué | |
| ☐ | Si la ligne de commande de Kaspersky est préférée : **commande exacte et codes de sortie** (« sain », « menace ») | mode `CommandLine`, rien n'est deviné | |
| ☐ | Une **alerte EICAR par démarrage** du site est-elle acceptable pour l'équipe sécurité ? (l'auto-test peut être désactivé, avec accord écrit) | auto-test de l'antivirus | |
| ☐ | **Réseaux internes autorisés pour les administrateurs** (liste CIDR) | Q11 : connexion des administrateurs restreinte (`Security:AdminAllowedNetworks`) | |
| ☐ | Proxy inverse / WAF devant le site ? Adresses des proxys de confiance | `Network:ProxyMode` (`Direct` ou `Proxied`) et `KnownProxies` | |
| ☐ | **Boîte e-mail de la sécurité** | `Security:AlertEmail` (alertes : accès de secours, verrouillage d'administrateur, fichier infecté) | |
| ☐ | Domaines e-mail autorisés pour les comptes | `Account:AllowedEmailDomains` | |
| ☐ | Outil de supervision et **responsable de l'alerte** ; délai d'alerte « SQL arrêté » ≤ 5 min | sonde `/sante/vivant` et `/sante/pret` | |
| ☐ | **RPO / RTO** attendus | calendrier des sauvegardes (SQL FULL + log ; partage après la base, **sans `temporaire/`** ; clés Data Protection) | |
| ☐ | Charge cible (utilisateurs simultanés, volumétrie, p95 attendu) | test de charge | |
| ☐ | Hébergement du dépôt de code et de la CI (GitHub ou interne) | la CI n'a jamais tourné | |
| ☐ | Contact du **DPO** | rétention des journaux (loi n° 2024/017, secret bancaire) et ACL | |
| ☐ | NTP : source de temps du serveur (un écart > 5 min casse Kerberos vers SQL et SMB) | `check-iis.ps1` | |
| ☐ | **GPO de purge du dossier Téléchargements** des postes | risque résiduel Q6 : une copie d'archive affichée dans le navigateur peut rester sur le poste | |

## 3. Copie anonymisée de la production — livrée **avant** les étapes de données

| ☐ | Exigence | Pourquoi |
|---|---|---|
| ☐ | Copie de la **base** et du **partage** de production, anonymisée | alimente `scripts/preflight.sql` (0.7), `--migrate-stored-paths`, `--fill-file-hashes`, le rapport des documents importés (Q8) |
| ☐ | L'anonymisation **conserve l'unicité et le domaine des e-mails** | la migration d'unicité refuse les doublons ; la règle de domaine est contrôlée |
| ☐ | … conserve les **chemins stockés** (versions, ZIP, copies temporaires) | l'outil de migration des chemins travaille dessus |
| ☐ | … conserve le **format des références** | liste blanche des références (`^[A-Za-z0-9][A-Za-z0-9._-]{0,49}$`) |
| ☐ | … conserve la **longueur des textes d'audit** | colonnes d'audit à longueur fixe : la migration refuse de tronquer |
| ☐ | Les fichiers du partage restent lisibles (contenu éventuellement anonymisé, **même taille/format**) | contrôle des empreintes et de la page Cohérence |

Résultat attendu de l'exécution du rapport sur cette copie : un tableau de décisions écrites (une par catégorie détectée), remplaçant
`scripts/preflight-decisions-dev.md` (valable pour le seul développement).

## 4. Décisions métier à signer (Q1–Q11, prises le 2026-11-08)

| Réf. | Décision |
|---|---|
| Q1 | ~~Un Éditeur modifie uniquement les documents de sa direction~~ **Assouplie le 2026-11-15** : l'Éditeur publie, versionne, notifie et importe pour toutes les directions ; il n'archive que les documents de sa direction |
| Q2 | Un document importé est visible de sa direction et de celles listées dans la colonne CSV `Visibilite` (`TOUS` = visible de tous) |
| Q3 | Pas de « Se souvenir de moi » |
| Q4 | La gestion des types de documents est réservée aux administrateurs |
| Q5 | Un Éditeur ne crée que des comptes AgentBancaire de sa direction ; l'utilisateur reçoit un lien (jamais un mot de passe) |
| Q6 | Une demande d'accès acceptée ne donne que la copie extraite, jusqu'à son expiration ; risque résiduel (copie dans le navigateur/Téléchargements) accepté, voir GPO ci-dessus |
| Q7 | Un Éditeur doit demander l'accès aux documents archivés d'une autre direction |
| Q8 | Les documents déjà importés restent visibles de tous ; un rapport est remis à la banque pour classement par l'interface |
| Q9 | Gestion des catégories réservée aux administrateurs (l'Éditeur garde la lecture des catégories d'un type pour créer un document) |
| Q10 | ~~Les versions non actives ne sont visibles que des administrateurs et des Éditeurs de la direction du document~~ **Remplacée le 2026-11-15** : toute personne qui peut voir le document voit et prévisualise toutes ses versions (la version active est la seule en vigueur, les autres sont « Archivée »). Un agent bancaire prévisualise mais ne télécharge jamais. |
| Q11 | La connexion des administrateurs n'est acceptée que depuis les réseaux internes listés |

## Signatures

| Rôle | Nom | Date | Signature |
|---|---|---|---|
| DSI de la banque | | | |
| Responsable métier | | | |
| Responsable de la sécurité (antivirus, réseaux) | | | |
| Responsable de l'exploitation | | | |

**Condition de clôture** : liste signée ; staging livré ; copie anonymisée livrée et vérifiée selon la section 3.
