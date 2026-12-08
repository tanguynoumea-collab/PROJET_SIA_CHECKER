# V8 : pipeline d'analyse d'un dossier serveur (roadmap d'intégration)

Mise à plat, le 04.12.2026, de la chaîne qui a classé les 200 projets de `X:\OFFRES` (Offres A, Offres B)
dans `SIA CHECKER\Roadmap\Tableau roadmap CALC.xlsx`. But : appliquer la même analyse aux autres dossiers du serveur.

Ce document décrit la méthode, sans valeurs de la base ni noms de projets. Toute la chaîne est **en lecture seule**
sur le serveur : rien n'y est jamais écrit, déplacé ni renommé.

## Lancer l'analyse

Depuis le 04.12.2026, la chaîne est le module `sia_check.roadmap` du moteur, lancé par une seule commande :

```
python -m sia_check.roadmap --reglages "<SIA CHECKER\Roadmap\roadmap.json>"
```

Une fois le paquet installé, `sia-check-roadmap --reglages …` et `sia-check --roadmap --reglages …` font la même
chose. PyMuPDF est nécessaire pour les PDF : `pip install -e .[roadmap]`. Le moteur livré avec l'app l'embarque : dans
SIA Check, le module Roadmap lance la commande par ses boutons « Mettre à jour l'inventaire » et « Recalculer »
(`--sans-serveur`).

- **`roadmap.json`** est rangé avec le tableau. Il contient tout ce qui est propre à une analyse :
  - le chemin du serveur (lecteur et partage réseau) ;
  - les **racines** à analyser : chaque sous-dossier direct est un projet. Un sous-dossier d'archives listé comme
    racine, ou cité dans `exclure`, n'est pas un projet ;
  - les **projets isolés** : un projet seul, rangé ailleurs ;
  - les dossiers où chercher les projets de la liste HRS absents du scan (`ailleurs`) ;
  - la liste HRS, la base d'essai, le dossier de travail, les noms du rapport et du tableau ;
  - les **décisions de l'utilisateur** : projets Treegram et leurs preuves, projets Treegram sans dossier, codes
    affaire corrigés à la main, remarques.

  Le format est décrit dans `src/sia_check/roadmap/reglages.py`.
- **Analyser un autre dossier du serveur** : l'ajouter aux `racines` (ou aux `projets_isoles`), puis relancer la
  commande. Seuls les nouveaux projets sont listés et lus ; les autres viennent des caches.
- **Reprise** : chaque étape qui lit le serveur reprend là où elle s'est arrêtée. Les caches sont dans le dossier de
  travail : `listing.jsonl`, `fo.json`, `verif_ifc.json`, `verif_pdf.json`, `verif_pdf2.json`. Après une coupure du
  lecteur, il suffit de relancer la même commande.
- **`--sans-serveur`** : rien n'est lu sur le serveur, seuls les caches servent. C'est utile pour recalculer le
  tableau après un changement de décisions.
- **Notes de l'équipe** : dernière colonne du tableau, libre. Ce qui y est écrit est gardé à chaque recalcul.
- Si le tableau est ouvert dans Excel, la commande écrit `<tableau> (nouveau).xlsx` à côté.
- **`inventaire.json`**, écrit à côté du tableau, contient les mêmes données, plus de quoi démarrer chaque projet
  (clé stable, code affaire sûr, IFC retenu, affaire Easy-KUTCH, maquette native) et la carte d'identité repérée
  (`identite` : fiche d'ouverture et ligne sûre de la liste HRS), qui préremplit la fiche du projet créé. Le module
  Roadmap de l'app le lit ;
  il ne l'écrit jamais.

## Vue d'ensemble

```
 Racines et projets isolés ─► 1. Listage ─► 2. Analyse au nom ─► 3. Lecture des IFC ─────────┐
                                             (rôles, FO, liste HRS) 4a. PDF, échantillon ──────┤
                                                                   5-6. EK, natifs, codes ────┤
                                                    premier classement ─► 4b. PDF, complet ───┼─► 7. Classement ─► Tableau
                                     Décisions de l'utilisateur (roadmap.json) ────────────────┘
```

| Étape | Module | Entrée | Sortie | Lit le serveur ? |
|---|---|---|---|---|
| 1. Listage | `listage` | racines et projets isolés | `listing.jsonl` | oui (noms, tailles, dates) |
| 2. Analyse au nom | `analyse` (+ `liste_hrs`) | listage | rapport Excel, `fo.json` | oui (fiches d'ouverture seules) |
| 3. Lecture des IFC | `ifc` | rapport | `verif_ifc.json` | oui (contenu des IFC) |
| 4a. PDF, échantillon | `pdf` | rapport | `verif_pdf.json` | oui (4 PDF par projet) |
| 5-6. Affaires Easy-KUTCH, maquettes natives, codes | `sources` | listage, rapport | (en mémoire) | non |
| 4b. PDF, lecture complète | `pdf` | premier classement (`classement.cibles_pdf`) | `verif_pdf2.json` | oui (150 PDF par projet au plus) |
| 7. Classement | `classement` | tout ce qui précède | tableau roadmap | non |
| 8. Inventaire pour l'app | `classement.ecrire_inventaire` | lignes du classement | `inventaire.json` | non |

Le lecteur réseau décroche parfois : les étapes attendent qu'il revienne. Les chemins réseau longs passent par
`\\?\UNC\…`, et un PDF qui ne s'ouvre pas par son chemin est relu en mémoire.

## 1. Listage

- Un projet est un sous-dossier direct d'une racine. Un sous-dossier d'archives (« 2011 - 2019 ») listé comme
  racine, ou cité dans `exclure` (« Perdu »), n'est pas un projet.
- Le listage donne une ligne JSON par projet : `{origine, dossier, chemin, fichiers: [[chemin relatif, octets, date], …], erreurs}`.
- Toute la suite travaille sur ce listage : on ne reparcourt plus le serveur, on n'ouvre que les fichiers retenus.

## 2. Analyse au nom des fichiers

Pour chaque projet, l'analyse se fait sans ouvrir les fichiers, sauf la fiche d'ouverture.

**Nom du dossier** : « année_canton_commune_nom » donne l'année, le canton et un nom lisible.

**Rôle de chaque IFC** (dans l'ordre) :
1. « exemple » dans le chemin → copie d'un autre projet (écarté) ;
2. jeton ARC / ARCH / AR / archi dans le nom, sans jeton de discipline → **Architecte** ;
3. jeton de discipline (STR, CVC, CVSE, SAN, ELE, MEP…) dans le nom ou les 2 dossiers parents → **Autre discipline** ;
4. dans `7. Calculation` avec EK, PIC, Easy-KUTCH, chiffrage… → **Calculation HRS** ;
5. sinon → **À qualifier**.

Pour chaque rôle, on ne garde que la dernière version : dédoublonnage (nom + taille), puis dernier indice « #NN »
par préfixe.

**État IFC** :
- A : IFC d'architecte ;
- A2 : IFC à qualifier ;
- B : IFC de calculation HRS seulement ;
- C : IFC inutilisables ;
- D : maquette native seule ;
- E : aucune maquette.

**Plans PDF** : un PDF est un plan s'il contient un mot de plan (plan, niveau, rez, étage, sous-sol, attique…) ou s'il
est dans un dossier « plans ». Les plannings, plans financiers, plans qualité, PIC… sont écartés. L'auteur est
Architecte, Autre discipline ou Non précisé, selon les mêmes jetons que les IFC.

**Autres indices** : plan de situation, dossier d'enquête, tableaux de surfaces / logements (SIA 416), descriptif.

**Fiche d'ouverture (FO)** : on retient la plus récente et la moins profonde, à condition que ce ne soit pas le
modèle vide « FO_Nom_Date ». Elle est ouverte pour lire le n° d'offre, le maître d'ouvrage, le type de bâtiment… Le
n° d'offre est de la forme « AA-NNN » : ce n'est pas le code affaire HRS. Les fiches lues sont gardées dans
`fo.json` et relues seulement si elles changent.

**Rapprochement avec la liste HRS** (`liste_hrs`, facultatif) : score par mots du nom, commune, canton et code vu dans
le dossier.
- Il est **sûr** si le code et un mot du nom ou de la commune concordent, ou si au moins 2 mots du nom concordent
  avec la commune ou le canton.
- Les codes vus seulement dans des noms de fichiers ne suffisent jamais : les offres citent d'autres projets en
  référence.

## 3. Lecture des IFC

**Candidats** : tous les IFC retenus, sauf les copies. Les IFC « Autre discipline » ne sont lus que si le projet n'a
rien d'autre (état C).

**Lecture** : comptage des entités IFC dans le texte du fichier (pièces IfcSpace, niveaux, murs, dalles, portes,
fenêtres, ouvertures, éléments génériques, technique, structure) et du logiciel d'export.
- Jusqu'à 160 Mo, le fichier est lu en entier.
- Au-delà, on lit un échantillon de 24 tranches de 4 Mo, et c'est signalé.
- Un IFC d'architecture lu par échantillon sans pièce vue est ensuite relu en entier, automatiquement.

**Type de maquette** :

| Type | Règle |
|---|---|
| Technique (CVSE) | plus de 50 éléments techniques, et plus que murs + portes/fenêtres |
| Architecture | au moins 20 murs et (au moins 10 portes/fenêtres ou au moins 50 ouvertures) |
| Architecture (éléments génériques) | au moins 500 éléments génériques, au moins 2 niveaux, moins de 20 murs, pas d'armatures ; pas pour un IFC « Autre discipline » |
| Structure | armatures, ou plus de 20 poutres/poteaux/dalles avec moins de 5 portes/fenêtres |
| Vide ou autre | moins de 10 murs + portes/fenêtres + dalles |

**Verdict par IFC** :
- **Exploitable** : Architecture avec au moins 10 pièces et au moins 1 niveau (le moteur IFC exige IfcSpace et niveaux) ;
- **Sans pièces** : architecture lue en entier, 0 pièce ;
- **Non** : tout le reste.

**Verdict du projet** :
- s'il y a un IFC exploitable, on retient le meilleur (architecte d'abord, puis celui qui a le plus de pièces) :
  « Oui (IFC ATTIC) » s'il est exporté d'Easy-KUTCH / Attic+, sinon « Oui » ;
- sinon « Sans pièces » si un IFC d'architecture en a été lu, sinon « Non ».

## 4. Lecture des plans PDF

**4a. Échantillon** : les plans d'étage candidats sont repérés au nom (coupes, façades, détails, techniques,
situation, PIC, rendus… sont écartés) et leurs niveaux comptés au nom. Au plus 4 PDF sont ouverts, ceux de
l'architecte et les plus récents d'abord.

Un PDF est un plan d'étage vectoriel s'il a :
- du texte (plus de 50 mots) ;
- un repère de plan (niveau, échelle ou aires en m²) ;
- un format de plan (au moins 410 mm, ou au moins 3 pages, ou des aires).

Verdict :
- **Oui** : un plan vectoriel et, en plus, au moins 2 niveaux, ou un PDF de 3 pages ou plus, ou au moins
  4 candidats. C'est « Oui (auteur non précisé) » si aucun n'est signé par l'architecte ;
- **Partiel** : des plans vectoriels, mais le jeu est incomplet ;
- sinon : PDF lisibles mais pas des plans, scans, ou illisibles.

**4b. Lecture complète** : elle sert aux cas non tranchés d'après un premier classement fait sans elle (Minimum non
atteint, plans Partiel ou auteur non précisé).
- On ouvre tous les PDF du dossier, sauf les administratifs et les techniques (écartés au nom), 150 au plus : ceux
  qui ont un indice de plan au nom d'abord, puis les plus gros. On lit 8 pages par fichier.
- Une page est un plan d'étage si elle a plus de 50 mots, un format d'au moins 410 mm, un mot de niveau ou « plan »,
  une échelle (1:50 à 1:500) ou des aires en m², et si ce n'est ni une coupe ni une façade.
- Une page de format plan avec moins de 30 mots et une image est un scan.
- Le cartouche donne l'architecte (« architecte … »).

Verdict : au moins 3 pages de plan → **Oui** (ou « auteur non précisé ») ; 1 ou 2 → **Partiel** ; au moins
3 scans → **Scans** ; sinon **Non**.

## 5. Affaires Easy-KUTCH et maquettes natives

**Affaires Easy-KUTCH** : on les repère au nom, dans le listage. Ce sont des archives `.wdz` d'affaire (« Archive
Affaire AA-NNN … », « Sauvegarde Affaire … »), en général dans `Calculation\EK`.
- Les archives « Bible », qui sont des bibliothèques de prix, sont écartées.
- Pour chaque projet, on relève le nombre d'archives, la taille de la plus grosse, la date et le chemin de la plus
  récente.
- Une archive d'au moins 3 Mo vaut une maquette dont on peut exporter l'IFC ATTIC. En dessous, elle est seulement
  signalée (« maquette à vérifier »).

**Maquettes natives d'architecte** (Revit, ArchiCAD, Vectorworks, Allplan) : elles sont signalées en remarque et
gardées en réserve pour un nouvel export IFC. Ne comptent pas :
- les modèles PIC, de chantier, de chiffrage et EK ;
- les modèles techniques, de structure et de terrain, et les relevés ;
- les IFC ouverts dans Revit (`.ifc.rvt`) et les sauvegardes Revit (`.0001.rvt`).

## 6. Codes affaire

Le code vient de la liste HRS quand le rapprochement est sûr. Sinon, le code proposé est vérifié :
- code de la liste à confirmer : s'il est présent dans les noms de fichiers, avec la commune et des mots du nom dans
  le dossier → confirmé ;
- code vu dans le dossier mais attribué à un autre projet par la liste → **rejeté** (référence citée dans l'offre) ;
- code vu, absent de la liste → non confirmé ;
- les corrections faites à la main après vérification sont les décisions `codes` de `roadmap.json`.

## 7. Classement

**État roadmap** (premier cas qui s'applique) :

| Ordre | Condition | État |
|---|---|---|
| 1 | projet cité par l'utilisateur comme Treegram | **Projet Treegram** |
| 2 | IFC exploitable | **Projet BIM OK** (« (IFC ATTIC) » si exporté d'Easy-KUTCH / Attic+) |
| 3 | affaire Easy-KUTCH d'au moins 3 Mo, pas d'IFC exploitable | **Projet BIM OK (IFC ATTIC à exporter)** |
| 4 | IFC d'architecture sans pièces | **Projet BIM OK (à compléter par les plans)** |
| 5 | plans PDF « Oui » | **Projet Plan** |
| 6 | sinon | **Minimum non atteint**, avec la raison |

Règles fixées par l'utilisateur :
- une maquette prime toujours sur les plans ;
- une maquette sans pièces reste un projet BIM, complété par les plans ;
- une affaire Easy-KUTCH compte comme maquette (BIM ATTIC) ;
- un projet Treegram garde son état, avec la mention IFC ATTIC le cas échéant.

**Infos carte d'identité** :
- Oui : au moins une source forte (FO remplie, rapprochement sûr, tableaux de surfaces) et au moins 2 sources en tout ;
- Partiel : au moins une source ;
- sinon Non.

**Colonnes** :
- Projet ;
- Dossier d'origine : dossier de tête, avec un lien vers le dossier du projet ;
- État roadmap ;
- IFC ;
- Plans PDF ;
- Infos carte d'identité ;
- Remarques : IFC retenu, affaire EK, maquette native, plans lus, code affaire, raison du « Minimum non atteint » ;
- Notes de l'équipe : colonne libre, gardée à chaque recalcul.

Une ligne d'en-tête donne les totaux par état, et un onglet Légende explique chaque valeur.

## 8. Après le classement : préparer les maquettes

- **IFC ATTIC à exporter** : ouvrir l'affaire Easy-KUTCH (archive `.wdz` en remarque) et exporter l'IFC, avec les
  zones (IfcSpace) et les niveaux, sinon le moteur bloque.
- **À compléter par les plans** : demander à l'architecte un export IFC avec les zones, ou compléter les pièces avec
  les plans PDF.
- **Maquettes d'architecte natives** (Revit, ArchiCAD) : elles ne servent qu'en réserve, pour un nouvel export quand
  l'IFC présent est incomplet.

## Généralisation (04.12.2026)

Les points relevés lors de la mise à plat sont réglés dans le module :

1. les racines, les projets isolés et les dossiers où chercher les absents sont dans `roadmap.json`, et plus dans le
   code ;
2. les décisions de l'utilisateur (Treegram, Treegram sans dossier, codes corrigés, remarques) sont aussi dans
   `roadmap.json` ;
3. la lecture complète des PDF part d'un premier classement, dans le même passage : elle ne dépend plus du tableau
   précédent ;
4. les rattrapages sont intégrés :
   - relecture complète des IFC douteux ;
   - PDF relus par le chemin long ;
   - dossier isolé traité comme un projet ordinaire ;
5. les maquettes natives d'architecte sont repérées et signalées en remarque ;
6. la colonne « Notes de l'équipe » est gardée d'un calcul à l'autre ;
7. une commande unique lance tout, avec reprise et un mode `--sans-serveur`.

**Vérification** : sur les caches du premier passage, la commande redonne, pour les 200 projets, le même état
roadmap et les mêmes verdicts IFC, plans et infos. Seules des remarques changent : maquettes natives ajoutées et
détail des plans lus.

**Tests** : `tests/test_roadmap.py` vérifie, sur un faux serveur, la commande complète, l'ordre des états et les
notes gardées.

**Reste à faire** :
- l'intégration à l'app : bouton « Mettre à jour l'inventaire », voir V8_PLAN § 1 ;
- la création des répertoires de projet (`Projets\<ID>-<Nom>\`), avec le contrôle des doublons de nom.
