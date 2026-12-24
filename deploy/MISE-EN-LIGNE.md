# Mise en ligne, pas à pas

À suivre une fois, dans l'ordre. Le détail de chaque option est dans [README.md](README.md).

## 1. Ce qu'il faut avoir

- [ ] Un **serveur Linux x86-64** (Ubuntu 24.04 LTS par exemple) : 4 Go de mémoire au minimum, **8 Go conseillés** avec n8n et Grafana, 40 Go de disque. Pas de processeur ARM : SQL Server ne le prend pas en charge. Choisir un hébergement dans l'Union européenne simplifie le RGPD.
- [ ] Un **nom de domaine**, avec un enregistrement DNS `A` vers l'adresse IP du serveur (et `AAAA` seulement si le serveur a une adresse IPv6 qui fonctionne).
- [ ] Une **boîte d'envoi** (SMTP) pour les emails de mot de passe oublié et d'assignation.

## 2. Préparer le serveur

- [ ] Se connecter avec une **clé SSH**, puis désactiver la connexion SSH par mot de passe. Garder une session ouverte pendant l'essai, pour ne pas s'enfermer dehors.
- [ ] Dans le pare-feu de l'hébergeur, n'ouvrir que les ports **22, 80 et 443**.
- [ ] Activer les mises à jour de sécurité automatiques : `sudo apt install unattended-upgrades`
- [ ] Installer Docker : `curl -fsSL https://get.docker.com | sudo sh`, puis `sudo usermod -aG docker $USER` et se reconnecter. Ce groupe donne des droits équivalents à root : le réserver aux administrateurs.

## 3. Installer

```bash
git clone https://github.com/maleknaouara1/incident-reporting-system.git
cd incident-reporting-system/deploy
./setup.sh
nano .env          # SMTP_MOCK=false et SMTP_* pour envoyer de vrais emails
docker compose up -d --build
docker compose logs -f api
```

- [ ] Copier `.env` dans un gestionnaire de mots de passe.
- [ ] Ne pas réutiliser les secrets de développement (clé JWT, mot de passe d'application Gmail).

## 4. Vérifier

- [ ] `https://<domaine>` s'ouvre avec un cadenas valide, et `http://` redirige vers `https://`.
- [ ] La connexion Admin fonctionne. **Vider ensuite `ADMIN_EMAIL` et `ADMIN_PASSWORD` dans `.env`.**
- [ ] « Mot de passe oublié » envoie un email dont le lien ouvre bien le site.
- [ ] Un incident créé dans une fenêtre apparaît seul dans une autre (« ● Live » dans l'en-tête).
- [ ] Une pièce jointe s'envoie et se télécharge.

## 5. Protéger les données

- [ ] `./backup.sh`, puis la tâche planifiée chaque nuit (README, section 5).
- [ ] Copier les sauvegardes sur une autre machine.
- [ ] **Essayer une restauration** avant d'accueillir de vrais utilisateurs : créer un incident de test, `./restore.sh backups/<date>`, vérifier qu'il a disparu.
- [ ] Surveiller `https://<domaine>/api/health` avec un service de surveillance externe : Grafana, installé sur le même serveur, ne prévient pas si celui-ci tombe.

## 6. Options

- [ ] n8n : `AUTOMATION_ENABLED=true` et un canal dans `.env`, profil `automation`, puis importer et publier les workflows. « Send test event » doit arriver sur le canal.
- [ ] Grafana : `OTLP_ENDPOINT=http://monitoring:4317`, profil `monitoring`.
- [ ] Conservation des données : regarder l'aperçu (menu Users) avant de régler `RETENTION_MONTHS`. **Irréversible.**

## 7. Avant d'ouvrir aux utilisateurs

- [ ] Informer les utilisateurs du traitement de leurs données (finalité, durée, contact) et l'inscrire au registre des traitements : à valider avec la personne responsable de la protection des données.
- [ ] Créer les comptes Engineer et régler leurs spécialités (menu Users).
- [ ] Prévoir qui reçoit les alertes la nuit et le week-end.
