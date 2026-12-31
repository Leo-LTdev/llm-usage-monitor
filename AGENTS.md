# LLM Usage Monitor

Surveille l'usage des abonnements Claude Code, Codex, Gemini (CLI `agy` d'Antigravity) et Copilot, et relance une fenêtre d'usage après un reset ; suit aussi les modèles locaux d'Ollama (`Provider.Local`, sans abonnement ni limite, lus par le seul collecteur). Fork allégé de [Elyspio/llm-usage-monitor](https://github.com/Elyspio/llm-usage-monitor) : SQLite et Tailscale à la place de MongoDB et Keycloak.

Trace des décisions du projet d'origine : [PRD](https://github.com/Elyspio/llm-usage-monitor/issues/19), [map Wayfinder](https://github.com/Elyspio/llm-usage-monitor/issues/1).

## Lancer et tester

`aspire run` lance l'application en local ; les CLIs suivis (`claude`, `codex`, `agy`) doivent être connectés ; `App:DisabledProviders` coupe les autres.

Build et tests verts en local avant chaque merge : la CI des PRs (`pull-request.yml`) vérifie le build, le lint, les types et les failles connues, pas les tests. La publication d'un tag les relance tous.

- Backend : `dotnet build LlmUsageMonitor.slnx`, puis `dotnet test --solution LlmUsageMonitor.slnx`.
- `LlmUsageMonitor.Front/` et `LlmUsageMonitor.Collector/` : `pnpm install`, `pnpm check`, `pnpm test`, `pnpm build`.

## Règles

- Auth : `tailscale serve` écrit le compte dans `Tailscale-User-Login` ; la `FallbackPolicy` n'accepte que celui de `Tailscale:Login`, un endpoint anonyme se déclare par `AllowAnonymous`. L'en-tête n'est fiable que depuis la boucle locale : ne jamais retirer `UseLocalProxyOnly`, ni écouter ailleurs que sur `127.0.0.1`. L'identité suit chaque requête comme un cookie : toute écriture passe par `UseSameSiteWrites`, donc aucun `GET` ne modifie quoi que ce soit.
- Changement d'API : le build de `WebApi` réécrit `LlmUsageMonitor.Front/openapi/llm-usage-monitor.json`, `pnpm gen:api` régénère le client ; commiter les deux.
- Ce build démarre l'application sans base ni compte : tout service qui ouvre la base à sa construction s'exclut via `OpenApiGeneration.IsRunning`.
- Schéma SQLite : créé au démarrage par `SqliteStorageInitializer` (`CREATE … IF NOT EXISTS`), sans migration ; une colonne ajoutée à une table existante demande un `ALTER TABLE`.
- Nouveau modèle local : ajouter son prix fictif à `TokenPricing.LocalPrices`, sous son nom exact dans Ollama ; sinon ses tokens restent sans prix.
- Dépôt public : aucune adresse, aucun compte ni sujet ntfy.
- Le serveur ne commande jamais un poste : il propose un réglage des sessions, seul `llm-usage review` l'applique, après l'accord donné dans un terminal du poste.
- CSP de prod : un script inline ou un appel vers un nouvel hôte s'ajoute dans `ProductionHosting.ContentSecurityPolicy`.
- Le paquet `typescript` du front reste en 6.x : `@hey-api/openapi-ts` utilise l'API JavaScript du compilateur, absente de TypeScript 7.
- Fixtures des adapters CLI anonymisées (aucun token, id de compte ni email). Après une mise à jour des vrais CLIs, valider leur comportement à la main.

## Releases

Taguer le composant touché (fonctionnalité = mineure, correctif = patch) :

- serveur ou front : `vX.Y.Z` ;
- collecteur : monter `version` de son `package.json` dans la PR, puis `collector-vX.Y.Z` ;
- doc ou scripts de déploiement seuls : aucun tag.

Le tag déclenche `.github/workflows/release.yml`.

## Déploiement

Ce fork ne se déploie pas à la main : le serveur installe chaque nuit la dernière release, et revient à la précédente si elle ne marche pas. Pousser une étiquette `vX.Y.Z`, c'est donc mettre en production. L'étiquette se pousse seule, jamais avec `--tags`, car un clone peut contenir celles du projet d'origine : `git push origin main:refs/tags/vX.Y.Z`.

`deploy/` ([README](deploy/README.md)) sert à une installation sans ce serveur.

## Docs

- Crédits de reset : [`docs/reset-credits.md`](docs/reset-credits.md).
- Collecteur : [`LlmUsageMonitor.Collector/README.md`](LlmUsageMonitor.Collector/README.md).
