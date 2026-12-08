"""Réglages et décisions d'une roadmap d'intégration (fichier `roadmap.json`, rangé avec le tableau).

Le code ne contient ni chemin de serveur ni nom de projet : tout ce qui est propre à une analyse est ici.

```json
{
  "serveur": {"lecteur": "X:\\\\OFFRES", "partage": "\\\\\\\\serveur\\\\partage\\\\CALC"},
  "racines": [
    {"origine": "Offres A", "dossiers": ["Offres A", "Offres A\\\\2011 - 2019"]},
    {"origine": "Offres B", "dossiers": ["Offres B\\\\DEV"], "exclure": ["Perdu"]}
  ],
  "projets_isoles": [{"origine": "Offres C", "chemin": "Offres C\\\\<dossier du projet>"}],
  "liste_hrs": "chemin du tableau « Liste projets pour Benchmarks » (facultatif)",
  "base_dev": "dossier des MDP de la base d'essai (facultatif)",
  "travail": "%LOCALAPPDATA%\\\\SiaCheckViewer\\\\roadmap-scan",
  "rapport": "Rapport scan CALC.xlsx",
  "tableau": "Tableau roadmap CALC.xlsx",
  "titre": "Projets du scan de X:\\\\OFFRES",
  "decisions": {
    "treegram": [{"dossier": "…", "nom": "…", "sur": true, "preuve": "…"}],
    "treegram_sans_dossier": [{"nom": "…", "remarque": "…"}],
    "codes": [{"dossier": "…", "code": "1234.00", "preuve": "…"}],
    "remarques": [{"dossier": "…", "texte": "…"}]
  }
}
```

- `racines` : chaque sous-dossier direct d'un dossier listé est un projet. Un dossier listé comme racine, ou cité
  dans `exclure`, n'est pas un projet de son dossier parent.
- `projets_isoles` : un projet seul, hors des racines (par exemple un projet Treegram rangé ailleurs).
- Les chemins relatifs (`rapport`, `tableau`, `liste_hrs`…) partent du dossier du fichier de réglages ; les
  variables d'environnement (`%USERPROFILE%`, `%LOCALAPPDATA%`) sont développées.
"""

from __future__ import annotations

import json
import os
from dataclasses import dataclass, field
from pathlib import Path


def _chemin(base: Path, valeur: str | None) -> Path | None:
    if not valeur:
        return None
    p = Path(os.path.expandvars(valeur))
    return p if p.is_absolute() else base / p


@dataclass
class Racine:
    origine: str
    dossiers: list[str]
    exclure: set[str] = field(default_factory=set)


@dataclass
class Reglages:
    fichier: Path
    lecteur: str                       # chemin affiché, par exemple X:\OFFRES
    partage: str                       # chemin réseau du même dossier, \\serveur\partage\CALC
    racines: list[Racine]
    isoles: list[tuple[str, str]]      # (origine, chemin relatif au lecteur)
    travail: Path
    rapport: Path
    tableau: Path
    liste_hrs: Path | None = None
    base_dev: Path | None = None
    titre: str = ""
    ailleurs: list[str] = field(default_factory=list)                            # dossiers de tête où chercher les absents
    treegram: dict[str, tuple[str, bool, str]] = field(default_factory=dict)   # dossier -> (nom, sûr, preuve)
    treegram_sans_dossier: list[tuple[str, str]] = field(default_factory=list)  # (nom, remarque)
    codes: dict[str, tuple[str, str]] = field(default_factory=dict)             # dossier -> (code, preuve)
    remarques: dict[str, str] = field(default_factory=dict)                     # dossier -> texte

    # ------------------------------------------------------------------ chemins
    def reseau(self, affiche: str) -> str:
        """X:\\OFFRES\\x -> \\\\serveur\\partage\\CALC\\x (le lien cliquable du tableau)."""
        if affiche.upper().startswith(self.lecteur.upper()):
            return self.partage + affiche[len(self.lecteur):]
        return affiche

    def long(self, affiche: str) -> str:
        """Chemin réseau au format long de Windows (\\\\?\\UNC\\…), pour les chemins de plus de 260 caractères."""
        r = self.reseau(affiche)
        if os.name == "nt" and r.startswith("\\\\") and not r.startswith("\\\\?\\"):
            return "\\\\?\\UNC\\" + r[2:]
        return r

    def affiche(self, reseau: str) -> str:
        for pref in ("\\\\?\\UNC\\" + self.partage[2:], self.partage):
            if reseau.upper().startswith(pref.upper()):
                return self.lecteur + reseau[len(pref):]
        return reseau

    @property
    def inventaire(self) -> Path:
        """inventaire.json, à côté du tableau : lu par le module Roadmap de l'app."""
        return self.tableau.with_name("inventaire.json")

    def origines(self) -> set[str]:
        return {self.lecteur + "\\" + d for r in self.racines for d in r.dossiers}


def charger(fichier: Path) -> Reglages:
    fichier = Path(fichier)
    d = json.loads(fichier.read_text(encoding="utf-8"))
    base = fichier.parent
    srv = d["serveur"]
    lecteur = srv["lecteur"].rstrip("\\/")
    partage = os.path.expandvars(srv.get("partage") or lecteur).rstrip("\\/")
    dec = d.get("decisions", {})
    return Reglages(
        fichier=fichier,
        lecteur=lecteur,
        partage=partage,
        racines=[Racine(r["origine"], list(r["dossiers"]), set(r.get("exclure", []))) for r in d.get("racines", [])],
        isoles=[(p["origine"], p["chemin"]) for p in d.get("projets_isoles", [])],
        travail=_chemin(base, d.get("travail")) or base / "travail",
        rapport=_chemin(base, d.get("rapport", "Rapport scan.xlsx")),
        tableau=_chemin(base, d.get("tableau", "Tableau roadmap.xlsx")),
        liste_hrs=_chemin(base, d.get("liste_hrs")),
        base_dev=_chemin(base, d.get("base_dev")),
        titre=d.get("titre") or f"Projets du scan de {lecteur}",
        ailleurs=list(d.get("ailleurs", [])),
        treegram={t["dossier"]: (t["nom"], bool(t.get("sur", True)), t.get("preuve", "")) for t in dec.get("treegram", [])},
        treegram_sans_dossier=[(t["nom"], t.get("remarque", "")) for t in dec.get("treegram_sans_dossier", [])],
        codes={c["dossier"]: (c["code"], c.get("preuve", "")) for c in dec.get("codes", [])},
        remarques={r["dossier"]: r["texte"] for r in dec.get("remarques", [])},
    )
