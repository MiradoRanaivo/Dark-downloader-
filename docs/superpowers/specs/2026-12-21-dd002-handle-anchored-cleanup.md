# DD-002 — Nettoyage ancré sur handles

## But

Empêcher le nettoyage des sessions et des fichiers partiels de suivre un lien/reparse point ou d’être redirigé hors de son répertoire autorisé par une substitution de chemin entre contrôle et suppression.

## Décisions approuvées

- Utiliser des handles de répertoire conservés pendant les opérations et des noms de composants relatifs à ces handles.
- Linux : parcours depuis `/` par `openat` avec `O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC`; opérations de fichiers relatives avec `openat`, `renameat` et `unlinkat`. Utiliser `openat2` seulement en option si disponible; le contrat ne doit pas dépendre de sa présence.
- Windows : parcours relatif depuis le volume à l’aide de `NtCreateFile` avec `RootDirectory`, `FILE_OPEN_REPARSE_POINT` et `OBJ_DONT_REPARSE`; énumération fondée sur le handle; suppression par handle avec `SetFileInformationByHandle`/classe disposition. Refuser les types ou résultats non reconnus.
- Ne jamais faire de suppression récursive. Les répertoires inattendus ou non vides restent intacts; leur session est laissée pour un nettoyage ultérieur.
- `PartialDownloadStore` conservera un handle sur son répertoire et fera ses opérations de fichiers avec des handles relatifs, sans suivre les liens lors des ouvertures ou suppressions.
- `DownloadRuntime` libérera le store avant le lease de session.
- Les tests de liens/reparse points Windows ne retournent plus silencieusement « réussi » sans exercer la protection. Les tests de course utilisent un point de synchronisation interne et vérifient que la cible extérieure reste inchangée.

## Contrat et limites

Les opérations sont confinées à l’objet répertoire référencé par le handle et ne résolvent pas à nouveau un chemin de descendant. Si une entrée ne peut être ouverte, énumérée ou supprimée sans suivre un lien, l’opération échoue fermée et ne la supprime pas. La garantie couvre les substitutions de chemins et de liens sur les systèmes de fichiers pris en charge; elle ne constitue pas une isolation contre un processus du même utilisateur capable de modifier les permissions, le processus, ou la configuration du système de fichiers.

## Validation

Couvrir liens statiques, lien vers l’extérieur, substitution concurrente d’un répertoire, remplacement d’un partiel par lien, reparse point Windows, interruption au milieu du nettoyage et identité impossible à vérifier. Exécuter le jeu complet sous Linux; la validation d’exécution Windows dépendra de GitHub Actions ou d’un hôte Windows. Conserver DD-001 et la reprise limitée à la session courante.
