# Prompt — Rapatriement des projets pour la roadmap d'intégration (V8)

> À transmettre à la personne qui a accès au serveur des projets. Le texte ci-dessous est à donner tel quel à un
> assistant IA qui a accès aux fichiers (Claude Code, par exemple), ou à suivre à la main. L'assistant demande
> d'abord le chemin du serveur. Le dossier `SIA CHECKER\Roadmap` a été préparé le 30.11.2026.

---

## Contexte

L'équipe BIM de HRS alimente une base de données de projets (surfaces SIA 416, ratios, carte d'identité des projets)
avec l'outil interne SIA Check. Pour intégrer les projets à plusieurs, nous montons une **roadmap d'intégration** :
un répertoire par projet, préparé à l'avance, avec la maquette et toutes les informations utiles. L'outil lira ensuite
ces répertoires pour afficher la liste des projets à traiter et leur état.

Les projets à rapatrier sont ceux des dossiers **« Offres A »** et **« Offres B »** de SharePoint de calculation, sur un
serveur que l'utilisateur va t'indiquer.

## Étape 0 — Avant de commencer (obligatoire)

1. **Demande à l'utilisateur le chemin du serveur à analyser** : le dossier qui contient « Offres A » et
   « Offres B », ou le chemin de chacun des deux dossiers (lecteur réseau `\\serveur\…`, lettre de lecteur
   ou dossier synchronisé). **Ne commence rien tant que tu ne l'as pas.** Ne devine pas ce chemin.
2. **Vérifie que tu peux lire ces dossiers** et donne à l'utilisateur un premier aperçu : nombre de sous-dossiers dans
   B05 et dans B09, et quelques noms. Si un dossier est vide ou illisible, arrête-toi et dis-le.
3. **Trouve le dossier de destination** `SIA CHECKER` sur le poste. En général :
   `C:\Users\<identifiant>\HRS Real Estate AG\<bibliothèque partagée>\SIA CHECKER`. Il doit contenir `Base\` et
   `Roadmap\`. S'il est introuvable, demande à l'utilisateur de synchroniser la bibliothèque SharePoint
   « <bibliothèque partagée> » (bouton « Synchroniser » dans SharePoint), puis recommence.
4. **Annonce ton plan** à l'utilisateur (nombre de projets, volume à copier estimé) et attends son accord avant de
   copier quoi que ce soit.

## Destination

La bibliothèque SharePoint **« <bibliothèque partagée> »**, dossier **`SIA CHECKER`**, synchronisée sur le poste par
OneDrive. Le dossier `SIA CHECKER\Roadmap\` est **déjà prêt** : tu n'as plus qu'à le remplir.

```
SIA CHECKER\
  Base\                      NE PAS TOUCHER (base de données, vide au départ : on repart de zéro)
  Benchmark Admin\           NE PAS TOUCHER
  Benchmark Light\           NE PAS TOUCHER
  DEV\                       NE PAS TOUCHER, NE PAS EN TENIR COMPTE (ancienne base d'essai)
  Roadmap\                   déjà créé
    LISEZMOI.md              déjà créé : rappel des règles
    inventaire.csv           déjà créé, avec la ligne d'en-tête : ajoute une ligne par projet
    _modele\reperage.json    déjà créé : modèle à copier dans chaque répertoire de projet
    Projets\                 déjà créé, vide
      <ID>-<Commune>_<Nom>\  à créer, un par projet
        reperage.json        copie remplie du modèle (format plus bas)
        maquette\            la ou les maquettes retenues
        sources\             les documents qui renseignent la carte d'identité
    rapport_rapatriement.md  à créer : ton compte rendu
```

## Ce qu'il faut faire

1. **Inventorier** tous les projets de B05 et de B09, y compris ceux sans maquette. Un projet = un numéro HRS (ID à
   4 chiffres, souvent écrit « 4321.00 »). Si un projet apparaît dans les deux dossiers, une seule ligne, avec les deux
   origines.
2. **Repérer les projets déjà dans la base :** lister les fichiers `SIA CHECKER\Base\MDP-<ID>*.xlsx` (la base part
   vide, la liste sera sans doute vide ; **ignorer `SIA CHECKER\DEV\`**, ancienne base d'essai). Un projet déjà
   dans la base est inventorié (`deja_dans_base = oui`) mais **on ne crée son répertoire que si le serveur a une
   maquette plus complète** que celle de la base (bâtiments en plus) ; le signaler dans le rapport.
3. **Pour chaque autre projet ayant une maquette**, créer `Roadmap\Projets\<ID>-<Commune>_<Nom>\` (sans accents ni
   espaces, `_` à la place, ex. `4321-Fribourg_Beta`) et y **copier** (jamais déplacer) :
   - **`maquette\`** — par ordre de préférence :
     - **TREEGRAM** : les exports Treegram du projet (`<ID>-SurfacesNettes*.xlsx`, `<ID>-SurfacesBrutes*.xlsx`,
       `<ID>-SurfacesFacades*.xlsx`, `<ID>-USPI-*.xlsx`) et, s'il existe, le projet Treegram lui-même ;
     - **IFC** : les maquettes **architecte** (`ARC` dans le nom), une par bâtiment, **dernier indice seulement**
       (`… #96.ifc` plutôt que `… #95.ifc`). Pas de maquettes structure, CVSE ou d'autres disciplines.
     - Si les deux existent, copier les deux ; le type du projet est alors TREEGRAM.
     - S'il n'y a qu'une maquette native (Revit `.rvt`, ArchiCAD `.pln`), ne pas la copier : la noter dans
       `reperage.json` (chemin, taille) et dans le rapport.
   - **`sources\`** — les documents qui renseignent la carte d'identité, s'ils existent :
     fiche projet HRS, tableaux de surfaces SIA 416 et tableaux des logements, descriptif des travaux, plan de
     situation, plans d'architecture **en PDF** (pas les DWG), permis de construire, plaquette commerciale, extrait du
     plan de quartier (PQ / PPA / PLQ). Garder les noms de fichiers d'origine.
4. **Remplir `reperage.json`** pour chaque répertoire créé (copie de `Roadmap\_modele\reperage.json`, sans changer
   les noms des champs), en lisant les documents copiés. Ne mettre que ce qui est
   écrit dans un document, avec sa source ; ne rien inventer, laisser `null` si l'information n'est pas trouvée.
5. **Écrire `inventaire.csv`** et **`rapport_rapatriement.md`**.

## Format de `reperage.json`

Les dates en ISO (`AAAA-MM-JJ`), les nombres sans séparateur de milliers, l'encodage UTF-8.

```json
{
  "version": 1,
  "id": "4321",
  "nom": "Beta",
  "commune": "Fribourg",
  "canton": "FR",
  "origine": [
    { "dossier": "Offres A", "chemin": "<chemin complet sur le serveur>" }
  ],
  "type": "IFC",
  "maquettes": [
    { "fichier": "maquette/Beta_ARC.ifc", "chemin_origine": "<chemin sur le serveur>",
      "taille_octets": 222232851, "modifie_le": "2025-06-12", "batiment": "E" }
  ],
  "maquettes_natives_non_copiees": [],
  "carte": {
    "adresse":                 { "valeur": null, "source": null },
    "architecte":              { "valeur": null, "source": null },
    "maitre_ouvrage":          { "valeur": null, "source": null },
    "categorie_ouvrage":       { "valeur": null, "source": null },
    "type_intervention":       { "valeur": null, "source": null },
    "phase":                   { "valeur": null, "source": null },
    "annee_realisation":       { "valeur": null, "source": null },
    "nombre_batiments":        { "valeur": null, "source": null },
    "nombre_logements":        { "valeur": null, "source": null },
    "mix_typologique":         { "valeur": null, "source": null },
    "places_voiture":          { "valeur": null, "source": null },
    "places_velo":             { "valeur": null, "source": null },
    "type_stationnement":      { "valeur": null, "source": null },
    "surface_terrain_m2":      { "valeur": null, "source": null },
    "parcelles":               { "valeur": null, "source": null },
    "operation_ensemble":      { "valeur": null, "source": null },
    "logements_operation":     { "valeur": null, "source": null },
    "surface_operation_m2":    { "valeur": null, "source": null },
    "systeme_constructif":     { "valeur": null, "source": null },
    "mode_commercialisation":  { "valeur": null, "source": null },
    "label_energetique":       { "valeur": null, "source": null }
  },
  "documents": [
    { "fichier": "sources/Fiche projet.pdf", "nature": "fiche_projet" }
  ],
  "remarques": ""
}
```

- `type` : `TREEGRAM`, `IFC` ou `SANS_MAQUETTE`.
- `source` d'un champ de la carte : le fichier de `sources\` et l'endroit (`"sources/Fiche projet.pdf, p. 2"`,
  `"sources/Surfaces.xlsx, feuille Logements"`).
- `nature` d'un document : `fiche_projet`, `tableau_sia416`, `tableau_logements`, `descriptif`, `plan_situation`,
  `plans_architecture`, `permis`, `plaquette`, `plan_quartier`, `autre`.
- `categorie_ouvrage`, `type_intervention`, `phase` : recopier le libellé tel qu'il est écrit dans le document ; la
  correspondance avec les listes de la base se fera dans l'outil.

## Format de `inventaire.csv`

Le fichier existe déjà avec sa ligne d'en-tête : la garder telle quelle et ajouter les lignes en dessous.
Séparateur `;`, UTF-8, une ligne par projet (y compris sans maquette et déjà dans la base) :

```
id;nom;commune;canton;dossier_origine;chemin_origine;type;deja_dans_base;repertoire_cree;maquettes;taille_maquettes_mo;remarques
```

## Règles

- **Copier, jamais déplacer ni modifier** les fichiers du serveur.
- **Ne rien écrire dans `Base\`, `Benchmark Admin\`, `Benchmark Light\`, `DEV\`**, ni modifier `LISEZMOI.md` ou
  `_modele\`.
- **Ne pas créer de fichier `etat.json`** : c'est l'outil SIA Check qui le gère (qui traite quel projet).
- Si un répertoire de projet existe déjà dans `Roadmap\Projets\`, ne pas l'écraser : compléter ce qui manque et le
  signaler dans le rapport.
- Les données sont **confidentielles** : ne les copier nulle part ailleurs que dans `SIA CHECKER\Roadmap\`, ne les
  envoyer à aucun service externe.
- Volume : les IFC peuvent peser plusieurs Go. Avant de copier, annoncer le volume total prévu dans le rapport ; à la
  fin, vérifier dans OneDrive que la synchronisation est terminée (aucune icône de synchronisation en cours).

## Compte rendu attendu (`rapport_rapatriement.md`)

- Nombre de projets trouvés dans B05 et B09, combien avec maquette (TREEGRAM / IFC), combien sans, combien déjà dans
  la base.
- Volume copié.
- Les cas à trancher : maquette native seule, plusieurs versions sans indice clair, ID introuvable, projet en double,
  projet de la base dont le serveur a une maquette plus complète.
- Les dossiers qui n'ont pas pu être lus (droits, chemins trop longs…).
