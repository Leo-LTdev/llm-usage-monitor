# Déploiement

Cible : un Debian 13. L'exécutable est unique : il tourne directement sous systemd, comme décrit ici, ou dans un conteneur sans droits. Il n'écoute que sur `127.0.0.1:5000` ; `tailscale serve` le publie en HTTPS dans le réseau Tailscale. Aucun port ouvert.

**Le dépôt est public** : ni adresse, ni compte, ni secret. Ils vont dans `/etc/llm-usage-monitor/appsettings.Production.json`, sur le serveur.

## Fichiers

- `config/appsettings.Production.example.json` : modèle des réglages.
- `systemd/llm-usage-monitor.service` : unité durcie, compte `llm-monitor`.
- `docker/Dockerfile` : fabrication de l'exécutable (SPA, réglages par défaut et bibliothèque SQLite inclus), utilisée par le workflow de release. Ce n'est pas l'image du serveur.
- `scripts/smoke-test.sh` : lance un exécutable seul dans un dossier vide et le vérifie.
- `deploy.ps1`, `update-clis.ps1`, `scripts/*.ps1` : déploiement par SSH depuis un poste avec PowerShell, hérité du projet d'origine et non testé dans ce fork.

## Installation

1. Compte de service et CLIs :
   ```sh
   useradd --system --home-dir /var/lib/llm-monitor --create-home --shell /usr/sbin/nologin llm-monitor
   apt install -y ca-certificates curl libssl3
   sudo -u llm-monitor -H bash -c 'curl -fsSL https://claude.ai/install.sh | bash'
   sudo -u llm-monitor -H bash -c 'curl -fsSL https://chatgpt.com/codex/install.sh | sh'
   sudo -u llm-monitor -H bash -c 'curl -fsSL https://antigravity.google/cli/install.sh | bash'
   sudo -u llm-monitor -H bash -lc 'claude auth login'
   sudo -u llm-monitor -H bash -lc 'codex login --device-auth'
   sudo -u llm-monitor -H bash -lc 'agy login --no-browser'
   ```
   N'installer que les CLIs des abonnements suivis, et couper les autres par `App:DisabledProviders`.
2. Fichiers de la release `vX.Y.Z`, vérifiés par son `SHA256SUMS` : l'exécutable dans `/opt/llm-usage-monitor/LlmUsageMonitor.WebApi`, l'unité dans `/etc/systemd/system/`.
3. Réglages : copier le modèle, remplir `Tailscale:Login` (compte affiché par `tailscale status`) et `App:PublicUrl`, en `600 llm-monitor`. Sans compte, l'application refuse de démarrer.
4. Publication dans Tailscale (MagicDNS et certificats HTTPS activés dans la console) :
   ```sh
   systemctl enable --now llm-usage-monitor
   tailscale serve --bg --https=443 --set-path=/llm-monitor-usage http://127.0.0.1:5000/llm-monitor-usage
   ```
   Le chemin est celui de `App:PublicUrl`, écrit deux fois : `tailscale serve` le retire puis l'ajoute à l'adresse visée.

Ne jamais utiliser `tailscale funnel` : il publierait l'application sur Internet. Elle répondrait 401, faute de compte, mais serait visible.

Mise à jour : remplacer l'exécutable, puis `systemctl restart llm-usage-monitor`. Retour arrière : remettre le précédent. En dessous de la 1.6.0, remettre aussi une copie de la base d'avant les modèles locaux : cette version ne les connaît pas, et ses pages Sessions et Usage échouent.

## Accès

- `tailscale serve` écrit le compte de l'appareil dans `Tailscale-User-Login` et efface cet en-tête s'il vient du client. Seul le compte de `Tailscale:Login` entre (401 sans compte, 403 pour un autre).
- L'application refuse toute connexion qui ne vient pas de la machine elle-même : elle pourrait écrire l'en-tête. Un programme local le peut aussi : tout compte du serveur a donc accès à l'application.
- Un appareil **tagué** n'a pas de compte : il reçoit 401.
- L'identité suit chaque requête du navigateur : les écritures venant d'un autre site sont refusées (`Sec-Fetch-Site`, sinon `Origin`).
- `/health/live`, `/health/ready`, la SPA et `/conf.js` sont anonymes.

## Durcissement

L'unité isole le service et les CLIs, qui tournent en processus enfants avec les mêmes restrictions : système en lecture seule sauf `/var/lib/llm-monitor`, `/home` et `/root` masqués, aucune capability, appels système limités à `@system-service`, `umask 077`, `MemoryMax=900M`. Pas de `MemoryDenyWriteExecute` : .NET et le CLI `claude` ont un JIT. Si une directive bloque un CLI (`EPERM` dans `journalctl -u llm-usage-monitor`), la lever par `systemctl edit llm-usage-monitor`.

`App:DisabledProviders` (`["Copilot", "Codex"]`, par exemple) coupe un fournisseur sans abonnement : ni lecture, ni carte sur le dashboard, ni panne dans `/health/ready`.

Une variable d'environnement (`Tailscale__Login=...`) remplace le fichier de réglages.

## Supervision

| Sonde | Vérifie | Statut HTTP |
| --- | --- | --- |
| `/health/live` | le process répond | 200 |
| `/health/ready` | base SQLite ; heartbeat Hangfire de moins de 2 min ; par provider, une lecture réussie depuis moins de 3 intervalles | 200 `Healthy` ; 200 `Degraded` si un seul provider est en retard ; 503 `Unhealthy` sinon |

## Données

Tout est dans `/var/lib/llm-monitor/llm-usage-monitor.db` (réglages, historique, déclenchements, tokens). Le token ntfy y est chiffré, mais les clés Data Protection sont dans le même fichier : le lire, ou lire une sauvegarde, révèle le token.

```sh
sudo -u llm-monitor sqlite3 /var/lib/llm-monitor/llm-usage-monitor.db ".backup '/var/lib/llm-monitor/sauvegarde.db'"
```

Ne pas copier le fichier seul pendant que le service tourne : les dernières écritures sont dans `-wal`. Restauration : arrêter le service, remplacer le `.db`, supprimer `-wal` et `-shm`, redémarrer.

| Données | Durée |
| --- | --- |
| `usage_snapshots`, `resets`, `trigger_runs`, `ai_sessions`, `reset_credit_runs` terminés | `App:HistoryRetentionDays` : 730 jours par défaut, jamais moins de 30 |
| `token_usage`, `settings`, `session_setups`, `provider_states`, `model_prices`, `usage_machines`, `data_protection_keys` | sans expiration |

La purge passe au démarrage, puis chaque jour (`SqliteRetention`). Les tâches Hangfire vivent en mémoire : au redémarrage, la première lecture de chaque provider les reprogramme.

## Identifiants des CLIs

Dans le home du service, rafraîchis en place : `.claude/.credentials.json`, `.claude.json`, `.codex/auth.json` et le dossier `.gemini`. Ce sont des secrets. En cas de `authExpired`, arrêter le service, refaire la connexion concernée de l'étape 1, redémarrer.
