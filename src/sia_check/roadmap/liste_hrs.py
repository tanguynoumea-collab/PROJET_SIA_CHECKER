"""Rapprochement des dossiers analysés avec la « Liste projets pour Benchmarks » (tableau HRS)."""

from __future__ import annotations

import os
import re
import unicodedata

import openpyxl

DOC_COLORS = {
    None: "Plaquette disponible",
    "theme9+0.80": "Pas de plaquette ni de fiche réf.",
    "theme0-0.15": "Fini (pas de plaquette), infos fiche réf.",
    "theme5+0.80": "En cours (EXE), infos fiche réf.",
    "theme8+0.80": "DEV (pas de plaquette)",
    "theme7+0.80": "Plaquette en allemand",
}
STOP = {"les", "des", "sur", "aux", "pour", "avec", "une", "the", "and", "chez", "pres", "parcelle", "parcelles",
        "parc", "centre", "commercial", "residence", "residences", "batiment", "projet", "logements", "immeuble",
        "quartier", "complements", "global", "public", "etape", "anciennement", "rue", "avenue", "bim", "big", "bot",
        "dev", "exe", "stand", "nouveau", "nouveaux", "ancien", "lac", "ville", "bains", "saint", "sainte", "rte",
        "route", "hrs", "ppe", "old", "jura"}


def _norm(s):
    s = re.sub(r"(?<=[a-z])(?=[A-Z])", " ", str(s or ""))
    s = unicodedata.normalize("NFKD", s).encode("ascii", "ignore").decode().lower()
    return re.sub(r"\bl'?(?=oree)", "", s)


def tok(s):
    out = set()
    for t in re.findall(r"[a-z][a-z0-9]{2,}|\d{4,}", _norm(s)):
        if len(t) > 4 and t.endswith("s"):
            t = t[:-1]                                   # Hauts -> haut
        if t not in STOP:
            out.add(t)
    return out


def short_tok(s):
    """Lettres ou chiffres isolés (« Ilot C », « Tour C », « 24 ») : pour départager seulement."""
    return set(re.findall(r"(?<![a-z0-9])[a-z0-9]{1,2}(?![a-z0-9])", _norm(s))) - {"de", "du", "la", "le", "et", "en", "au", "d", "l"}


def color(c):
    fl = c.fill
    if fl is None or fl.fill_type is None:
        return None
    fg = fl.fgColor
    if fg.type == "theme":
        return f"theme{fg.theme}{'%+.2f' % fg.tint if fg.tint else ''}"
    return fg.rgb if fg.type == "rgb" else None


def read_liste(path):
    wb = openpyxl.load_workbook(path)        # pas data_only : les remplissages sont lus sur les cellules
    wbv = openpyxl.load_workbook(path, data_only=True)
    ws, wv = wb["Liste projets"], wbv["Liste projets"]
    rows = []
    for r in range(3, ws.max_row + 1):
        v = [wv.cell(r, c).value for c in range(1, 22)]
        if not isinstance(v[0], (int, float)) or not (v[2] or v[3]):
            continue
        code = str(v[1]).strip() if v[1] not in (None, "") else ""
        m = re.match(r"(\d{3,4})", code)
        aff = [n for n, i in (("Admin.", 7), ("Logement", 8), ("Commerce", 9), ("Industriel", 10), ("Autres", 11))
               if str(v[i] or "").strip().lower() == "x"]
        clean = lambda x: re.sub(r"\s+", " ", str(x)).strip() if x not in (None, "") else None
        rows.append({
            "n": int(v[0]), "code": code, "code4": m.group(1) if m else None,
            "lieu": clean(v[2]), "nom": clean(v[3]), "canton": clean(v[4]), "fin": clean(v[5]),
            "doc_sia": clean(v[6]), "affectation": ", ".join(aff), "volume": clean(v[12]), "sbp": clean(v[13]),
            "terrain": clean(v[14]), "emprise": clean(v[15]), "etages_hs": clean(v[16]), "etages_ss": clean(v[17]),
            "places": clean(v[18]), "logements": clean(v[19]), "statut": clean(v[20]),
            "documentation": DOC_COLORS.get(color(ws.cell(r, 1)), color(ws.cell(r, 1))),
        })
    return rows


def other_calc_folders(cfg):
    """Dossiers de projets ailleurs sur le serveur (réglage « ailleurs », sinon tous les dossiers de tête hors des racines)."""
    out, pris = [], {d.split("\\")[0] for r in cfg.racines for d in r.dossiers}
    try:
        tetes = cfg.ailleurs or sorted(e.name for e in os.scandir(cfg.long(cfg.lecteur)) if e.is_dir() and e.name not in pris)
    except OSError:
        return out
    for sub in tetes:
        base = cfg.long(cfg.lecteur + "\\" + sub)
        try:
            for e in os.scandir(base):
                if not e.is_dir():
                    continue
                if re.fullmatch(r"(\d{4}.*|200x.*)", e.name) and len(e.name) < 25 and not re.search(r"[A-Z]{2}[_ -]", e.name):
                    try:
                        for e2 in os.scandir(e.path):
                            if e2.is_dir():
                                out.append((sub, e.name + "\\" + e2.name))
                    except OSError:
                        pass
                else:
                    out.append((sub, e.name))
        except OSError:
            pass
    return out


def score(row, folder_text, folder_ids=(), folder_canton=None):
    """Score > 0 si le dossier correspond. Retourne (score, code vu dans le dossier, mots du nom, sûr)."""
    name, lieu = tok(row["nom"]) - tok(row["lieu"]), tok(row["lieu"])
    ft = tok(folder_text)
    n, l = len(name & ft), len(lieu & ft)
    idm = bool(row["code4"] and row["code4"] in folder_ids)
    same_canton = bool(folder_canton and row["canton"] and folder_canton == row["canton"].strip()[:2])
    tie = len(short_tok(row["nom"]) & short_tok(folder_text))
    rare = any(len(t) >= 6 for t in name & ft)          # mot du nom assez distinctif (6 lettres ou plus)
    ok = ((n >= 1 and (l >= 1 or idm)) or (idm and l >= 1) or (n >= 2 and same_canton)
          or (rare and same_canton) or (l >= 1 and tie >= 2))
    if not ok:
        return 0, idm, n, False
    sure = (idm and (l >= 1 or n >= 1)) or (n >= 2 and (l >= 1 or same_canton))
    return 3 * n + 2 * l + 4 * idm + tie, idm, n, sure


def enrich(synth, liste_path, devids, cfg, all_ids, serveur=True):
    liste = read_liste(liste_path)
    others = other_calc_folders(cfg) if serveur else []
    # dossier -> meilleure ligne de la liste ; ligne -> dossiers
    per_row = {r["n"]: [] for r in liste}
    for s in synth:
        best = None
        for r in liste:
            sc, idm, n, sure = score(r, s["Projet"] + " " + s["Dossier"], all_ids.get(s["Dossier"], ()), s["Canton"])
            if sc:
                per_row[r["n"]].append((sc, s["Dossier"]))
                if not best or sc > best[0]:
                    best = (sc, r, idm, n, sure)
        s["_liste"] = best
    for r in liste:
        per_row[r["n"]].sort(reverse=True)
        r["dossiers"] = per_row[r["n"]]
        cands = [(score(r, o[1])[0], o) for o in others]
        cands = sorted((c for c in cands if c[0]), reverse=True)[:3]
        r["ailleurs"] = "; ".join(f"{o[0]}\\{o[1]}" for _, o in cands)
        r["dev"] = devids.get(r["code4"], "") if r["code4"] else ""
        lt = tok(r["lieu"]) - {"lausanne", "geneve"} if len(tok(r["lieu"])) > 1 else tok(r["lieu"])
        r["meme_commune"] = "; ".join(s["Dossier"] for s in synth if lt & tok(s["Projet"]))[:300]
    return liste
