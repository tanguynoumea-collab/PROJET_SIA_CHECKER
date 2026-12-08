"""Étape 3 : lecture des IFC candidats (lecture seule) et verdict par IFC et par projet.

Candidats : IFC retenus des rôles Architecte, À qualifier, Calculation HRS ; Autre discipline seulement pour les
projets sans autre IFC (état C). Lecture : comptage des entités (pièces IfcSpace, niveaux, murs, portes, fenêtres,
ouvertures, éléments génériques, technique, structure) et logiciel d'export. Jusqu'à 160 Mo : lecture complète ;
au-delà, 24 tranches de 4 Mo (échantillon). Un IFC d'architecture lu par échantillon sans pièce vue est relu en
entier. Le moteur IFC de SIA Check bloque sans IfcSpace ni niveaux (generation/audit.py, G1).
Reprise : le JSON est réécrit après chaque fichier ; les fichiers déjà lus sont sautés.
Méthode : docs/V8_PIPELINE_ANALYSE.md, § 3.
"""

from __future__ import annotations

import collections
import json
import logging
import os
import re
import time
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

import openpyxl

from .reglages import Reglages

log = logging.getLogger("sia_check.roadmap")

RX = re.compile(rb"=\s*(IFC[A-Z0-9]+)\(")
RX_SPACE = re.compile(rb"=\s*IFCSPACE\('[^']*',(?:#\d+|\$),('(?:[^']|'')*'|\$),('(?:[^']|'')*'|\$),"
                      rb"('(?:[^']|'')*'|\$),(?:#\d+|\$),(?:#\d+|\$),('(?:[^']|'')*'|\$)")
RX_STOREY = re.compile(rb"=\s*IFCBUILDINGSTOREY\('[^']*',(?:#\d+|\$),('(?:[^']|'')*'|\$)")
FULL_MAX = 160 << 20
CHUNK, NCHUNK = 4 << 20, 24
ROLES_ARCHI = ("Architecte", "À qualifier", "Calculation HRS")


def txt(b):
    if b in (b"$", None):
        return ""
    s = b.decode("latin-1")[1:-1].replace("''", "'")
    # \X2\00E9\X0\ (IFC) -> é
    s = re.sub(r"\\X2\\([0-9A-Fa-f]+)\\X0\\",
               lambda m: "".join(chr(int(m.group(1)[i:i + 4], 16)) for i in range(0, len(m.group(1)), 4)), s)
    s = re.sub(r"\\S\\(.)", lambda m: chr(ord(m.group(1)) + 128), s)
    s = re.sub(r"\\X\\([0-9A-Fa-f]{2})", lambda m: bytes([int(m.group(1), 16)]).decode("latin-1"), s)
    return s


def lire(path, size, full_max=None):
    c = collections.Counter()
    spaces, storeys, head = [], [], b""
    def scan(b):
        c.update(RX.findall(b))
        if len(spaces) < 40:
            spaces.extend((txt(m[0]), txt(m[3])) for m in RX_SPACE.findall(b)[:40])
        if len(storeys) < 60:
            storeys.extend(txt(m) for m in RX_STOREY.findall(b)[:60])
    with open(path, "rb") as fh:
        if size <= (FULL_MAX if full_max is None else full_max):
            reste = b""
            first = True
            while True:
                b = fh.read(8 << 20)
                if not b:
                    break
                if first:
                    head, first = b[:4000], False
                b = reste + b
                cut = b.rfind(b";\n")
                cut = cut + 2 if cut > 0 else len(b)
                scan(b[:cut])
                reste = b[cut:]
            scan(reste)
            echantillon = False
        else:
            step = (size - CHUNK) // (NCHUNK - 1)
            for i in range(NCHUNK):
                fh.seek(i * step)
                b = fh.read(CHUNK)
                if i == 0:
                    head = b[:4000]
                a = b.find(b"\n") + 1 if i else 0
                z = b.rfind(b";\n")
                scan(b[a:z + 2] if z > 0 else b[a:])
            echantillon = True
    h = head.decode("latin-1", "replace")
    m = re.search(r"FILE_NAME\s*\((.*?)\);", h, re.S)
    app = ""
    if m:
        parts = re.findall(r"'((?:[^']|'')*)'", m.group(1))
        app = " | ".join(p for p in parts[-3:] if p)[:160]
    sch = re.search(r"FILE_SCHEMA\s*\(\s*\(\s*'([^']*)'", h)
    vd = re.search(r"ViewDefinition\s*\[([^\]]*)\]", h)
    return {"counts": {k.decode(): v for k, v in c.items()}, "spaces": spaces[:40], "storeys": list(dict.fromkeys(storeys))[:60],
            "app": app, "schema": sch.group(1) if sch else "", "view": vd.group(1) if vd else "", "echantillon": echantillon}


def candidats(rapport, cfg):
    wb = openpyxl.load_workbook(rapport, read_only=True)
    rows = list(wb["IFC"].iter_rows(values_only=True))
    R = [dict(zip(rows[0], r)) for r in rows[1:]]
    S = list(wb["Synthèse"].iter_rows(values_only=True))
    syn = {r[1]: dict(zip(S[0], r)) for r in S[1:]}
    proj = collections.defaultdict(list)
    for r in R:
        proj[r["Dossier"]].append(r)
    out = []
    for d, L in proj.items():
        etat = syn[d]["État IFC"] or ""
        seen = set()
        for r in L:
            if r["Rôle"].startswith("Copie"):
                continue
            if r["Rôle"] == "Autre discipline" and not etat.startswith("C"):
                continue
            k = (r["Fichier"].lower(), r["Taille (Mo)"])
            if k in seen:
                continue
            seen.add(k)
            out.append({"dossier": d, "role": r["Rôle"], "fichier": r["Fichier"], "rel": r["Chemin relatif"],
                        "mo": r["Taille (Mo)"], "modifie": str(r["Modifié le"])[:10],
                        "chemin": cfg.long(r["Dossier projet"] + "\\" + r["Chemin relatif"])})
    return out


def _ecrire(dst: Path, done: dict) -> None:
    tmp = dst.with_suffix(dst.suffix + ".tmp")
    tmp.write_text(json.dumps(list(done.values()), ensure_ascii=False), encoding="utf-8")
    os.replace(tmp, dst)


def a_relire(f: dict) -> bool:
    """IFC lu par échantillon, sans pièce vue, dont le contenu ressemble à de l'architecture : à relire en entier."""
    if not f.get("echantillon") or "erreur" in f or f.get("role") not in ROLES_ARCHI:
        return False
    return f["counts"].get("IFCSPACE", 0) == 0 and type_ifc(f["counts"])[0].startswith(("Architecture", "Indéterminé"))


def verifier(cfg: Reglages, rapport: Path, dst: Path, fils: int = 4) -> int:
    """Lit les IFC candidats pas encore lus et complète `dst` (verif_ifc.json) ; renvoie le nombre de fichiers lus."""
    todo = candidats(rapport, cfg)
    done = {}
    if dst.exists():
        done = {x["chemin"]: x for x in json.loads(dst.read_text(encoding="utf-8"))}
    todo = [t for t in todo if t["chemin"] not in done or "erreur" in done[t["chemin"]]]
    log.info("IFC : %d fichiers à lire (%d déjà lus)", len(todo), len(done))
    t0, lus = time.time(), 0

    def un(t, complet=False):
        err = ""
        for essai in range(6):
            try:
                size = os.path.getsize(t["chemin"])
                return {**t, **lire(t["chemin"], size, full_max=(1 << 40) if complet else None), "octets": size,
                        **({"relu_en_entier": True} if complet else {})}
            except OSError as ex:
                err = str(ex)
                time.sleep(20 * (essai + 1))   # lecteur réseau décroché : on attend
        return {**t, "erreur": err}

    with ThreadPoolExecutor(fils) as ex:
        futs = [ex.submit(un, t) for t in todo]
        for f in as_completed(futs):
            r = f.result()
            done[r["chemin"]] = r
            lus += 1
            _ecrire(dst, done)
            log.info("%d/%d %s · %s · %s · %.0f s", lus, len(todo), r["dossier"][:40], r["fichier"][:50],
                     "ERREUR" if "erreur" in r else "pièces %d" % r["counts"].get("IFCSPACE", 0), time.time() - t0)
    relire = [x for x in done.values() if a_relire(x)]
    for i, x in enumerate(relire, 1):
        log.info("IFC relu en entier %d/%d : %s · %s", i, len(relire), x["dossier"][:40], x["fichier"][:50])
        r = un({k: x[k] for k in ("dossier", "role", "fichier", "rel", "mo", "modifie", "chemin")}, complet=True)
        if "erreur" not in r:
            done[x["chemin"]] = r
            _ecrire(dst, done)
            lus += 1
    return lus


def lire_resultats(dst: Path) -> dict[str, list]:
    """IFC lus, par dossier de projet."""
    out = collections.defaultdict(list)
    if dst.exists():
        for f in json.loads(dst.read_text(encoding="utf-8")):
            if not f["fichier"].startswith("._"):      # fichiers parasites macOS (AppleDouble)
                out[f["dossier"]].append(f)
    return out


# ---------------------------------------------------------------- verdicts
MEP = ("IFCDUCTSEGMENT", "IFCPIPESEGMENT", "IFCFLOWSEGMENT", "IFCFLOWFITTING", "IFCFLOWTERMINAL", "IFCFLOWCONTROLLER",
       "IFCDUCTFITTING", "IFCPIPEFITTING", "IFCCABLECARRIERSEGMENT", "IFCCABLESEGMENT", "IFCCABLECARRIERFITTING",
       "IFCAIRTERMINAL", "IFCSANITARYTERMINAL", "IFCLIGHTFIXTURE", "IFCDISTRIBUTIONCONTROLELEMENT", "IFCENERGYCONVERSIONDEVICE",
       "IFCFLOWMOVINGDEVICE", "IFCFLOWSTORAGEDEVICE", "IFCFLOWTREATMENTDEVICE", "IFCDISTRIBUTIONPORT", "IFCVALVE",
       "IFCOUTLET", "IFCJUNCTIONBOX", "IFCELECTRICAPPLIANCE")
REINF = ("IFCREINFORCINGBAR", "IFCREINFORCINGMESH", "IFCTENDON", "IFCFOOTING", "IFCPILE")


def type_ifc(c):
    g = lambda *k: sum(c.get(x, 0) for x in k)  # noqa: E731
    murs = g("IFCWALL", "IFCWALLSTANDARDCASE", "IFCCURTAINWALL", "IFCWALLELEMENTEDCASE")
    ouv = g("IFCDOOR", "IFCWINDOW", "IFCDOORSTANDARDCASE", "IFCWINDOWSTANDARDCASE")
    mep = g(*MEP)
    reinf = g(*REINF)
    struct = g("IFCBEAM", "IFCCOLUMN", "IFCMEMBER", "IFCBEAMSTANDARDCASE", "IFCCOLUMNSTANDARDCASE")
    trous = g("IFCOPENINGELEMENT")                         # ouvertures (portes et fenêtres parfois exportées en proxys)
    prox = g("IFCBUILDINGELEMENTPROXY", "IFCBUILDINGELEMENTPART")
    niv = g("IFCBUILDINGSTOREY")
    if mep > 50 and mep > (murs + ouv):
        return "Technique (CVSE)", murs, ouv, mep
    if murs >= 20 and (ouv >= 10 or trous >= 50):
        return "Architecture", murs, ouv, mep
    if reinf == 0 and niv >= 2 and murs < 20 and prox >= 500:   # architecture exportée en éléments génériques
        return "Architecture (éléments génériques)", murs, ouv, mep
    if reinf > 0 or (struct + g("IFCSLAB") > 20 and ouv < 5):
        return "Structure", murs, ouv, mep
    if murs + ouv + g("IFCSLAB") < 10:
        return "Vide ou autre", murs, ouv, mep
    return "Indéterminé", murs, ouv, mep


def verdict_ifc(f):
    if "erreur" in f:
        return "Illisible", f"illisible ({f['erreur'][:60]})"
    c = f["counts"]
    t, murs, ouv, mep = type_ifc(c)
    if t == "Architecture (éléments génériques)" and f.get("role") == "Autre discipline":
        t = "Indéterminé"            # éléments génériques d'une autre discipline (structure, technique)
    esp, niv = c.get("IFCSPACE", 0), c.get("IFCBUILDINGSTOREY", 0)
    part = " (lecture partielle)" if f.get("echantillon") else ""
    if t == "Architecture" and esp >= 10 and niv >= 1:
        return "Exploitable", f"{esp} pièces, {niv} niveaux"
    if t.startswith("Architecture") and esp == 0:
        gen = " (murs, portes et fenêtres en éléments génériques)" if t != "Architecture" else ""
        return ("À vérifier" if part else "Sans pièces"), f"maquette d'architecture sans pièces IfcSpace{gen}, {niv} niveaux{part}"
    if t == "Architecture":
        return "À vérifier", f"architecture, {esp} pièces seulement{part}"
    if t == "Indéterminé" and esp >= 10:
        return "À vérifier", f"contenu mixte, {esp} pièces"
    return "Non", t.lower()


def app_court(app):
    a = app.lower()
    for k, v in (("easy-kutch", "IFC ATTIC"), ("attic+", "IFC ATTIC"), ("acca_ifc", "ACCA"), ("archicad", "ArchiCAD"),
                 ("express data manager", "Revit"), ("revit", "Revit"), ("allplan", "Allplan"),
                 ("vectorworks", "Vectorworks"), ("tekla", "Tekla"), ("solibri", "Solibri"), ("navisworks", "Navisworks"),
                 ("exporter 2", "Revit"), ("bricscad", "BricsCAD"), ("dds", "DDS-CAD"), ("plancal", "Plancal"),
                 ("trimble", "Trimble"), ("sketchup", "SketchUp"), ("cadwork", "Cadwork")):
        if k in a:
            return v
    return (app.split("|")[0].strip()[:30] or "?")


def ifc_projet(fichiers):
    """(valeur, fichier retenu, remarque) d'un projet."""
    if not fichiers:
        return "Non", None, None
    notes = []
    for f in fichiers:
        v, d = verdict_ifc(f)
        f["verdict"], f["detail"] = v, d
        f["app_court"] = app_court(f.get("app", "")) if "erreur" not in f else ""
    rang = {"Architecte": 0, "À qualifier": 1, "Calculation HRS": 2, "Autre discipline": 3}
    def best(L):
        return sorted(L, key=lambda f: (rang.get(f["role"], 9), -f["counts"].get("IFCSPACE", 0), f.get("modifie", "")))[0]
    ok = [f for f in fichiers if f["verdict"] == "Exploitable"]
    if ok:
        b = best(ok)
        hrs = b["app_court"] == "IFC ATTIC"
        txt = (f"IFC retenu : {b['fichier']} ({b['app_court']}, {b['detail']})"
               + (" : maquette Attic+ / Easy-KUTCH de la calculation HRS" if hrs
                  else " : trouvé dans le dossier Calculation" if b["role"] == "Calculation HRS" else ""))
        return ("Oui (IFC ATTIC)" if hrs else "Oui"), b, txt
    av = [f for f in fichiers if f["verdict"] in ("À vérifier", "Sans pièces")]
    if av:
        b = sorted(av, key=lambda f: (bool(f.get("echantillon")), rang.get(f["role"], 9), -f.get("octets", 0)))[0]
        conseil = (" : pièces à compléter grâce aux plans (ou demander un export IFC avec les zones)"
                   if "sans pièces" in b["detail"] else "")
        v = "À vérifier" if b.get("echantillon") else "Sans pièces"     # lu en entier : constat définitif
        return v, b, (f"IFC {b['fichier']} ({b['app_court']}) : {b['detail']}"
                      + (" (lu en entier)" if v == "Sans pièces" else "") + conseil)
    types = collections.Counter(f["detail"] for f in fichiers)
    return "Non", None, "IFC non exploitables : " + ", ".join(f"{k} ({n})" for k, n in types.most_common(3))
