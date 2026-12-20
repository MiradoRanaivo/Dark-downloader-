# Audit technique — étape 0 (état du dépôt)

**Branche auditée :** `feature/cross-platform-core`  
**Référentiel :** `MiradoRanaivo/Dark-downloader-`  
**Portée :** vérification documentaire et lecture statique des sources existantes. Aucun test d'exécution n'est revendiqué dans ce rapport.

## 1. Conclusion

L'étape 0 n'est **pas encore prête à être clôturée**. Les six décisions produit sont approuvées, mais plusieurs écarts entre le périmètre v1 approuvé et l'implémentation actuelle doivent être traités avant de déclarer le cadrage complet.

Les écarts les plus importants sont :
1. Tor SOCKS5 existe dans le Core, mais l'application UI instancie uniquement le runtime Direct HTTPS ; Tor n'est pas encore utilisable depuis l'interface.
2. Aucune extension Firefox/Chrome ni protocole de communication local avec l'application n'est présente dans l'arbre du dépôt.
3. Le stockage partiel est une primitive isolée : le téléchargement initial ne crée pas et n'alimente pas de partiel ; le flux UI ne propose pas pause/reprise.
4. Les protections de permissions privées, le nettoyage des partiels orphelins au démarrage et les vérifications robustes contre les liens symboliques ne sont pas démontrés par le code audité.
5. `AuditLog` écrit un JSONL dans un chemin fourni par l'appelant, sans fixer lui-même un emplacement privé, les permissions, ni une politique de validation/rédaction des champs.

## 2. Constats vérifiés dans le code

| Zone | État observé | Conséquence |
|---|---|---|
| Runtime UI | `DownloadRuntime.CreateDirect` construit uniquement `DirectHttpsTransport`. | Le mode Tor n'est pas exposé par l'application. |
| Tor SOCKS5 | `TorSocks5HttpTransport` et `TorSocks5Connector` existent ; proxy loopback obligatoire, DNS de destination transmis au proxy, redirections automatiques désactivées, pas de repli direct dans ce transport. | Base Core présente, intégration UI et configuration du port Tor encore nécessaires. |
| Extension navigateur | Aucun manifeste, code d'extension, hôte natif ou protocole local n'apparaît dans l'arbre audité. | Extension Firefox/Chrome entièrement à construire et à auditer. |
| Téléchargement normal | `DownloadEngine.DownloadAsync` accepte une réponse HTTP 200 et écrit avec `SafeDownloadWriter`. Il ne crée pas de `PartialDownloadStore`. | La conservation des octets pendant une interruption n'est pas encore intégrée au téléchargement frais. |
| Reprise | `DownloadEngine.ResumeAsync` utilise un partiel existant, exige une réponse 206 et valide Content-Range + validateur. | Primitive de reprise présente, mais cycle de vie de bout en bout non raccordé au flux normal/UI. |
| Stockage partiel | `PartialDownloadStore` crée le dossier donné, les fichiers partiels et métadonnées atomiques ; vérifie la taille à la lecture et annule l'ajout si le flux est incohérent. | Aucun réglage ACL/0700/0600, nettoyage global au démarrage ou protection explicite contre les liens symboliques n'est visible dans cette classe. |
| Écrivain final | `SafeDownloadWriter` écrit un fichier temporaire dans le dossier de destination, calcule SHA-256 et publie sans écraser un fichier existant. | Le contrôle de chemin est lexical ; les protections contre les changements de liens symboliques et les courses sur le système de fichiers doivent être approfondies. |
| Approbations | `ApprovedHostRegistry` conserve les hôtes en mémoire et ne les persiste pas. | Cohérent avec le choix de session, sous réserve de l'audit du cycle de vie. |
| Journal d'audit | `AuditLog` ajoute timestamp/action/host/requestId au chemin reçu par constructeur. | Emplacement privé, permissions, validation de l'hôte/action, rotation et tests de non-divulgation restent à définir. |
| Paramètres / historique | Aucun stockage persistant de paramètres ou historique n'est visible dans l'UI auditée. | Cohérent avec l'absence actuelle de persistance, mais le futur stockage minimal reste à concevoir. |

## 3. Corrections nécessaires au document de cadrage

- Présenter Tor externe SOCKS5 et l'extension navigateur comme **périmètre v1 approuvé mais non implémenté**, et non comme fonctionnalités déjà disponibles.
- Distinguer le mécanisme de reprise isolé de la reprise de bout en bout promise en v1.
- Ne pas affirmer que les répertoires privés et permissions sont déjà appliqués : les chemins Windows/Linux restent des exigences d'implémentation.
- Ajouter au plan de sécurité : création sécurisée des répertoires, ACL Windows et modes Linux, refus des liens symboliques/fichiers spéciaux, contrôle des courses, nettoyage des partiels orphelins et tests sur les deux OS.
- Encadrer `AuditLog` avant toute activation : liste blanche des champs, validation stricte, aucune URL/chemin/secret, emplacement privé, permissions, rotation et tests de confidentialité.

## 4. Ordre de travail recommandé après clôture du cadrage

1. Durcir le stockage privé et les opérations sur fichiers (permissions, liens symboliques, concurrence, nettoyage au démarrage).
2. Relier le téléchargement initial, la conservation des octets validés, la pause/erreur temporaire, la reprise et l'annulation au `PartialDownloadStore`.
3. Intégrer Tor externe SOCKS5 dans le runtime et l'interface, avec mode strict et tests de non-repli direct.
4. Concevoir puis implémenter le pont local authentifié et les extensions Firefox/Chrome.
5. Implémenter les paramètres minimaux et l'historique opt-in selon les décisions approuvées.
6. Effectuer les audits et tests Windows/Linux avant packaging.

## 5. Limites de cet audit

Cette vérification est une lecture statique de fichiers ciblés. Elle ne prouve pas le comportement sur Windows/Linux, ne remplace pas les tests adversariaux et n'établit pas l'absence de vulnérabilités. Les prochaines étapes doivent inclure des tests automatisés et, pour les permissions et liens symboliques, des tests spécifiques à chaque système.
