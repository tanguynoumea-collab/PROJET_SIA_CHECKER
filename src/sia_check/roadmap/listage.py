"""Étape 1 : listage complet, en lecture seule, des fichiers de chaque projet.

Une ligne JSON par projet dans `listing.jsonl` : {origine, dossier, chemin, fichiers: [[rel, octets, date], …], erreurs}.
Rapide : DirEntry.stat() réutilise les infos du listage sous Windows. Reprise : les projets déjà listés sont sautés.
Le lecteur réseau décroche parfois : on attend qu'il revienne, puis on reprend le projet.
"""

from __future__ import annotations

import json
import logging
import os
import time
from pathlib import Path

from .reglages import Reglages

log = logging.getLogger("sia_check.roadmap")


def _attendre(chemin: str, essais: int = 60, pause: float = 30) -> bool:
    for _ in range(essais):
        if os.path.isdir(chemin):
            return True
        log.warning("lecteur indisponible, pause de %d s", pause)
        time.sleep(pause)
    return False


def parcourir(racine: str, affiche) -> tuple[list, list]:
    """Tous les fichiers sous `racine` : ([rel, octets, date], erreurs)."""
    fichiers, erreurs, pile = [], [], [racine]
    while pile:
        d = pile.pop()
        try:
            with os.scandir(d) as it:
                for e in it:
                    try:
                        if e.is_dir(follow_symlinks=False):
                            pile.append(e.path)
                        else:
                            st = e.stat(follow_symlinks=False)
                            fichiers.append([os.path.relpath(e.path, racine), st.st_size, int(st.st_mtime)])
                    except OSError as ex:
                        erreurs.append([affiche(e.path), ex.strerror])
        except OSError as ex:
            erreurs.append([affiche(d), ex.strerror])
    return fichiers, erreurs


def projets(cfg: Reglages) -> list[tuple[str, str]]:
    """(origine, chemin affiché) de chaque projet, dans l'ordre des racines."""
    out, racines = [], cfg.origines()
    for r in cfg.racines:
        for sous in r.dossiers:
            base = cfg.long(cfg.lecteur + "\\" + sous)
            if not _attendre(base, essais=3, pause=10):
                log.error("racine introuvable : %s", cfg.lecteur + "\\" + sous)
                continue
            for e in sorted((e for e in os.scandir(base) if e.is_dir()), key=lambda e: e.name):
                aff = cfg.lecteur + "\\" + sous + "\\" + e.name
                if e.name in r.exclure or aff in racines:
                    continue
                out.append((r.origine, aff))
    for origine, chemin in cfg.isoles:
        out.append((origine, cfg.lecteur + "\\" + chemin))
    return out


def lister(cfg: Reglages, sortie: Path) -> int:
    """Complète `sortie` (listing.jsonl) ; renvoie le nombre de projets listés à ce passage."""
    faits = set()
    if sortie.exists():
        with open(sortie, encoding="utf-8") as fh:
            faits = {json.loads(l)["chemin"] for l in fh if l.strip()}
    a_faire = [(o, c) for o, c in projets(cfg) if c not in faits]
    log.info("listage : %d projets à lister (%d déjà listés)", len(a_faire), len(faits))
    sortie.parent.mkdir(parents=True, exist_ok=True)
    with open(sortie, "a", encoding="utf-8") as out:
        for i, (origine, aff) in enumerate(a_faire, 1):
            chemin = cfg.long(aff)
            t = time.time()
            for _ in range(4):
                fichiers, erreurs = parcourir(chemin, cfg.affiche)
                if not erreurs or _attendre(cfg.long(cfg.lecteur)):
                    break
            out.write(json.dumps({"origine": origine, "dossier": os.path.basename(aff), "chemin": aff,
                                  "fichiers": fichiers, "erreurs": erreurs}, ensure_ascii=False) + "\n")
            out.flush()
            log.info("%d/%d %s | %s | %d fichiers | %d erreurs | %.0f s", i, len(a_faire), origine,
                     os.path.basename(aff), len(fichiers), len(erreurs), time.time() - t)
    return len(a_faire)


def lire(listing: Path, cfg: Reglages | None = None) -> list[dict]:
    """Projets du listage ; avec `cfg`, seulement ceux des racines et projets isolés actuels."""
    with open(listing, encoding="utf-8") as fh:
        P = [json.loads(l) for l in fh if l.strip()]
    if cfg is None:
        return P
    garder = {c for _, c in projets_connus(cfg, P)}
    return [p for p in P if p["chemin"] in garder]


def projets_connus(cfg: Reglages, P: list[dict]) -> list[tuple[str, str]]:
    """Projets du listage qui relèvent des réglages (sans relire le serveur)."""
    racines = cfg.origines()
    isoles = {cfg.lecteur + "\\" + c for _, c in cfg.isoles}
    out = []
    for p in P:
        parent = p["chemin"].rsplit("\\", 1)[0]
        r = next((r for r in cfg.racines if parent in {cfg.lecteur + "\\" + d for d in r.dossiers}), None)
        if p["chemin"] in isoles or (r and p["dossier"] not in r.exclure and p["chemin"] not in racines):
            out.append((p["origine"], p["chemin"]))
    return out
