"""Commande unique de la roadmap d'intégration : dossiers du serveur → tableau roadmap.

    python -m sia_check.roadmap --reglages "<SIA CHECKER\\Roadmap\\roadmap.json>"

Étapes (docs/V8_PIPELINE_ANALYSE.md) :
1. listage des fichiers de chaque projet ;
2. analyse au nom (rôles des IFC, plans, fiche d'ouverture, liste HRS) → rapport Excel ;
3. lecture des IFC candidats ;
4a. lecture d'un échantillon de plans PDF ;
5-6. affaires Easy-KUTCH, maquettes natives d'architecte et codes affaire (listage seul) ;
4b. lecture complète des PDF des projets non tranchés (d'après un premier classement) ;
7. classement et tableau roadmap ;
8. inventaire.json, à côté du tableau : lu par le module Roadmap de SIA Check.

Le serveur n'est lu qu'en lecture seule. Chaque étape reprend là où elle s'est arrêtée (caches du dossier de
travail) : relancer la commande après une coupure du lecteur suffit. Avec --sans-serveur, seuls les caches sont
utilisés (rien n'est lu sur le serveur) : utile pour recalculer le tableau après un changement de décisions.
"""

from __future__ import annotations

import argparse
import json
import logging
import sys
import time
from pathlib import Path

from . import analyse, classement, ifc, listage, pdf, sources
from .reglages import Reglages, charger

log = logging.getLogger("sia_check.roadmap")


def _etape(n: str, titre: str) -> float:
    log.info("ÉTAPE %s : %s", n, titre)
    return time.time()


def executer(cfg: Reglages, serveur: bool = True, lire_fo: bool = True) -> Path:
    """Enchaîne les étapes ; renvoie le chemin du tableau écrit."""
    T = cfg.travail
    T.mkdir(parents=True, exist_ok=True)
    listing = T / "listing.jsonl"

    _etape("1", "listage")
    if serveur:
        listage.lister(cfg, listing)
    elif not listing.exists():
        raise FileNotFoundError(f"pas de listage dans {T} : lancer d'abord sans --sans-serveur")
    P = listage.lire(listing, cfg)
    log.info("%d projets", len(P))

    _etape("2", "analyse au nom des fichiers")
    f_fo = T / "fo.json"
    cache_fo = json.loads(f_fo.read_text(encoding="utf-8")) if f_fo.exists() else {}
    res = analyse.analyser(cfg, P, lire_fo=lire_fo, cache_fo=cache_fo, serveur=serveur)
    f_fo.write_text(json.dumps(cache_fo, ensure_ascii=False, indent=1), encoding="utf-8")
    analyse.ecrire_rapport(cfg, res, cfg.rapport)
    log.info("rapport : %s", cfg.rapport)

    f_ifc, f_pdf, f_pdf2 = T / "verif_ifc.json", T / "verif_pdf.json", T / "verif_pdf2.json"
    _etape("3", "lecture des IFC")
    if serveur:
        ifc.verifier(cfg, cfg.rapport, f_ifc)
    _etape("4a", "lecture d'un échantillon de plans PDF")
    if serveur:
        pdf.echantillon(cfg, cfg.rapport, f_pdf)

    _etape("5-6", "affaires Easy-KUTCH, maquettes natives, codes affaire")
    ek = sources.affaires_ek(P)
    natifs = sources.natifs_archi(P)
    codes = sources.verifier_codes(cfg.rapport, P, cfg.codes)
    log.info("%d affaires Easy-KUTCH, %d projets avec une maquette native d'architecte, %d codes vérifiés",
             len(ek), len(natifs), len(codes))

    syn = res["synth"]
    ifcs = ifc.lire_resultats(f_ifc)
    pdfs = pdf.lire_echantillon(f_pdf)
    _etape("4b", "lecture complète des PDF des projets non tranchés")
    if serveur:
        pdf.complet(cfg, classement.cibles_pdf(cfg, syn, ifcs, pdfs, ek), P, f_pdf2)
    complets = pdf.lire_complet(f_pdf2)

    _etape("7", "classement et tableau roadmap")
    origines = {p["chemin"]: p["origine"] for p in P}
    L = classement.lignes(cfg, syn, origines, ifcs, pdfs, complets, codes, ek, natifs)
    notes = classement.lire_notes(cfg, cfg.tableau)
    dst = classement.ecrire_tableau(cfg, L, ifcs, pdfs, cfg.tableau, notes)
    _etape("8", "inventaire pour l'app")
    inv = classement.ecrire_inventaire(cfg, L, cfg.inventaire, notes)
    log.info("inventaire : %s", inv)
    cpt = {}
    for l in L:
        cpt[classement.base(l[2])] = cpt.get(classement.base(l[2]), 0) + 1
    log.info("tableau : %s · %s", dst, " · ".join(f"{k} : {v}" for k, v in cpt.items()))
    return dst


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(prog="python -m sia_check.roadmap", description=__doc__.splitlines()[0])
    ap.add_argument("--reglages", type=Path, required=True, help="fichier roadmap.json (réglages et décisions)")
    ap.add_argument("--sans-serveur", action="store_true", help="n'utiliser que les caches (rien n'est lu sur le serveur)")
    ap.add_argument("--sans-fo", action="store_true", help="ne pas ouvrir les fiches d'ouverture")
    ap.add_argument("-v", "--verbose", action="store_true")
    a = ap.parse_args(argv)
    # sur stderr, au format de sia-check : l'app y lit les étapes et la ligne « ERROR … » à montrer
    logging.basicConfig(level=logging.DEBUG if a.verbose else logging.INFO, format="%(levelname)s %(message)s", stream=sys.stderr)
    try:
        cfg = charger(a.reglages)
        executer(cfg, serveur=not a.sans_serveur, lire_fo=not a.sans_fo)
    except (OSError, ValueError, KeyError) as ex:
        log.error("%s", ex)
        return 2
    return 0
