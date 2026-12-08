# V8_PLAN — Roadmap d'intégration des projets

> Statut : terminée le 08.12.2026, publiée en version 8.0.0. Ce qui manque est repris en V8.1 (fin du fichier).
> Source : demande du 27.11.2026. Les coûts et revenus, prévus en V8, passent en V9 (docs/ROADMAP.md).

## Objectif

Faire entrer dans la base, à plusieurs et en même temps, tous les projets HRS qui ont une maquette exploitable. Il faut
trois choses pour cela :

1. **Repérer** les projets dans le SharePoint de calculation (dossiers « Offres A » et « Offres B »).
2. **Préparer** un répertoire par projet dans le dossier partagé, avec la maquette et tout ce que le repérage a trouvé
   pour la carte d'identité.
3. **Suivre** l'avancement dans un module « Roadmap » de SIA Check, partagé par toute l'équipe : état de chaque projet
   (à traiter, en cours, traité), « En traitement par XX », assignation, type TREEGRAM ou IFC.

## 0. Dossier partagé : SIA CHECKER

Le 27.11.2026, la base quitte définitivement `DEV DET` pour
`<bibliothèque partagée>\SIA CHECKER` (le dossier a été renommé, le contenu est le même).

Le 30.11.2026, la base d'essai (11 MDP, maquettes MAQ, fiches SIG, versions HTML) est rangée dans `SIA CHECKER\DEV\`
(`Base`, `Benchmark Admin`, `Benchmark Light`, même organisation). **La base de production repart de zéro** :
`Base`, `Benchmark Admin` et `Benchmark Light` sont vides, les dossiers sont gardés en place (droits SharePoint
inchangés). Pour consulter la base DEV dans SIA Check, choisir `SIA CHECKER\DEV\Base` comme dossier de la base ; les
versions HTML se publient alors dans `DEV\Benchmark …`.

```
SIA CHECKER\
  Base\                      MDP-<id>.xlsx, MAQ-<id>.json.gz, SIG-<id>.json   (production, vide au 30.11.2026)
  Benchmark Admin\           version HTML complète
  Benchmark Light\           version HTML diffusée
  DEV\                       ancienne base d'essai : Base\, Benchmark Admin\, Benchmark Light\
  Roadmap\
    inventaire.csv           liste des projets repérés (rapatriement initial, puis repérage)
    equipe.json              personnes de l'équipe (identifiant Windows, nom affiché)
    Projets\
      <Nom du projet>\       nom unique (voir « Identifiant des projets »)
        reperage.json        fiche de repérage (partie 1)
        etat.json            état partagé du projet (partie 2), écrit par l'app
        maquette\            IFC ARC retenues, ou exports Treegram
        sources\             documents qui renseignent la carte d'identité (fiche projet, tableaux SIA, descriptif…)
        travail\             projet de génération IFC (.siagen) ou dossier Treegram de travail
```

- L'app trouve déjà « Benchmark Admin » et « Benchmark Light » à partir du dossier de la base : seul le réglage
  `BenchmarkFolder` passe à `SIA CHECKER\Base`. Le dossier de la roadmap s'en déduit de la même façon (`..\Roadmap`).
- Une seule racine partagée : tous les utilisateurs de l'app doivent pouvoir écrire dans `Base` et dans `Roadmap`.
- Les données restent confidentielles : rien de ce dossier ne va dans le dépôt public.

### Identifiant des projets (décision du 04.12.2026)

- **Le nom du projet devient la clé**, et il doit être **unique** dans la base : il faut un contrôle de doublon à
  l'ajout dans la base, à la création d'un répertoire de roadmap et au renommage.
- **L'ID HRS (code affaire, « 4321.00 ») devient facultatif.** Il est renseigné quand on le connaît. Les dossiers
  d'offres n'en ont pas, et le scan ne le devine qu'imparfaitement.
- Source de référence pour les ID et les infos de base : le tableau « Liste projets pour Benchmarks Plannification »
  (219 projets). Il donne le code affaire, le lieu, le statut (fini / en cours EXE / DEV), l'affectation, la SBP, le
  terrain, les logements, les places de parc et l'état de la documentation (plaquette, fiche réf.).
- Adapté dans SIA Check le 04.12.2026 :
  - **clé d'un projet de la base** (moteur `benchmark._id`, app `BenchmarkBase.Key`) : l'ID HRS s'il existe (feuille
    InfosProjet, sinon numéro du fichier `MDP-1778…`), sinon le slug du nom du fichier (`MDP-Beta.xlsx` →
    `beta`). Elle nomme `MAQ-<clé>` et `SIG-<clé>`. L'ID HRS seul est publié dans `infos.id_hrs` ;
  - un MDP sans ID s'appelle `MDP-<Nom>.xlsx` (`MDP-_<Nom>` si le nom commence par un chiffre) ;
  - **doublon de nom** (même slug) : le moteur le signale dans les erreurs de la base ; l'app refuse l'ajout à la base,
    l'enregistrement d'une identité et prévient dans la fiche projet ;
  - fiche identité : « ID projet HRS » facultatif ; le nom suffit pour un MDP de travail. Un ID manquant peut être
    ajouté à un MDP de la base (sa maquette et ses données SIG suivent la nouvelle clé) ; un ID présent ne change pas ;
  - projet local ↔ base : même ID HRS, sinon même nom. Dashboard : l'ID HRS est affiché, vide s'il manque ;
  - reste à faire : le contrôle de doublon à la création d'un répertoire de roadmap (partie 2).

## 1. Repérage dans SharePoint de calculation (étape 1)

**Mise à jour du 04.12.2026 :** la source est le serveur `X:\OFFRES` (dossiers « Offres A », avec « 2011 - 2019 », et
« Offres B\DEV »), lu directement par l'utilisateur. Ce sont des dossiers **d'offres** (calculation), nommés
« année_canton_commune_nom », sans export Treegram. Le scan, en lecture seule, a produit
`SIA CHECKER\Roadmap\Rapport scan CALC.xlsx` :
- 200 projets, avec l'état des IFC (architecte, calculation HRS, autres disciplines, natif seul), l'état des plans PDF et
  la fiche d'ouverture d'offre ;
- le rapprochement avec la liste HRS et une proposition de classement de 1 à 5 ;
- les projets de la liste absents de B5/B9.

Depuis le 04.12.2026, la chaîne d'analyse est le module `sia_check.roadmap`, lancé par
`python -m sia_check.roadmap --reglages <SIA CHECKER\Roadmap\roadmap.json>`. Le fichier de réglages contient les
racines du serveur et les décisions de l'utilisateur. Les caches (listage, lectures) restent dans
`%LOCALAPPDATA%\SiaCheckViewer\roadmap-scan\`. La méthode est décrite étape par étape dans
docs/V8_PIPELINE_ANALYSE.md. Le
prompt de rapatriement (docs/V8_PROMPT_RAPATRIEMENT.md) n'est plus utilisé.

**État au 30.11.2026 :** dans le site SharePoint de calculation, les dossiers des offres sont vides ;
les projets sont sur un serveur auquel l'équipe BIM n'a pas accès. Le **rapatriement initial** est confié à une
personne qui y a accès, avec le prompt docs/V8_PROMPT_RAPATRIEMENT.md : elle crée les répertoires de projet,
`reperage.json` (format fixé dans le prompt), `inventaire.csv` et un rapport. Le prompt demande d'abord le chemin
du serveur. Le squelette de `SIA CHECKER\Roadmap` a été créé le 30.11.2026 : `LISEZMOI.md`, `inventaire.csv`
(en-tête seule), `_modele\reperage.json`, `Projets\` vide. Le repérage automatique ci-dessous
servira aux relances, une fois la source définitive connue.

Le dossier des projets de référence analysés de SharePoint de calculation, déjà accessible, suit un modèle
de sous-dossiers (`10-Maquettes BIM` pour les IFC, `4-Minage des donnees du projet` pour les exports Treegram,
`1-Fiche projet HRS`, `2-Surfaces SIA 416-Tableaux logements`, `3-Descriptif des travaux`, plans de 5 à 9). Ses
projets sont presque tous déjà dans la base.

- **Accès :** la bibliothèque SharePoint de calculation synchronisée sur le poste (OneDrive, fichiers à la demande). Parcourir
  l'arborescence ne télécharge rien ; seules les maquettes retenues sont téléchargées, au moment de la copie.
- **Moteur :** `sia_check.roadmap` (Python, comme le reste du moteur), lancé par
  `sia-check --roadmap-scan <racine SharePoint de calculation> --roadmap <SIA CHECKER\Roadmap>`, et dans l'app par un bouton
  « Mettre à jour l'inventaire ».
- **Pour chaque projet repéré :**
  - ID (numéro HRS), nom, dossier source (B05 ou B09) et chemin ;
  - **type** : TREEGRAM si un projet ou des exports Treegram existent, sinon IFC si une maquette ARC existe, sinon
    « Sans maquette » (listé, mais pas à traiter) ;
  - fichiers candidats : IFC ARC (dernier indice « #NN » par bâtiment), exports Treegram, avec taille et date ;
  - **infos pour la carte d'identité** trouvées en chemin (nom, adresse, commune, canton, architecte, phase, opération
    d'ensemble, logements, places…), chacune avec son fichier source et l'origine « Repérage », à confirmer dans la
    fiche projet comme les propositions de l'IA ;
  - déjà dans la base ? (un `MDP-<id>` existe dans `Base`) : alors état « Traité » d'office.
- **Répertoire du projet :** créé à la première détection ; la maquette retenue y est copiée (`maquette\`), avec la
  fiche `reperage.json`.
- **Relance :** un nouveau repérage complète l'inventaire (nouveaux projets, nouvelles maquettes signalées) sans jamais
  toucher à `etat.json` ni au dossier `travail\`.

## 2. État partagé entre plusieurs personnes

> **Livré le 07.12.2026** (module Roadmap de l'app, `Services/Roadmap.cs`). Écarts avec le texte ci-dessous, décidés
> ce jour-là : le suivi est rangé dans `Roadmap\Suivi\<clé>.json` (un fichier par projet, sans créer de répertoire de
> projet d'avance) ; l'équipe dans `Roadmap\Equipe\<login>.json` (un fichier par personne) ; un quatrième état,
> **Écarté**, avec sa raison. Rafraîchissement : relecture toutes les 30 s et bouton Relire (pas de surveillance du
> dossier). Le nom affiché vient du login Windows (« prenom.nom » → « Prénom Nom »).

Un petit fichier `etat.json` par projet, dans son répertoire, synchronisé par OneDrive. Chacun n'écrit que le fichier
du projet qu'il prend : deux personnes sur deux projets ne se gênent jamais.

```json
{
  "etat": "en_cours",              // a_traiter | en_cours | traite
  "assigne_a": "jdupont",          // optionnel : à qui le projet est confié
  "pris_par": "pnom",          // qui le traite en ce moment (« En traitement par XX »)
  "depuis": "27.11.2026 10:42",
  "revision": 7,
  "historique": [{ "etat": "en_cours", "par": "pnom", "date": "…", "note": "" }]
}
```

- **Identité :** identifiant Windows, nom affiché tiré du compte HRS. `equipe.json` liste les personnes qui ont ouvert
  la roadmap ; on y choisit à qui assigner un projet.
- **Prendre un projet :** l'app relit `etat.json` juste avant d'écrire. Si quelqu'un l'a pris entre-temps
  (`revision` changée), elle refuse et affiche « En traitement par XX ».
- **Conflits OneDrive :** si deux personnes écrivent le même fichier hors ligne, OneDrive crée une copie
  (`etat-<PC>.json`). L'app la détecte, signale le conflit sur la ligne du projet et garde la version la plus récente.
- **Rafraîchissement :** surveillance du dossier, plus une relecture toutes les 30 s. La synchronisation OneDrive
  ajoute quelques secondes à une minute de délai.

## 3. Module Roadmap dans SIA Check

> **Livré le 07.12.2026.** Bouton « Roadmap » de la colonne Minage de données ; page plein écran. Le dossier de la
> roadmap est déduit du dossier de la base (`SIA CHECKER\Base` ou `SIA CHECKER\DEV\Base` → `SIA CHECKER\Roadmap`), ou
> choisi. La liste lit `inventaire.json` (écrit par `sia-check --roadmap`) : état roadmap (Treegram, BIM OK, Plan,
> Minimum, avec la précision IFC ATTIC / à exporter / à compléter), IFC, plans, infos, suivi, depuis.
> - **Démarrer** : IFC exploitable → fiche projet préremplie (nom, commune, canton, code, IFC du serveur lu sans
>   modification), projet généré dans `Roadmap\Projets\<Nom>` (nom unique : la fiche refuse un dossier existant) ;
>   affaire Easy-KUTCH → le dossier de l'affaire s'ouvre ; sinon le dossier du projet sur le serveur. Projet déjà créé :
>   « Ouvrir ». Le retour à l'accueil d'un projet ouvert depuis la roadmap ramène à la roadmap.
> - Clic droit : Créer le projet SIA Check… (IFC exporté ou dossier Treegram), Assigner à, Libérer… / Rouvrir, Historique…, Marquer
>   traité, Écarter…, ouvrir le dossier du serveur ou de l'affaire Easy-KUTCH.
> - **Traité** tout seul quand le projet créé depuis la roadmap est ajouté à la base (« Ajouter à la base »).
> - Filtres : texte, catégorie, suivi, origine, personne (« Mes projets ») ; avancement traités / traitables (hors
>   Minimum non atteint et écartés).
> - Mise à jour : « Mettre à jour l'inventaire » (serveur relu, en lecture seule, arrêt possible et reprise) et
>   « Recalculer » (caches seuls). Les caches sont ceux de la personne qui lance : un autre poste repart du serveur.
> - **Fiche préremplie avec la carte d'identité du scan** (ajout du 07.12.2026) : le moteur écrit dans l'inventaire,
>   pour chaque projet, ce que la fiche d'ouverture et la liste HRS (rapprochement sûr) disent : nom, commune, canton,
>   adresse (rue et localité de la « Situation du bâtiment »), terrain, type de bâtiment, type de projet, unité de
>   référence, affectations, logements, maître d'ouvrage. L'app en remplit la fiche du projet créé ; typologie et type
>   d'intervention ne sont proposés que s'ils se déduisent sans ambiguïté (« Construction / Assainissement », intitulé
>   du modèle de fiche, ne donne rien). Sans carte d'identité, le nom de la ligne donne nom, commune et canton.
> - **Libérer un projet en cours** (ajout du 07.12.2026). Le bouton est sur la ligne de son projet (clic droit pour
>   celui d'un autre), et dans le clic droit d'un projet de l'accueil rangé dans Roadmap\Projets.
>   - Le projet repasse « À traiter » et rien n'est supprimé. Le projet créé reste dans Roadmap\Projets avec ses
>     décisions (`generation\decisions.json`).
>   - La note facultative « Où en êtes-vous ? » et l'avancement (espaces tranchés sur ceux à trancher) entrent dans
>     l'historique.
>   - La ligne affiche « libéré par … » et le bouton « Reprendre ». Qui reprend, soi-même ou un collègue, rouvre le
>     projet là où il en était et le passe « en cours » à son nom.
>   - « Historique » (icône sur la ligne, ou clic droit) montre le statut, le projet créé, l'avancement, la dernière
>     modification et tous les événements avec leurs notes.
>   - Le suivi note le projet relativement à la roadmap (`Projets\X`) : le dossier synchronisé d'un collègue a un
>     autre chemin. Un ancien chemin absolu est retrouvé dans Projets.
> - Reste ouvert : le pipeline des projets Plan (PDF) ; l'export des IFC ATTIC.

Un nouvel onglet de l'accueil, à côté des projets récents et de la base.

- **Liste** de tous les projets de l'inventaire : ID, nom, type (badge TREEGRAM / IFC), source (B05 / B09), état,
  « En traitement par XX » ou « Assigné à XX », depuis quand, maquette trouvée.
- **Filtres :** état, type, source, « mes projets », personne assignée ; compteur d'avancement (traités / total).
- **Actions** (boutons et clic droit, comme l'accueil) :
  - **Démarrer** : le projet passe « en cours, par moi » et s'ouvre. Pour un projet IFC, la génération est lancée sur
    la maquette de `maquette\`, dans `travail\`. Pour un projet Treegram, le dossier Treegram s'ouvre ;
  - **Assigner à…** ;
  - **Libérer** : retour à « à traiter » (le travail de `travail\` est gardé) ;
  - **Marquer traité** : se fait tout seul quand le projet est ajouté à la base (« Ajouter à la base ») ;
  - ouvrir le dossier du projet, voir la fiche de repérage, mettre à jour l'inventaire.
- La fiche « Identité du projet » est préremplie avec les infos du repérage (origine « Repérage », à confirmer).

## 4. Tests

- Moteur : repérage sur une arborescence factice (B05, B09, IFC ARC à plusieurs indices, Treegram, sans maquette,
  projet déjà dans la base) ; relance sans perte d'état.
- App : prise d'un projet déjà pris (révision changée), copie de conflit OneDrive, passage à « traité » à l'ajout dans la
  base, réglage de la base déduit vers `Roadmap`.

## Tranché pendant la V8

- Règles de repérage : la chaîne du moteur `sia_check.roadmap` (docs/V8_PIPELINE_ANALYSE.md), lue sur le serveur des
  offres en lecture seule.
- Quatrième état « Écarté », avec sa raison : oui (07.12.2026).
- Les IFC ne sont pas copiés : l'inventaire note leur chemin et la génération les lit sur le serveur, sans les modifier.
- Un projet en cours peut être libéré puis repris par n'importe qui. Les décisions sur les espaces d'un projet généré
  sont rangées dans son dossier, donc partagées (07.12.2026).

## V8.1 — ce qui reste (après la 8.0.0)

- **Projets Plan (PDF)** : chaîne de traitement des projets sans maquette exploitable, à partir des plans.
- **IFC ATTIC** : export des maquettes depuis les affaires Easy-KUTCH (aujourd'hui à la main), puis génération.
- **Reprise d'un projet Treegram par un collègue** : les décisions de correction et les revues IA restent dans le
  profil de chaque utilisateur (`%APPDATA%\SiaCheckViewer`). À ranger dans le dossier du projet ?
- Le champ Phase de la fiche n'a pas de source au scan : à saisir.
- Les paragraphes « travail\ » et « maquette\ » de la partie 3 décrivent la première idée (copie des maquettes) : à
  réécrire selon ce qui est livré.
