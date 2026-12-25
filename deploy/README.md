# Déploiement en production (Docker)

> Première mise en ligne ? Suivez la liste pas à pas : [MISE-EN-LIGNE.md](MISE-EN-LIGNE.md). Cette page est la référence complète.

Ce dossier met toute l'application en ligne sur **un seul serveur Linux**, derrière **un seul domaine en HTTPS** :

```
Internet ──HTTPS──> caddy ──> web (nginx : application Angular + relais /api) ──> api (.NET 10) ──> db (SQL Server)
                                                                      migrate (applique les migrations puis s'arrête)
```

- **caddy** obtient et renouvelle automatiquement le certificat HTTPS (Let's Encrypt) et redirige HTTP vers HTTPS.
- **web** sert l'application Angular et relaie `/api/...` vers l'API. Le site et l'API sont donc sur la **même origine** : c'est ce qu'exige le cookie de session `SameSite=Strict`, et cela rend CORS inutile.
- **migrate** met la base à jour à chaque démarrage, avant l'API.
- Seuls les ports **80** et **443** sont ouverts sur Internet. L'API et la base ne sont accessibles que par le réseau interne Docker.

## 1. Prérequis

- Un serveur Linux 64 bits (x86-64) avec **au moins 4 Go de RAM** (SQL Server en demande 2 Go), Docker et le plugin Compose :
  ```bash
  curl -fsSL https://get.docker.com | sh
  ```
- Un **nom de domaine** dont l'enregistrement DNS `A` (et `AAAA` en IPv6) pointe vers l'adresse IP du serveur.
- Les ports **80** et **443** ouverts dans le pare-feu.

## 2. Récupérer le code et configurer

```bash
git clone https://github.com/maleknaouara1/incident-reporting-system.git
cd incident-reporting-system/deploy
./setup.sh
```

`setup.sh` vérifie le serveur (Docker, mémoire, disque, DNS), demande le domaine et le premier compte Admin, **génère tous les secrets** et écrit `.env`, lisible par vous seul. Il refuse de remplacer un `.env` existant. Pour les options (emails, IA, n8n…), éditer ensuite `.env`.

Valeurs **obligatoires** dans `.env` (remplies par `setup.sh`) :

| Variable | Rôle |
|---|---|
| `DOMAIN` | Le domaine public, ex. `incidents.mondomaine.com` |
| `SQL_SA_PASSWORD` | Mot de passe SQL Server : 8 caractères minimum, majuscule, minuscule, chiffre et symbole ; **ni `;` ni guillemets** |
| `JWT_KEY` | Clé de signature des sessions, **32 caractères minimum** : `openssl rand -base64 48` |
| `ADMIN_EMAIL` / `ADMIN_PASSWORD` | Premier compte Admin (créé seulement s'il n'existe aucun Admin) |

Pour envoyer de vrais emails (lien « mot de passe oublié »), mettre `SMTP_MOCK=false` et remplir `SMTP_*` (pour Gmail : un mot de passe d'application de 16 lettres, sans espaces). Sinon les emails sont seulement écrits dans les logs de l'API.

> Ne commitez jamais `.env` : il contient tous les secrets (il est déjà ignoré par git).

### Incidents par email (optionnel)

L'API peut relever une **boîte mail dédiée** (ex. `incidents@mondomaine.com`) toutes les minutes. Chaque email qui signale un problème devient un incident, **classé** (catégorie, priorité) puis **assigné automatiquement** à l'Engineer spécialisé dans la catégorie qui a le moins d'incidents en cours (à défaut, à l'Engineer le moins chargé). L'Engineer reçoit un email, et l'expéditeur un accusé de réception s'il a un compte.

| Variable | Rôle |
|---|---|
| `MAILBOX_ENABLED` | `true` pour activer la relève |
| `MAILBOX_USERNAME` / `MAILBOX_PASSWORD` | Compte IMAP de la boîte (Gmail : mot de passe d'application) |
| `MAILBOX_ALLOW_UNKNOWN_SENDERS` | `false` (recommandé) : seuls les utilisateurs inscrits peuvent ouvrir un incident par email |
| `AI_RULES_ONLY` / `AI_API_KEY` | Classement par règles (gratuit) ou par OpenAI (`AI_RULES_ONLY=false` + clé) |

- Les spécialités se règlent dans l'application : **Users** → puces de catégories sur chaque Engineer.
- Seuls les emails devenus incidents sont marqués comme lus ; les autres (réponses automatiques, newsletters, expéditeurs inconnus, messages sans problème) restent intacts.
- Les emails envoyés par l'application portent l'en-tête `Auto-Submitted`, donc ils ne créent jamais d'incident en boucle.
- Au démarrage, seuls les emails reçus dans les dernières 24 h sont pris en compte (`Mailbox__LookbackHours`).

### Assistant IA et base de connaissances (RAG)

Sans aucune configuration, tout fonctionne **gratuitement et sans envoyer de données à l'extérieur** :
classement par règles FR/EN, recherche par similarité calculée sur le serveur, suggestions qui citent
les incidents déjà résolus. Pour une IA plus fine, mettre `AI_RULES_ONLY=false` et renseigner :

| Variable | Rôle |
|---|---|
| `AI_API_KEY` | Clé de l'API (OpenAI, Mistral, Azure OpenAI…) ; `ollama` pour un modèle local |
| `AI_ENDPOINT` | URL compatible OpenAI, ex. `https://api.openai.com/v1` ou `http://ollama:11434/v1` |
| `AI_MODEL` | Modèle de classement et de suggestion, ex. `gpt-4o-mini` |
| `AI_EMBEDDING_MODEL` | Modèle d'embeddings, ex. `text-embedding-3-small` (vide = calcul local) |

- **Ce que voit l'utilisateur** : en remplissant un incident, les solutions déjà connues ; sur un incident, les incidents similaires et (Engineers/Admins) une **résolution suggérée avec ses sources** et un bouton 👍/👎. Menu **Knowledge** : articles et procédures de l'équipe (visibles par tous ou par le staff seulement).
- **Doublons** : un email qui décrit un incident déjà ouvert (72 h) est ajouté en commentaire à cet incident au lieu d'en créer un nouveau.
- **Garde-fous** : emails, téléphones, IBAN et cartes sont masqués avant tout envoi au modèle ; un texte qui donne des ordres à l'IA (« ignore les instructions… ») est ignoré et classé par les règles ; une réponse invalide du modèle est remplacée par les règles ; les Reporters ne retrouvent jamais les incidents des autres.
- **Mesure** : chaque décision IA est journalisée ; la page Admin **AI quality** montre le taux de classements gardés, les corrections, les attaques détectées et l'avis sur les suggestions.
- Changer de modèle d'embeddings ré-indexe automatiquement la base (en arrière-plan, au démarrage puis toutes les 15 min). L'index tient en mémoire : adapté à une instance unique et à quelques dizaines de milliers d'incidents.
- Avant de passer à un modèle, comparez-le aux règles sur le jeu d'évaluation `tests/IncidentReporting.UnitTests/Evaluation/triage-golden-set.json`.

### Automatisation avec n8n (optionnel)

L'API publie des **événements signés** (création, assignation, changement de statut, SLA dépassé) vers n8n, qui prévient l'équipe sur **Slack, Teams ou Telegram** et poste chaque matin un **résumé**. Les événements sont stockés puis renvoyés automatiquement si n8n est indisponible (jusqu'à 8 tentatives sur ~2 h). Chaque alerte envoyée est notée dans l'historique de l'incident.

**Délais (SLA)**, comptés depuis la déclaration : prise en charge (passage « In Progress ») / résolution — Critical 15 min / 4 h, High 1 h / 8 h, Medium 4 h / 24 h, Low 8 h / 72 h. Un dépassement est inscrit dans l'historique et déclenche une alerte (sauf s'il date de plus d'une heure, par exemple l'arriéré existant au premier démarrage : il est alors seulement noté, pour éviter une avalanche de messages) ; l'application affiche le temps restant sur chaque incident.

1. Dans `.env` : `AUTOMATION_ENABLED=true`, `AUTOMATION_SIGNING_SECRET` et `AUTOMATION_API_KEY` (`openssl rand -hex 32` pour chacun), `N8N_ENCRYPTION_KEY` (idem, à conserver), puis au moins un canal :
   - Slack : `SLACK_WEBHOOK_URL` (Incoming Webhook)
   - Teams : `TEAMS_WEBHOOK_URL` (Workflows → « Post to a channel when a webhook request is received »)
   - Telegram : `TELEGRAM_BOT_TOKEN` (via @BotFather) et `TELEGRAM_CHAT_ID`
2. Démarrer avec le profil : `docker compose --profile automation up -d`
3. Ouvrir n8n **depuis votre poste** par un tunnel SSH (n8n n'est jamais exposé sur Internet) :
   ```bash
   ssh -L 5678:localhost:5678 utilisateur@serveur
   ```
   puis http://localhost:5678 et créer le compte propriétaire.
4. Importer et activer les deux workflows fournis :
   ```bash
   docker compose exec n8n n8n import:workflow --input=/workflows/incident-alerts.json
   docker compose exec n8n n8n import:workflow --input=/workflows/daily-digest.json
   ```
   Puis les **publier** (n8n 2.x) : bouton « Publish » dans chaque workflow, ou
   `docker compose exec n8n n8n publish:workflow --id=<id>` (les id s'affichent avec `n8n list:workflow`).
5. Dans l'application, menu **Automation** (Admin) → **Send test event** : un message « Test event received » doit arriver sur vos canaux.

**Vagues d'incidents et veille externe** (phase 3) :
- 3 signalements similaires venant d'au moins 2 personnes en 30 minutes deviennent un **incident majeur** (assigné, annoncé « 🔥 Major incident ») ; les signalements suivants du même problème s'y rattachent, et résoudre l'incident majeur résout tous ses signalements. Un Engineer peut détacher un signalement rattaché à tort.
- Importer aussi `provider-status.json` (pages de statut GitHub, Cloudflare, Atlassian, Zoom, toutes les 5 min) et `cisa-kev.json` (vulnérabilités activement exploitées, chaque matin). `TECH_WATCHLIST` liste vos technologies : seules les pannes et failles qui les citent sont annoncées ; tout reste visible dans la page **Insights**, et un incident qui cite un fournisseur en panne au même moment l'affiche comme cause possible.

Les workflows se modifient librement dans n8n (filtres, texte, Jira, GitHub…). Toute requête sans signature valide est refusée (401) ; n8n rappelle l'API avec l'en-tête `X-Integration-Key` uniquement sur `/api/integrations/*`.

### Copilote des Engineers et serveur MCP (optionnel)

**Copilote** (page d'un incident, Engineers et Admins) : questions en langage naturel (« cause probable ? », « que vérifier d'abord ? »). L'assistant consulte la base de connaissances, les incidents similaires et les événements externes au moyen d'outils en **lecture seule** ; il ne peut rien modifier et cite ses sources. Il faut un modèle (section « Assistant IA »). Sans modèle, les **brouillons** fonctionnent quand même :
- **réponse au déclarant** : modèle rempli avec les vraies données, à relire, puis « Post as comment » ;
- **post-mortem** (incident résolu) : chronologie, durée, SLA et résolution sont calculés à partir des données, jamais inventés ; le modèle rédige seulement l'analyse (cause, points forts, améliorations). À relire, puis « Save to knowledge base » (article réservé au staff, qui nourrit les suggestions).

Rien n'est envoyé ni enregistré sans clic d'un humain. Un signalement qui contient des instructions destinées à l'IA est signalé et n'est jamais confié au modèle pour un brouillon.

**Serveur MCP** : `MCP_ENABLED=true` et `MCP_API_KEY` (`openssl rand -hex 32`) dans `.env`. Les assistants compatibles se connectent à `https://<DOMAIN>/mcp` avec l'en-tête `Authorization: Bearer <MCP_API_KEY>`, par exemple avec Claude Code :
```bash
claude mcp add --transport http incidents https://<DOMAIN>/mcp --header "Authorization: Bearer <MCP_API_KEY>"
```
Outils fournis, tous en lecture seule : `search_incidents`, `get_incident`, `search_knowledge`, `get_trends`, `get_outside_watch`. Les données personnelles (emails, téléphones, IBAN, cartes) sont masquées et chaque appel est journalisé. La clé donne accès à tous les incidents : la traiter comme un mot de passe.

### Suivi NIS2 des incidents de sécurité

Sur la page d'un incident de catégorie Security, un Engineer peut le déclarer **significatif** (directive NIS2, article 23). L'application calcule alors les échéances : alerte précoce **24 h** et notification **72 h** après la prise de connaissance, rapport final **1 mois** après la notification. Elle prévient l'équipe une fois avant et une fois après chaque échéance (historique, et n8n si activé : réimporter puis publier `incident-alerts.json`), et garde la date et la référence de chaque envoi.

L'application **n'envoie rien à l'autorité** : le dépôt se fait sur le portail de votre CSIRT national. Que votre organisation soit concernée, ou qu'un incident soit « significatif », reste une décision humaine à valider avec votre juriste (la transposition nationale peut ajouter des règles).

### Données personnelles (RGPD)

- **Export** : chacun télécharge ses données (bouton « My data ») ; un Admin peut le faire pour un utilisateur (menu Users).
- **Effacement** (Admin, menu Users) : le compte devient « Former user », son nom et son email sont masqués partout dans les incidents, les fichiers qu'il a envoyés sont supprimés. **Irréversible** ; il faut retaper l'email du compte.
- **Conservation** : avec `RETENTION_MONTHS=24`, les incidents résolus ou fermés depuis plus de 24 mois perdent leurs données personnelles et leurs fichiers, chaque jour. Désactivé par défaut car **irréversible** : vérifier d'abord l'effet avec l'aperçu (menu Users).

Limites à connaître : les noms de personnes **sans compte**, écrits en texte libre, ne sont pas reconnus ; les articles de la base de connaissances et les messages déjà envoyés sur Slack/Teams/Telegram ne sont pas modifiés ; les sauvegardes gardent les anciennes données jusqu'à leur expiration.

### Supervision avec Grafana (optionnel)

L'API publie traces et métriques au format **OpenTelemetry**. Dans `.env` : `OTLP_ENDPOINT=http://monitoring:4317` et un `GRAFANA_PASSWORD`, puis :
```bash
docker compose --profile monitoring up -d
ssh -L 3000:localhost:3000 utilisateur@serveur   # depuis votre poste
```
Ouvrir http://localhost:3000 (utilisateur `admin`), tableau « Incident Reporting » : incidents, SLA manqués, temps de réponse, erreurs, décisions de l'IA, livraisons n8n. Les métriques ne contiennent ni identifiant, ni nom, ni texte. L'image `otel-lgtm` convient à un petit serveur (prévoir ~1 Go de mémoire) ; `OTLP_ENDPOINT` accepte aussi tout autre service compatible.

## 3. Démarrer

```bash
docker compose up -d --build
```

Le premier démarrage prend quelques minutes (construction des images, démarrage de SQL Server, migrations, certificat HTTPS). Suivre l'avancement :

```bash
docker compose ps
docker compose logs -f api
```

Puis ouvrir `https://<DOMAIN>` et se connecter avec le compte Admin. **Ensuite, supprimer `ADMIN_EMAIL` et `ADMIN_PASSWORD` de `.env`** (le compte existe désormais en base).

## 4. Mettre à jour

```bash
cd incident-reporting-system/deploy
./backup.sh
git pull
docker compose up -d --build
```

Avec des options, garder les mêmes profils : `docker compose --profile automation --profile monitoring up -d --build`.

L'image du site est reconstruite depuis la branche `main` du dépôt Angular sur GitHub. Les migrations de base s'appliquent automatiquement avant le redémarrage de l'API.

**Revenir en arrière** si une version pose problème : `git log --oneline` pour trouver la version précédente, puis

```bash
git checkout <version>
docker compose up -d --build
./restore.sh backups/<sauvegarde faite avant la mise à jour>   # si la mise à jour contenait une migration
```

Le site (Angular) vient toujours de sa branche `main` : pour le figer aussi, mettre dans `.env`
`WEB_CONTEXT=https://github.com/maleknaouara1/incident-reporting-angular.git#<version>`. Revenir ensuite sur `main` avec `git checkout main`.

## 5. Sauvegardes

Les données vivent dans des volumes Docker :

| Volume | Contenu |
|---|---|
| `incident-reporting_sqldata` | Base SQL Server |
| `incident-reporting_attachments` | Pièces jointes des incidents |
| `incident-reporting_caddy_data` | Certificats HTTPS |

```bash
./backup.sh                                  # base + pièces jointes dans backups/<date>
./restore.sh backups/2026-12-24-030000       # remet les données de cette date
```

- `backup.sh` fonctionne pendant que l'application tourne, vérifie le fichier produit et supprime les sauvegardes de plus de **14 jours** (`BACKUP_KEEP_DAYS=30 ./backup.sh` pour changer).
- `restore.sh` demande une confirmation, sauvegarde d'abord les données actuelles, puis remplace **tout** et applique les migrations manquantes. L'application est coupée pendant l'opération.

Chaque nuit à 3 h (`crontab -e`, en adaptant le chemin) :

```
0 3 * * * cd /home/utilisateur/incident-reporting-system/deploy && ./backup.sh >> backups.log 2>&1
```

- **Copier les sauvegardes sur une autre machine** : sur le même serveur, elles disparaissent avec lui. Depuis un autre poste : `rsync -a utilisateur@serveur:incident-reporting-system/deploy/backups/ ./backups/`.
- Elles contiennent des **données personnelles** en clair : les garder sur un disque chiffré, et ne pas les conserver plus longtemps que nécessaire (une donnée effacée dans l'application y reste jusqu'à leur suppression).
- **Non sauvegardés** : `.env` (en garder une copie dans un gestionnaire de mots de passe), les réglages faits dans n8n (exporter les workflows modifiés) et l'historique Grafana.

## 6. Points de sécurité

- **Changer les secrets** de développement : la clé JWT, et le mot de passe d'application Gmail s'il a déjà été exposé.
- L'API fait confiance aux en-têtes `X-Forwarded-*` (`ReverseProxy__Enabled=true`) **uniquement** parce qu'elle n'est joignable que par le réseau Docker. Ne publiez jamais son port 8080 sur Internet.
- L'API se connecte à la base avec le compte `sa`. Pour aller plus loin, créer un utilisateur SQL dédié avec les seuls droits sur `IncidentReportingDb`.
- Après la mise en production, chaque utilisateur doit **se reconnecter une fois** (le jeton de renouvellement est passé dans un cookie HttpOnly).
- SQL Server **Express** est gratuit mais limité à 10 Go par base ; au-delà, une licence est nécessaire.

## Dépannage

| Symptôme | Piste |
|---|---|
| `migrate` en erreur | `docker compose logs migrate` : souvent un `SQL_SA_PASSWORD` invalide ou contenant `;` |
| `caddy` : « address already in use » | Un autre serveur web occupe le port 80 ou 443 : `sudo ss -ltnp`, puis l'arrêter |
| Pas de certificat HTTPS | Le DNS doit pointer vers le serveur et les ports 80/443 être ouverts ; voir `docker compose logs caddy` |
| `api` redémarre en boucle | `docker compose logs api` : souvent `JWT_KEY` manquant ou trop court |
| Erreur 502 juste après une mise à jour | Normal quelques secondes ; sinon `docker compose logs api` |
| Emails non reçus | `SMTP_MOCK=false` ? Sinon voir les erreurs SMTP dans `docker compose logs api` |
