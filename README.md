# Controlled Video App

Application de bureau Windows native utilisant les contrôles Win32. Le code C#/.NET peut être développé et publié pour Windows depuis Linux; il ne dépend d’aucun package NuGet externe.

## Utilisation

Sous Windows avec le runtime .NET 11 installé, lance `controlled-video-app.exe`. Depuis Linux, les règles peuvent être testées avec :

```sh
dotnet run -- --self-test
```

Pour générer un exécutable Windows x64 depuis Linux :

```sh
dotnet publish --configuration Release --runtime win-x64 --no-self-contained --output dist/windows-x64
```

## Contrôle et limites

- L’application reçoit une URL directe et vérifie localement son format, son protocole et son nom d’hôte; elle n’interroge aucun service externe.
- Les noms d’hôte autorisés sont exacts (sans joker). Chaque lien reste bloqué jusqu’à une approbation manuelle distincte.
- L’approbation ne prouve ni la légalité ni la sûreté du contenu. N’approuve que les contenus pour lesquels tu disposes des droits nécessaires.
- Les liens onion v3 nécessitent un proxy HTTP système relié à Tor. L’application n’installe ni ne configure Tor.
- Seules les réponses HTTP 200 directes avec un type vidéo reconnu sont acceptées. Les sources publiques exigent HTTPS; onion peut utiliser HTTP via Tor. Les redirections, l’extraction de pages, le contournement d’authentification et le contournement des règles du site sont refusés.
- Les sources publiques doivent se résoudre uniquement vers des adresses IP publiques. Les fichiers sont limités à 2 Gio et écrits dans le dossier utilisateur `ControlledVideoApp/Downloads`.
- Les URL en attente sont conservées en mémoire et disparaissent à la fermeture. Le journal local ne conserve que l’hôte et l’action, pas l’URL complète.
