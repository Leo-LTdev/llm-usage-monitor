# LLM Usage Monitor

Application web qui surveille l'usage des abonnements Claude Code, Codex, Gemini (par Antigravity) et Copilot, garde jusqu'à deux ans d'historique, et relance une fenêtre d'usage après un reset. Suit aussi les modèles locaux qu'un poste fait tourner avec Ollama.

Fork allégé de [Elyspio/llm-usage-monitor](https://github.com/Elyspio/llm-usage-monitor), pour une seule personne sur un petit serveur, avec ou sans Docker :

| Rôle | Origine | Ce fork |
| --- | --- | --- |
| Données | MongoDB | SQLite, un seul fichier |
| Tâches planifiées | Hangfire dans MongoDB | Hangfire en mémoire, tâches recréées au démarrage |
| Connexion | Keycloak | compte Tailscale, transmis par `tailscale serve` |

- API ASP.NET Core (`LlmUsageMonitor.Api/`), SPA Vite+ / React (`LlmUsageMonitor.Front/`), orchestration Aspire (`LlmUsageMonitor.AppHost/`).
- Collecteur d'usage en tokens des postes, CLI `llm-usage` : `LlmUsageMonitor.Collector/`.
- Déploiement : `deploy/`.

Branches : `main` est ce fork, `elyspio` la copie exacte de l'original. La remettre à jour, avec `upstream` pour le dépôt d'Elyspio : `git fetch upstream && git push origin upstream/main:elyspio`.

## Sessions

L'onglet Sessions liste les sessions Claude Code des postes : au travail, en attente d'une autorisation ou d'une réponse, au repos ou fermées, avec leur ouverture, leur dernière réponse, leurs tokens et l'équivalent en prix d'API. Quand une IA s'arrête après au moins 3 minutes de travail, une notification dit si elle a terminé ou si elle attend (réglage « Session » des notifications).

- Le poste envoie, le serveur ne va rien y chercher : il faut le collecteur 0.8 ou plus récent sur chaque poste, après la mise à jour du serveur.
- Rien d'une conversation n'est envoyé ; le titre de la session reste sur le serveur, il n'est pas dans la notification.
- Sous Linux avec systemd, l'état est envoyé dès qu'il change ; ailleurs, chaque minute. Un poste installé avant le collecteur 0.9 doit relancer `llm-usage install`.
- Codex, Copilot et Gemini ne sont pas suivis ici, ni les sessions lancées dans le cloud.

## Modèles locaux

Un modèle qu'un poste fait tourner avec Ollama est suivi comme les autres, sous le nom « Local » :

- Tableau de bord : le dernier modèle de chaque poste, ce qu'il fait, et les tokens des dernières 24 h ;
- Usage : ses tokens, à un prix fictif ;
- Sessions : de son chargement à son déchargement ;
- Réglages : la notification de fin d'un long travail.

Il n'a ni abonnement ni limite : rien à lire, à déclencher ou à historiser.

Il ne coûte rien, mais il est compté comme une IA payante : au prix médian des hébergeurs qui vendent le même modèle, relevé le 31 décembre 2026 dans la table de LiteLLM et sur OpenRouter (un prix par hébergeur ; OpenRouter revend les leurs, il n'en est pas un). `gemma4:12b` prend celui de Gemma 3 12B : un seul hébergeur le vend, plus cher que les plus gros Gemma 4. Ces prix sont dans `TokenPricing.LocalPrices`. Un modèle qui n'y est pas garde ses tokens, sans prix (« Unpriced »).

- Il faut le collecteur 0.11 ou plus récent, après la mise à jour du serveur, et Ollama en service systemd (`ollama.service`) : Linux seulement.
- Le collecteur lit le journal du service, chaque minute : le nom du modèle et le nombre de tokens, jamais une question ni une réponse. Une réponse arrêtée en route est comptée.
- Le journal ne nomme le modèle qu'à son chargement : garder `OLLAMA_MAX_LOADED_MODELS=1`, sinon deux modèles chargés ensemble seraient confondus.

## Nouvelles sessions

Les Réglages ont une case par poste : le prompt que chaque nouvelle session d'IA lit en premier, et pour chaque IA son modèle et son niveau de réflexion par défaut.

Un changement fait dans la page n'est qu'une proposition : le poste prévient, et rien n'est appliqué avant d'être relu et accepté sur ce poste, avec `llm-usage review`. Quelqu'un qui prendrait le contrôle du serveur ne peut donc pas donner d'ordres aux IA des postes.

- Il faut le collecteur 0.10 ou plus récent sur le poste, après la mise à jour du serveur.
- Quand un poste se connecte (Tailscale, session ouverte) alors qu'un changement l'attend, une notification ntfy le dit dans la minute. Elle revient à chaque connexion, jusqu'à la réponse, et ne nomme pas le poste.
- Le prompt est écrit dans `~/.claude/guide.md`, importé par `CLAUDE.md` ; Codex, Copilot et Gemini le lisent par un lien. Des consignes déjà présentes dans leur fichier ne sont jamais remplacées.
- L'application Claude garde le modèle et le niveau choisis dans sa fenêtre : ces deux réglages valent pour Claude Code dans un terminal. Le prompt vaut pour les deux.
- Les sessions lancées dans le cloud ne lisent rien de tout cela.

## Menu des sites

Si l'origine du moniteur publie `/sites.json` (`[{"name": "Photos", "url": "https://…"}]`), une flèche à côté du titre ouvre la liste de ces sites. Sans ce fichier, pas de flèche.

## Lancer en local

```sh
aspire run
```

Tests et règles de travail : [AGENTS.md](AGENTS.md). Installation, sauvegarde et accès : [deploy/README.md](deploy/README.md).
