# Étape 0 — Cadrage confidentialité et modèle de menace

**Statut : APPROUVÉ — décisions 1 à 6, modèle de menace et inventaire du stockage validés par l'utilisateur ; écarts d'implémentation suivis dans l'audit**  
**Branche :** `feature/cross-platform-core`  
**Périmètre :** v1 Windows et Linux, téléchargements HTTP(S), Tor externe en mode strict. Tor géré et kill switch système hors v1.

> Ce document décrit l'état observé dans le code au moment du cadrage et propose des décisions. Les propositions ne deviennent des exigences validées qu'après approbation explicite. Aucune implémentation de reprise persistante ne doit commencer avant cette approbation.

## 1. Objectifs de sécurité

Dark Downloader doit :
- limiter les informations de téléchargement conservées localement ;
- ne jamais écrire l'URL complète, ses paramètres, fragments ou identifiants dans les journaux ;
- ne jamais persister les cookies ou les en-têtes d'autorisation par défaut ;
- empêcher les redirections de contourner l'approbation de source ou le mode réseau choisi ;
- échouer fermé en mode Tor Strict, sans repli direct ;
- ne jamais exécuter ni extraire automatiquement un fichier téléchargé ;
- ne jamais présenter un fichier partiel comme un fichier final complet.

## 2. Modèle de menace

### 2.1 Actifs à protéger
- URL complète, notamment chemins, paramètres, fragments et jetons temporaires.
- Fichiers téléchargés et fichiers partiels.
- Métadonnées de reprise (hôte, taille, nom, validateur HTTP).
- Approbations de domaines et paramètres de confidentialité.
- Cookies, identifiants, en-têtes d'autorisation et secrets de contrôle Tor.
- Journaux, historique et informations révélant les habitudes de téléchargement.

### 2.2 Adversaires et risques couverts
1. **Observateur réseau local ou intermédiaire :** peut observer les connexions et tenter d'inférer les destinations. HTTPS protège le contenu en transit ; Tor externe est destiné à masquer la destination au réseau local, sous réserve de la configuration et de l'absence de fuite.
2. **Serveur distant malveillant :** peut envoyer des en-têtes trompeurs, un contenu trop volumineux, une réponse de reprise incohérente ou un nom de fichier hostile.
3. **Redirection malveillante :** peut tenter de diriger l'application vers localhost, un réseau privé, un autre domaine non approuvé ou un transport moins sûr.
4. **Autre compte local non privilégié :** peut tenter de lire les métadonnées et fichiers si les permissions du système sont trop ouvertes.
5. **Processus malveillant exécuté sous le même compte utilisateur :** peut potentiellement lire les fichiers accessibles au compte, injecter dans le processus ou observer sa mémoire. Les permissions de fichiers seules ne constituent pas une protection contre cet adversaire.

### 2.3 Hors périmètre / limites explicites
- Système d'exploitation compromis, administrateur/root malveillant, firmware compromis ou accès physique avec contrôle du système.
- Protection absolue contre un logiciel malveillant exécuté sous le même compte utilisateur.
- Anonymat garanti par Tor : Tor ne protège pas contre l'identification par le compte connecté, le contenu, les métadonnées applicatives ou les erreurs de l'utilisateur.
- Effacement physique garanti des données sur SSD, supports avec journalisation, snapshots ou sauvegardes.
- Kill switch pare-feu dans la v1.

### 2.4 Principes de réduction du risque
- Données minimales, durée de conservation minimale.
- Pas de stockage de l'URL complète par défaut.
- Métadonnées atomiques et vérification de cohérence avant reprise.
- Un seul écrivain par téléchargement partiel.
- Refus des liens symboliques/fichiers spéciaux et vérification des chemins avant toute opération.
- Redirection désactivée au niveau du transport ; chaque cible est réinspectée et réapprouvée.
- Mode Tor Strict sans aucun repli direct.
- Nettoyage des fichiers temporaires et partiels orphelins.

## 3. Inventaire du stockage — état actuel observé

| Donnée | Emplacement / mécanisme actuel | Contenu observé | État |
|---|---|---|---|
| URL soumise et URL de redirection | Mémoire du processus / file Core | URI complète nécessaire à la requête | En mémoire ; pas de persistance observée |
| Approbation des domaines | Mémoire du processus, `ApprovedHostRegistry` | Hôtes approuvés exactement | Perdue à la fermeture |
| Fichier final | Dossier Documents de l'utilisateur, `Dark Downloader` | Octets téléchargés | Écrit par le writer sécurisé après réception complète |
| Fichier temporaire de téléchargement | Même dossier de destination | Octets en cours de réception | Supprimé en cas d'échec/annulation selon le writer |
| Partiel de reprise | Répertoire fourni au `PartialDownloadStore` | Fichier `.darkdl-{id}.part` | Primitive existante, pas encore reliée au téléchargement frais/UI |
| Métadonnées de reprise | À côté du partiel | ID, hôte, nom nettoyé, octets reçus, taille totale, validateur, date | N'inclut pas l'URL complète ; reprise non intégrée au flux normal |
| Journal d'audit historique | `AuditLog` accepte un chemin fourni par l'appelant | Horodatage, action, hôte, identifiant de requête | Le chemin et les permissions doivent être fixés par l'intégration |
| Paramètres persistants | Aucun mécanisme observé dans l'UI actuelle | Aucun | Non implémentés |
| Historique des téléchargements | Aucun stockage persistant observé | Aucun | Non implémenté |
| Cookies / authentification | Aucun stockage persistant observé | Aucun | Non persistés par défaut |
| Journaux applicatifs | À confirmer au fil de l'intégration | Ne doivent contenir ni URL complète, ni secrets, ni en-têtes sensibles | Contrôle à ajouter aux tests |

## 4. Emplacements et permissions cibles proposés

Ces chemins sont des propositions pour les futures données d'état ; ils ne sont pas tous actuellement créés par l'application.

| Système | Données privées d'application proposées | Permissions attendues |
|---|---|---|
| Windows | `%LOCALAPPDATA%\DarkDownloader\State` | ACL limitée à l'utilisateur courant ; pas d'accès général |
| Linux | `$XDG_STATE_HOME/dark-downloader`, sinon `~/.local/state/dark-downloader` | Répertoire `0700`, fichiers `0600` |
| Windows / Linux | Dossier de destination choisi par l'utilisateur | Ne pas supposer qu'il est privé ; vérifier les droits et les chemins avant écriture |

Les partiels et métadonnées ne doivent pas être placés dans le dossier des fichiers finaux par défaut. Les fichiers temporaires doivent être créés dans un répertoire privé ou dans le même volume que leur destination si un renommage atomique final l'exige. Les limites de sécurité du système de fichiers devront être testées sur les deux OS.

## 5. Six décisions proposées — approbation requise

### Décision 1 — Reprise après redémarrage
<approved>**APPROUVÉE PAR L'UTILISATEUR** — reprise limitée à la session en cours.</approved>
**Décision :** l'URL complète reste uniquement en mémoire. Les partiels peuvent être conservés pendant la session ; au prochain démarrage, les partiels orphelins sont supprimés.  
**Conséquence :** pas de reprise automatique après fermeture ou crash. Cela évite de devoir persister l'URL complète ou un secret de reprise.

### Décision 2 — Sort des fichiers partiels
<approved>**APPROUVÉE PAR L'UTILISATEUR** — conservation des partiels fiables pendant la session.</approved>
**Décision :**
- pause et erreur réseau temporaire : conserver le partiel validé pendant la session ;
- annulation explicite par l'utilisateur : supprimer immédiatement partiel et métadonnées ;
- ETag/Last-Modified changé ou incohérence : ne jamais réutiliser les octets ; supprimer le partiel et recommencer depuis zéro après nouvelle validation de la source ;
- fermeture normale : supprimer les partiels restants ;
- crash : supprimer les partiels orphelins au prochain démarrage.

**Précision de sécurité :** la conservation ne vaut que pour les octets dont la taille et les métadonnées ont été validées et synchronisées. Une reprise ne doit jamais concaténer une réponse non validée ni publier un fichier incomplet.

### Décision 3 — HTTP pour les adresses `.onion`
<approved>**APPROUVÉE PAR L'UTILISATEUR** — HTTP autorisé uniquement vers `.onion` en Tor Strict ; destinations publiques HTTPS-only ; redirections `.onion` ↔ domaine public bloquées.</approved>

**Décision :** autoriser `http://` uniquement pour les destinations `.onion` en mode Tor Strict ; les destinations publiques restent HTTPS-only. Bloquer les redirections entre une adresse `.onion` et un domaine public dans les deux sens. Utiliser HTTPS lorsqu'un service onion le propose. **Limite à retenir :** HTTP vers un service onion ne fournit pas de chiffrement TLS de bout en bout au niveau applicatif ; la protection repose alors sur le protocole Tor et ne remplace pas les garanties supplémentaires de TLS.

### Décision 4 — Nouvelles tentatives automatiques
<approved>**APPROUVÉE PAR L'UTILISATEUR** — jusqu'à 3 nouvelles tentatives pour les erreurs transitoires, avec délais de 1 s, 2 s et 4 s ; aucune nouvelle tentative pour les erreurs de sécurité ou annulation.</approved>

**Décision :** maximum 3 tentatives après l'échec initial, uniquement pour les erreurs transitoires (coupure, timeout, 5xx sélectionnés). Délais : 1 s, 2 s, 4 s. Pas de nouvelle tentative pour refus de sécurité, source non approuvée, réponse incohérente, certificat TLS invalide, fichier distant modifié ou annulation utilisateur. Chaque tentative réapplique les règles réseau et d'approbation.

### Décision 5 — Historique
<approved>**APPROUVÉE PAR L'UTILISATEUR** — historique désactivé par défaut ; s'il est activé, seules les métadonnées minimales sont conservées et la suppression manuelle est disponible.</approved>

**Décision :** historique désactivé par défaut. Si l'utilisateur l'active, ne conserver que le nom final, l'hôte, la date, la taille et le SHA-256. Ne jamais enregistrer l'URL complète, les paramètres, les fragments, les cookies ou les en-têtes d'authentification. Suppression manuelle disponible.

### Décision 6 — Périmètre v1
<approved>**APPROUVÉE PAR L'UTILISATEUR** — périmètre v1 incluant Windows, Linux, Direct HTTPS, Tor externe SOCKS5 en mode strict, tous types de fichiers inertes, reprise pendant la session, paramètres locaux minimaux et extension navigateur pour transmettre les téléchargements à l'application.</approved>

**Décision :**
- inclus : Windows, Linux, Direct HTTPS, Tor externe SOCKS5 en mode strict, fichiers de tout type comme données inertes, reprise dans la session, paramètres locaux minimaux et extension navigateur pour Firefox et Chrome permettant d'envoyer un lien à Dark Downloader ;
- reporté : Tor géré directement par l'application, kill switch pare-feu, macOS, reprise après redémarrage, historique activé par défaut.

**Exigences de sécurité pour l'extension :** communication locale authentifiée entre l'extension et l'application, autorisation explicite de l'utilisateur avant transmission, aucune conservation inutile des URL ou identifiants, et vérification par l'application de la destination, du protocole et du mode réseau avant le téléchargement.

## 6. Résultat de l'audit statique

Le rapport détaillé est disponible dans `docs/STEP0_TECHNICAL_AUDIT.md`. L'audit confirme que plusieurs éléments du périmètre v1 sont approuvés mais pas encore implémentés : intégration Tor dans l'UI, extension Firefox/Chrome, reprise de bout en bout et durcissement du stockage privé. Les permissions ACL/0700/0600, le nettoyage des partiels orphelins, les protections contre les liens symboliques et l'encadrement de `AuditLog` restent des exigences à implémenter et à tester ; elles ne doivent pas être considérées comme déjà garanties.

## 7. Conditions d'approbation

- [x] Modèle de menace accepté après lecture du rapport d'audit statique.
- [x] Inventaire des données et emplacements accepté, en tenant compte des écarts d'implémentation documentés.
- [x] Décision 1 : reprise limitée à la session en cours (approuvée).
- [x] Décision 2 : conserver les partiels fiables pendant la session, supprimer à l'annulation explicite ou à la fermeture (approuvée).
- [x] Décision 3 : HTTP uniquement vers `.onion` en Tor Strict, public HTTPS-only, redirections mixtes bloquées (approuvée).
- [x] Décision 4 : jusqu'à 3 nouvelles tentatives pour erreurs transitoires, délais 1/2/4 s, exclusions de sécurité (approuvée).
- [x] Décision 5 : historique désactivé par défaut, métadonnées minimales uniquement, suppression manuelle (approuvée).
- [x] Décision 6 : périmètre v1 Windows/Linux, Direct HTTPS, Tor externe SOCKS5 strict, reprise de session, fichiers inertes, paramètres minimaux et extension Firefox/Chrome (approuvée).

**Le cadrage de l'étape 0 est approuvé. Les écarts techniques documentés dans `docs/STEP0_TECHNICAL_AUDIT.md` restent des exigences obligatoires de réalisation et de validation avant la v1.**


## Mise à jour d'implémentation — 21 décembre 2026

Les décisions approuvées restent inchangées. L'état du code a évolué depuis l'inventaire initial :

- Les fichiers partiels et leurs métadonnées sont désormais stockés dans un dossier de session privé et unique. Les partiels ne sont pas repris après redémarrage.
- Pause conserve uniquement les points de reprise validés pendant la session. Annuler supprime immédiatement le fichier partiel et ses métadonnées ; fermer l'application supprime le dossier de session lors d'une fermeture normale.
- Une interruption réseau conserve les derniers octets dont les données et métadonnées ont été validées ensemble. Une réponse HTTP 206 incohérente ou trop longue ne peut pas faire publier le fichier comme complet.
- La reprise réévalue l'approbation exacte de l'hôte et valide le validateur HTTP, le Content-Range et la taille avant publication.
- Le nettoyage au démarrage cible uniquement les dossiers de session reconnus avec marqueur ; les dossiers non reconnus sont ignorés.

Les limites de sécurité du système de fichiers, l'intégration réelle à Tor et les tests de fuite réseau restent à valider séparément. Les builds CI réussis ne constituent pas une certification de sécurité.
