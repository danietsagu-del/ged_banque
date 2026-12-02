# Critères de sortie « prêt pour la production » — état au 2026-11-09

Source : plan v3.6, étape 4. Ce document dit **honnêtement** où l'on en est : ce qui est livré et prouvé par des tests, ce qui ne peut être
prouvé que sur staging ou par la banque, et ce qui reste à faire. Il se met à jour à chaque étape franchie.

## 1. Étapes 0–3 fusionnées avec leurs tests — **code terminé, CI jamais exécutée**

| Étape | État | Preuve |
|---|---|---|
| 0 (dépendances, tests, options, démarrage, preflight) | fait | suite de tests, `scripts/preflight.sql` |
| 1 (accès, comptes, MFA, liens, demandes, téléversements, confinement…) | fait ; antivirus : Defender, **à l'accès (Kaspersky)** et ligne de commande ; AMSI non fait (inutile avec Kaspersky) | tests par rôle, matrice d'accès, auto-test EICAR |
| 2 (cohérence fichiers/base, contraintes, migrations, flux, import) | fait | tests de pannes injectées, page Cohérence |
| 3 (configuration, bundle, clés, journaux, santé, HTTP, IIS, runbook, restauration) | fait côté code | tests + scripts versionnés |

Réserves : la **CI GitHub n'a jamais tourné** (rien n'a été poussé) ; la reproductibilité « depuis un clone propre » n'est donc pas démontrée.
Dernier état local : `dotnet build -warnaserror` à 0 avertissement, suite complète verte (554 tests), **couverture de `Services/` 87,9 % (seuil 70 % appliqué par le build)**, scan de secrets propre.

Demande à la banque (plan 0.6) : `docs/demande-banque.md` (liste à signer, dont l'édition de Kaspersky, les réseaux administrateurs, le staging et la copie anonymisée).

## Conformité au plan : relecture élément par élément (2026-11-09)

Chaque élément a été relu contre le texte du plan v3.6 (exigences et « Terminé quand ») et comparé au code et aux tests.

| Éléments | Résultat |
|---|---|
| 0.1–0.5, 1.pre, 1.0, 1.2, 1.3a, 1.7, 1.10, 1.13 | conformes (tests existants) ; `ArchivedVia` ajouté aux valeurs figées (0.5) |
| 1.1, 1.3, 1.4, 1.5, 2.2, 2.3, 2.4 | conformes après correction : gestionnaires d'unicité Direction/Catégorie, tests de plafond de session, cookie 2FA, atomicité notification+e-mail, en-têtes de service |
| 1.6 | **défaut corrigé** : le parcours du dossier d'import suivait une jonction sortant de la racine (maintenant ignorée, testé) |
| 1.8 | tests ajoutés : message générique avec référence d'incident, bannière de succès |
| 1.9 | test ajouté : un téléchargement en cours se termine malgré l'expiration et la purge |
| 1.11 | **utilitaire d'en-têtes unique** (`ServedFile`, garde d'architecture) ; taille côté navigateur ; **substitution assumée** : antivirus à l'accès/ligne de commande au lieu d'AMSI (Kaspersky) |
| 1.12 | tests ajoutés : administrateur sans second facteur limité à l'enrôlement, utilisateur promu. **Depuis le 14/11/2026 le deuxième facteur n'est plus exigé** (décision du maître d'ouvrage ; `AdminMfaRequired` et `HumanResourcesMfaRequired` à `false`, réactivables). Compensations : plages réseau administrateur refusées au-delà d'un /16, plafond d'essais par compte administrateur, avertissement à chaque démarrage. **À faire signer par la sécurité.** |
| 2.1 | bouton désactivé après le premier envoi (`data-submit-once`, vérifié dans Edge) ; reste conforme par ailleurs |
| 2.5 | tests ajoutés : colonne inconnue, même fichier deux fois, fichier verrouillé |
| 3.1–3.9 | conformes côté code ; 3.9 : tests ajoutés (sessions/mots de passe refusés, fichier d'audit absent ou tronqué) |

Écarts qui subsistent (non corrigeables par le code) : voir les sections suivantes — CI jamais exécutée, Kaspersky/IIS/Event Log non testés, CSP en `ReportOnly`, étape 4 et signatures.

## 2. Décisions et données — **à faire avec la banque**

- Q1–Q11 : décisions prises le 2026-11-08 (consignées dans le plan v3.6) ; **signatures de la banque non recueillies**.
- 0.7 (rapport de préparation) : écarté pour le développement (données factices) ; **à exécuter sur une copie réelle de la production avec décisions écrites** (`scripts/preflight.sql`, `scripts/preflight-decisions-dev.md` à remplacer).
- Étapes de données sur la copie : `--migrate-stored-paths`, `--fill-file-hashes`, réparation des demandes sans dates (migration), rapport Q8 (`scripts/imported-documents-report.sql`) remis à la banque ; page Cohérence propre ; zéro « version perdue ».

## 3. Exploitation — **fiches à dérouler sur staging**

`docs/fiches-exploitation.md` : installation, mise à jour/retour arrière, restauration (avec rotation des stamps), secours, pannes, contrôles de sécurité. Aucune n'est signée.

## 4. Secrets et antivirus — à confirmer

- Aucun secret dans le dépôt (scan propre) ; **l'historique git des sauvegardes locales contient l'ancien mot de passe divulgué** : branche `sauvegarde-stash-teleport`, `stash@{0}` et `ged_banque_sauvegarde` ne doivent jamais être poussés ni partagés.
- `C:\inetpub\history` : purge à vérifier sur le serveur après pose du mot de passe SMTP.
- Test EICAR : fiche 6, à signer par le responsable sécurité.

## 5. Pentest, charge, recette — **non commencés** (hors développement)

Pentest (matrice d'accès, uploads/chemins, session, MFA, liens, demandes d'accès, commande de secours), test de charge (p95 cible, zéro 500), recette par rôle signée.

## À confirmer sur staging (liste du plan, non vérifiable localement)

Antiforgery avec un corps trop gros · 404.13 IIS · `MpCmdRun` par le gMSA · code de récupération MFA et compteur d'échecs en conditions réelles ·
LocalDB sur `windows-latest` (CI) · absence de `DEFAULT` sur `RowVersion` · affichage des PDF dans Edge avec la CSP (vérifié ici en développement, HTTP, sans proxy) ·
Event Log (désactivé dans les tests) · `scripts/iis/*.ps1` (IIS absent du poste de développement) · bundle de migrations construit par la CI.

## Limites connues du code

- La CSP est livrée en `ReportOnly` ; elle passe en `Enforce` après la recette staging.
- Le remplacement du guide supprime l'ancien fichier (pas d'historique du guide, par conception).
- Kaspersky n'a pas été testé (seul un antivirus à l'accès, Defender, l'a été) : voir la fiche 6.
- La page Cohérence, le scan nocturne et les scripts IIS n'ont pas été vus dans un navigateur / sur un IIS réel.
