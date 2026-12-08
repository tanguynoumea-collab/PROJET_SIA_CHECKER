"""Étapes 5 et 6 : sources tirées du listage seul, sans relire le serveur.

- Affaires Easy-KUTCH natives : archives `.wdz` d'affaire (les archives « Bible », bibliothèques de prix, sont
  écartées). Une archive d'au moins 3 Mo vaut une maquette dont on peut exporter l'IFC ATTIC.
- Maquettes natives d'architecte (Revit, ArchiCAD, Vectorworks, Allplan) : en réserve pour un nouvel export IFC.
  Les modèles PIC, de chantier, EK, techniques, de structure et de terrain ne comptent pas, ni les IFC ouverts
  dans Revit (`.ifc.rvt`), ni les sauvegardes Revit (`.0001.rvt`).
- Codes affaire : vérification des codes de la liste HRS « à confirmer » et des numéros devinés par le scan.
Méthode : docs/V8_PIPELINE_ANALYSE.md, § 5 et 6.
"""

from __future__ import annotations

import collections
import datetime
import os
import re
import unicodedata

import openpyxl

EK_MO = 3          # taille minimale (Mo) d'une archive d'affaire qui vaut une maquette


def affaires_ek(P: list[dict]) -> dict:
    """{dossier: {archives, mo_max, derniere, chemin}} des projets qui ont une affaire Easy-KUTCH native."""
    out = {}
    for p in P:
        L = [(n, t, m) for n, t, m in p["fichiers"]
             if n.lower().endswith(".wdz") and not os.path.basename(n).startswith(("._", "~$"))
             and "bible" not in os.path.basename(n).lower()]
        if not L:
            continue
        der = max(L, key=lambda x: x[2])
        out[p["dossier"]] = {"archives": len(L), "mo_max": round(max(t for _, t, _ in L) / 1e6, 1),
                             "derniere": f"{datetime.date.fromtimestamp(der[2]):%d.%m.%Y}", "chemin": der[0]}
    return out


NATIF = {".rvt": "Revit", ".pln": "ArchiCAD", ".pla": "ArchiCAD", ".vwx": "Vectorworks", ".ndw": "Allplan"}
HORS_ARCHI = re.compile(r"(?<![a-z])pic(?![a-z])|chantier|m[eé]thode|maquette ?ek|(?<![a-z])ek(?![a-z])|cvse?|cvc|sanit|"
                        r"[eé]lec|structure|(?<![a-z])str(?![a-z])|ing[eé]nieur|terrain|swisstopo|topograph|relev[eé]|"
                        r"g[eé]om[eè]tre|existant|chiffrage|doka|ifc\.rvt$|ifcrvt", re.I)
SAUVE_RVT = re.compile(r"\.\d{4}\.rvt$", re.I)


def natifs_archi(P: list[dict]) -> dict:
    """{dossier: [(logiciel, Mo, chemin relatif)]} des maquettes natives d'architecte, les plus grosses d'abord."""
    out = {}
    for p in P:
        L = []
        for n, t, _ in p["fichiers"]:
            b = os.path.basename(n)
            lg = NATIF.get(os.path.splitext(b)[1].lower())
            if lg and not b.startswith(("._", "~$")) and not SAUVE_RVT.search(b) and not HORS_ARCHI.search(n):
                L.append((lg, round(t / 1e6, 1), n))
        if L:
            vus, uniq = set(), []
            for x in sorted(L, key=lambda x: -x[1]):
                k = (os.path.basename(x[2]).lower(), x[1])
                if k not in vus:
                    vus.add(k)
                    uniq.append(x)
            out[p["dossier"]] = uniq
    return out


# ---------------------------------------------------------------- codes affaire
VIDES = {"de", "du", "des", "la", "le", "les", "et", "sur", "en", "a", "au", "aux", "l", "d", "st", "ste", "saint",
         "sainte", "projet", "batiment", "immeuble", "immeubles", "logements", "residence", "residences", "rue",
         "chemin", "avenue", "route", "quartier", "centre", "lot", "ppe"}


def _n(s):
    s = unicodedata.normalize("NFKD", str(s or ""))
    return "".join(c for c in s if not unicodedata.combining(c)).lower()


def mots(s):
    return {m for m in re.findall(r"[a-z0-9]{3,}", _n(s)) if m not in VIDES and not m.isdigit()}


def dans_fichiers(m, noms):
    """Mots de m vus dans au moins 3 noms de fichiers du dossier."""
    vus = collections.Counter()
    for f in noms:
        for w in m & mots(f):
            vus[w] += 1
    return {w for w, k in vus.items() if k >= 3}


def verifier_codes(rapport, P: list[dict], manuels: dict[str, tuple[str, str]]) -> dict:
    """Verdict des codes non sûrs : {dossier: {type, code, code_ok, verdict, preuve}}.

    Ne jamais rapprocher sur le seul code vu dans les fichiers : les offres citent d'autres projets en référence.
    `manuels` : corrections vérifiées à la main (dossier -> (code, preuve)), prioritaires.
    """
    wb = openpyxl.load_workbook(rapport, read_only=True)
    if "Liste HRS" not in wb.sheetnames:
        return {}
    S = list(wb["Synthèse"].iter_rows(values_only=True))
    syn = [dict(zip(S[0], r)) for r in S[1:]]
    L = list(wb["Liste HRS"].iter_rows(values_only=True))
    liste = [dict(zip(L[0], r)) for r in L[1:]]
    par_code = collections.defaultdict(list)
    for x in liste:
        for c in re.findall(r"\d{4}", str(x["Code affaire"] or "")):
            par_code[c].append(x)
    fich = {p["dossier"]: [f[0] for f in p["fichiers"]] for p in P}
    out = {}
    for r in syn:
        d = r["Dossier"]
        noms = fich.get(d, [])
        c_liste = r["Code affaire (liste)"]
        if c_liste and r["Rapprochement"] != "sûr":
            codes = re.findall(r"\d{4}", str(c_liste))
            occ = sum(1 for f in noms if any(re.search(rf"(?<!\d){c}(?!\d)", f) for c in codes))
            x = next((y for y in liste if str(y["Code affaire"]) == str(c_liste)), {})
            commune = mots(x.get("Lieu")) & mots(d)
            nomx = (mots(x.get("Nom")) & mots(d)) | dans_fichiers(mots(x.get("Nom")) - mots(x.get("Lieu")), noms)
            if occ >= 2 or nomx:     # le code, ou un mot propre au nom du projet, dans le dossier ou ses fichiers
                v = "confirmé"
            elif commune or occ:
                v = "probable"
            else:
                v = "douteux"
            preuve = (f"{occ} fichier(s) portent le code" + (f", commune « {', '.join(sorted(commune))} »" if commune else "")
                      + (f", nom « {', '.join(sorted(nomx))} »" if nomx else "")
                      + f" ; liste : {x.get('Lieu', '?')} · {x.get('Nom', '?')}")
            out[d] = {"type": "liste", "code": str(c_liste), "verdict": v, "preuve": preuve}
        elif not c_liste and r["ID HRS"]:
            c = str(r["ID HRS"])
            occ = sum(1 for f in noms if re.search(rf"(?<!\d){c}(?!\d)", f))
            autres = par_code.get(c[:4], [])
            code_ok = None
            if autres:
                a = autres[0]
                meme = (mots(a.get("Nom")) - mots(a.get("Lieu"))) & mots(d)   # pas les fichiers : les offres citent d'autres projets
                if meme:
                    v, preuve = "confirmé", (f"la liste HRS donne {c} à {a['Lieu']} · {a['Nom']} ; "
                                             f"le dossier parle de « {', '.join(sorted(meme))} »")
                    code_ok = str(a["Code affaire"])
                else:
                    v, preuve = "rejeté", (f"{c} est le code de {a['Lieu']} · {a['Nom']} dans la liste HRS : "
                                           "référence citée dans l'offre, pas le code de ce dossier")
            else:
                v = "non confirmé"
                preuve = f"{c} absent de la liste HRS ; vu dans {occ} fichier(s) du dossier"
            if d in manuels:
                v, code_ok = "corrigé", manuels[d][0]
                preuve = manuels[d][1] + " ; " + preuve
            out[d] = {"type": "deviné", "code": c, "code_ok": code_ok, "verdict": v, "preuve": preuve}
    return out
