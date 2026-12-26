# LLM Usage Monitor

Application web qui surveille l'usage des abonnements Claude Code et Codex, et relance une fenêtre d'usage après un reset.

Fork allégé de [Elyspio/llm-usage-monitor](https://github.com/Elyspio/llm-usage-monitor), pour une seule personne sur un petit serveur (4 Go de RAM, sans Docker) :

| Rôle | Origine | Ce fork |
| --- | --- | --- |
| Données | MongoDB | SQLite, un seul fichier |
| Tâches planifiées | Hangfire dans MongoDB | Hangfire en mémoire, tâches recréées au démarrage |
| Connexion | Keycloak | compte Tailscale, transmis par `tailscale serve` |

- API ASP.NET Core (`LlmUsageMonitor.Api/`), SPA Vite+ / React (`LlmUsageMonitor.Front/`), orchestration Aspire (`LlmUsageMonitor.AppHost/`).
- Collecteur d'usage en tokens des postes, CLI `llm-usage` : `LlmUsageMonitor.Collector/`.
- Déploiement : `deploy/`.

```sh
aspire run
```

Tests et règles de travail : [AGENTS.md](AGENTS.md). Installation, sauvegarde et accès : [deploy/README.md](deploy/README.md).
