"""Étape 2 : analyse du listage au nom des fichiers, et rapport Excel (charte HRS).

Pour chaque projet, sans ouvrir les fichiers (sauf la fiche d'ouverture) : rôle de chaque IFC, état IFC, plans PDF
et leur auteur, indices pour la carte d'identité, fiche d'ouverture, numéros HRS vus, rapprochement avec la liste
HRS (facultatif). Le rapport sert d'entrée aux étapes suivantes (onglets Synthèse, IFC, Plans PDF, Liste HRS).
Méthode : docs/V8_PIPELINE_ANALYSE.md, § 2.
"""

from __future__ import annotations

import collections
import datetime as dt
import json
import os
import re
import unicodedata
from pathlib import Path

import openpyxl
from openpyxl.styles import Alignment, Border, Font, PatternFill, Side
from openpyxl.utils import get_column_letter

from . import liste_hrs
from .reglages import Reglages

ID_STRONG = re.compile(r"(?<![\d.])(1\d{3})\.(\d{2})(?![\d.])")
ID_WEAK = re.compile(r"^(1\d{3})(?:[_ -])")
ARC_TOK = re.compile(r"(?<![A-Za-z])(ARC|ARCH|AR)(?![A-Za-z])|archi", re.I)
DISC_TOK = re.compile(r"(?<![A-Za-z])(STR|CVC|CVS|CVSE|CV|SAN|ELE|MEP|IC|CH|VE|SPR|SPK|CFO|CFA|PLB|MCR|GC|STRU)(?![A-Za-z])"
                      r"|structure|tekla|g[ée]otech|terrass|sanitaire|chauffage|ventil|[ée]lectri|ing[ée]nieur",
                      re.I)
CALC_DIR = re.compile(r"(^|\\)7\.\s*Calculation(\\|$)", re.I)
CALC_TOK = re.compile(r"(?<![A-Za-z])(EK|PIC)(?![A-Za-z])|easy.?kutch|chiffrage|pr[ée].?chiffrage|installation de chantier", re.I)
EXEMPLE = re.compile(r"exemple", re.I)
NATIVE = (".rvt", ".pln", ".pla")
PLAN_KW = re.compile(r"plan|coupe|fa[cç]ade|niveau|(?<![A-Za-z])rez|[ée]tage|sous-sol|toiture|attique|[ée]l[ée]vation"
                     r"|situation|implantation|(?<![A-Za-z])(SS|REZ|N\d{1,2}|E\d{1,2})(?![A-Za-z])", re.I)
PLAN_EXCL = re.compile(r"planning|planification|plan de charge|plan d.action|plan financ|plan qualit|plan s[ée]curit"
                       r"|plan d.assurance|plan de paiement|(?<![A-Za-z])PIC(?![A-Za-z])|installation de chantier"
                       r"|offre|facture|contrat|PV|proc[eè]s.verbal|attestation|devis|soumission|m[ée]tr[ée]", re.I)
SITU = re.compile(r"situation|implantation|cadastr", re.I)
ENQUETE = re.compile(r"enqu[êe]te|permis|autorisation de construire|CAMAC|APA\b|DD\b", re.I)
SIA416 = re.compile(r"SIA.?416|surfaces?\b|tableau.*logement|liste.*logement|r[ée]partition.*logement", re.I)
DESCRIPTIF = re.compile(r"descriptif", re.I)


def norm_name(folder):
    """« 2023_FR_Fribourg_Beta » ou « 2012 VD - Commune - Salle » -> (année, canton, reste)."""
    m = re.match(r"^(\d{4})\s*[_ -]\s*([A-Z]{2})?\s*[_ -]*\s*(.*)$", folder)
    if not m:
        return None, None, folder
    rest = re.sub(r"\s*-\s*|_", " · ", m.group(3)).strip(" ·")
    return int(m.group(1)), m.group(2), rest


STOP = {"projet", "logements", "batiment", "parcelle", "geneve", "lausanne", "complements", "immeuble", "quartier",
        "proteges", "ateliers", "gare", "casino", "cote", "xlsx"}



def tokens(s):
    s = re.sub(r"(?<=[a-z])(?=[A-Z])", " ", s)                      # GareCasino -> Gare Casino
    s = re.sub(r"\bL'?(?=[OÔ]r[ée]e)", "", s, flags=re.I)            # L'Orée / Loree -> Orée
    s = unicodedata.normalize("NFKD", s).encode("ascii", "ignore").decode().lower()
    return {t for t in re.findall(r"[a-z]{4,}", s) if t not in STOP}


def project_ids(files, folder, all_ids):
    """Numéros « 1xxx.xx » ; un numéro suivi d'un mot du nom du projet compte 4 fois."""
    strong, weak = collections.Counter(), collections.Counter()
    seen = set()
    ftok = tokens(folder)
    for rel, *_ in files:
        for comp in rel.split("\\"):
            if comp in seen:
                continue
            seen.add(comp)
            bonus = 4 if tokens(comp) & ftok else 1
            for m in ID_STRONG.finditer(comp):
                strong[m.group(1)] += bonus
            m = ID_WEAK.match(comp)
            if m:
                weak[m.group(1)] += bonus
    for m in ID_STRONG.finditer(folder):
        strong[m.group(1)] += 5
    all_ids[folder] = set(strong) | set(weak)
    if strong:
        top, n = strong.most_common(1)[0]
        share = n / sum(strong.values())
        conf = "forte" if n >= 3 and share >= 0.6 else ("moyenne" if n >= 2 else "faible")
        others = [f"{k} ({v})" for k, v in strong.most_common(4)[1:]]
        return top, conf, others, n
    if weak:
        top, n = weak.most_common(1)[0]
        others = [f"{k} ({v})" for k, v in weak.most_common(4)[1:]]
        return top, "faible", others, n
    return None, "", [], 0


def ifc_role(rel):
    base = os.path.basename(rel)
    parents = "\\".join(rel.split("\\")[:-1])
    if EXEMPLE.search(rel):
        return "Copie d'un autre projet"
    if ARC_TOK.search(base) and not DISC_TOK.search(base):
        return "Architecte"
    if DISC_TOK.search(base):
        return "Autre discipline"
    last_dirs = "\\".join(rel.split("\\")[-3:-1])
    if DISC_TOK.search(last_dirs) and not ARC_TOK.search(last_dirs):
        return "Autre discipline"
    if CALC_DIR.search(rel) and (CALC_TOK.search(rel) or not ARC_TOK.search(last_dirs)):
        return "Calculation HRS"
    if ARC_TOK.search(last_dirs):
        return "Architecte"
    return "À qualifier"


def select_latest(items):
    """items : [(rel, taille, mtime)] -> dédoublonnés, dernier indice « #NN » par préfixe."""
    uniq = {}
    for it in items:
        k = (os.path.basename(it[0]).lower(), it[1])
        if k not in uniq or it[2] > uniq[k][2]:
            uniq[k] = it
    best = {}
    for it in uniq.values():
        b = os.path.basename(it[0])
        m = re.search(r"^(.*?)#\s*(\d+)", b)
        key = (m.group(1) if m else re.sub(r"[\d_\-. ]+(\.ifc)?$", "", b, flags=re.I)).strip().lower() or b.lower()
        idx = int(m.group(2)) if m else 0
        if key not in best or (idx, it[2]) > (best[key][0], best[key][1][2]):
            best[key] = (idx, it)
    return [v[1] for v in best.values()], len(uniq)


def plan_role(rel):
    base = os.path.basename(rel)
    if PLAN_EXCL.search(base):
        return None
    dirs = rel.split("\\")[:-1]
    near = "\\".join(dirs[-3:])
    if not (PLAN_KW.search(base) or re.search(r"plans?", near, re.I)):
        return None
    if re.search(r"planning|PIC|installation", near, re.I) and not PLAN_KW.search(base):
        return None
    if ARC_TOK.search(base) or (ARC_TOK.search(near) and not DISC_TOK.search(base)):
        return "Architecte"
    if DISC_TOK.search(base) or DISC_TOK.search(near):
        return "Autre discipline"
    return "Non précisé"


FO_LABELS = {
    "No. de projet": "no_offre", "Nom du projet": "nom", "Date": "date", "Maitre d'ouvrage": "mo",
    "Représenté par": "bamo", "Lieu / canton": "lieu", "Type de mandat": "mandat", "Type de projet": "type_projet",
    "Type de bâtiment": "type_batiment", "Type de marché": "marche", "Montant estimé HT": "montant",
    "Situation du bâtiment": "situation", "Surface du terrain": "terrain", "Unité de référence": "unite_ref",
    "Place de Parking": "parking", "Surface hors-sol (SBP)": "sbp_hs", "Surface sous-sol (SBP)": "sbp_ss",
    "Volume SIA (416) hors-sol": "vol_hs", "Volume SIA (416) sous-sol": "vol_ss", "Niveau Hors-sol": "niv_hs",
    "Niveau Sous-sol": "niv_ss", "Début des travaux": "debut", "Fin des travaux": "fin",
}
FO_KEYS = {re.sub(r"\W", "", k).lower(): v for k, v in FO_LABELS.items()}
HEADER_KEYS = {"no_offre", "nom", "date", "mo", "bamo", "lieu", "mandat", "type_projet", "type_batiment", "marche", "montant"}


def read_fo(path):
    wb = openpyxl.load_workbook(path, read_only=True, data_only=True)
    ws = wb.worksheets[0]
    grid = [list(r) for r in ws.iter_rows(max_row=60, max_col=16, values_only=True)]
    wb.close()
    found = {}

    def key_of(v):
        if not isinstance(v, str):
            return None
        return FO_KEYS.get(re.sub(r"\W", "", v.replace(":", "")).lower())

    for r, row in enumerate(grid):
        for c, v in enumerate(row):
            k = key_of(v)
            if not k or k in found:
                continue
            val = None
            for cc in range(c + 1, min(c + 4, len(row))):       # valeur à droite
                x = row[cc]
                if isinstance(x, str) and x.strip().lower() in ("m2", "m3", "m²", "m³", "chf", "mio"):
                    break                                       # unité : valeur vide
                if x not in (None, "", ":") and not key_of(x):
                    val = x; break
                if key_of(x):
                    break
            if val is None and k in HEADER_KEYS and r + 1 < len(grid) and c < len(grid[r + 1]):   # valeur dessous
                x = grid[r + 1][c]
                if x not in (None, "") and not key_of(x):
                    val = x
            if val is not None:
                found[k] = val
    return found


def find_fo(files):
    cands = []
    for rel, size, mt in files:
        b = os.path.basename(rel)
        if re.match(r"^FO[_ ].*\.xls[xm]?$", b, re.I) and not b.startswith("~$"):
            depth = rel.count("\\")
            cands.append((bool(re.search(r"FO_Nom_Date", b, re.I)), depth > 3, -mt, rel))
    cands.sort()
    return cands[0][3] if cands else None


def _json(v):
    return v.isoformat() if isinstance(v, (dt.date, dt.datetime)) else v


def dev_ids(base_dev):
    ids = {}
    if not base_dev:
        return ids
    try:
        for f in os.listdir(base_dev):
            m = re.match(r"MDP-(\d{4})", f)
            if m:
                ids[m.group(1)] = f
    except OSError:
        pass
    return ids


def analyser(cfg: Reglages, projects: list[dict], lire_fo: bool = True, cache_fo: dict | None = None,
             serveur: bool = True) -> dict:
    """Synthèse par projet et détail des IFC, plans et fiches d'ouverture. `cache_fo` est complété sur place.

    Sans `serveur`, les fiches d'ouverture viennent du cache seul et les autres dossiers du serveur ne sont pas lus.
    """
    cache_fo = {} if cache_fo is None else cache_fo
    devids = dev_ids(cfg.base_dev)
    synth, ifc_rows, plan_rows, fo_rows = [], [], [], []
    all_ids = {}
    for p in projects:
        files = p["fichiers"]
        year, canton, rest = norm_name(p["dossier"])
        pid, conf, others, nid = project_ids(files, p["dossier"], all_ids)

        ifcs = [f for f in files if f[0].lower().endswith((".ifc", ".ifczip"))]
        natives = [f for f in files if f[0].lower().endswith(NATIVE)]
        by_role = collections.defaultdict(list)
        for f in ifcs:
            by_role[ifc_role(f[0])].append(f)
        retained = []
        for role in ("Architecte", "À qualifier", "Calculation HRS", "Autre discipline", "Copie d'un autre projet"):
            sel, nuniq = select_latest(by_role.get(role, []))
            keep = {id(x) for x in sel}
            for f in by_role.get(role, []):
                ifc_rows.append([p["dossier"], role, os.path.basename(f[0]), f[0], f[1], f[2],
                                 "oui" if id(f) in keep else "", p["chemin"]])
            if role == "Architecte":
                retained = sel
        if by_role.get("Architecte"):
            etat_ifc = "A · IFC architecte"
        elif by_role.get("À qualifier"):
            etat_ifc = "A2 · IFC reçu, discipline à vérifier"
            retained = select_latest(by_role["À qualifier"])[0]
        elif by_role.get("Calculation HRS"):
            etat_ifc = "B · IFC de calculation HRS seulement"
            retained = select_latest(by_role["Calculation HRS"])[0]
        elif ifcs:
            etat_ifc = "C · IFC inutilisable (autre discipline / copie)"
        elif natives:
            etat_ifc = "D · Maquette native seule"
        else:
            etat_ifc = "E · Aucune maquette"

        pdfs = [f for f in files if f[0].lower().endswith(".pdf")]
        plans = collections.defaultdict(list)
        for f in pdfs:
            r = plan_role(f[0])
            if r:
                plans[r].append(f)
        def uniq(lst):
            return list({(os.path.basename(f[0]).lower(), f[1]): f for f in lst}.values())
        pa, po, pn = uniq(plans["Architecte"]), uniq(plans["Autre discipline"]), uniq(plans["Non précisé"])
        for role, lst in (("Architecte", pa), ("Non précisé", pn), ("Autre discipline", po)):
            for f in sorted(lst, key=lambda f: -f[2]):
                plan_rows.append([p["dossier"], role, os.path.basename(f[0]), f[0], f[1], f[2], p["chemin"]])
        archi_like = pa + pn
        if len(pa) >= 10:
            etat_plans = "Plans architecte (complet probable)"
        elif pa:
            etat_plans = "Plans architecte (partiel)"
        elif pn:
            etat_plans = "Plans, auteur non précisé"
        elif po:
            etat_plans = "Plans d'autres disciplines seulement"
        else:
            etat_plans = "Aucun plan PDF"
        last_plan = max((f[2] for f in archi_like), default=None)
        situ = any(SITU.search(os.path.basename(f[0])) for f in pdfs)
        enquete = any(ENQUETE.search(f[0]) for f in pdfs)
        main_dir = ""
        if archi_like:
            c = collections.Counter("\\".join(f[0].split("\\")[:-1]) for f in archi_like)
            main_dir = c.most_common(1)[0][0]
        sia = sum(1 for f in files if f[0].lower().endswith((".xlsx", ".xls", ".pdf")) and SIA416.search(os.path.basename(f[0])))
        desc = any(DESCRIPTIF.search(f[0]) for f in files)

        fo_rel = find_fo(files)
        fo = {}
        if fo_rel and lire_fo:
            cle = p["chemin"] + "\\" + fo_rel
            mt = next((f[2] for f in files if f[0] == fo_rel), 0)
            if cle in cache_fo and cache_fo[cle].get("_date") == mt:
                fo = {k: v for k, v in cache_fo[cle].items() if k != "_date"}
            elif serveur:
                try:
                    fo = read_fo(cfg.long(cle))
                except Exception as ex:  # fichier verrouillé, format ancien…
                    fo = {"erreur": str(ex)[:80]}
                if "erreur" not in fo:     # fichier verrouillé : relu au prochain passage
                    cache_fo[cle] = {**{k: _json(v) for k, v in fo.items()}, "_date": mt}
            if fo.get("no_offre") or fo.get("nom") or fo.get("mo"):
                fo_rows.append([p["dossier"], fo_rel] + [fo.get(k) for k in FO_LABELS.values()])
            else:
                fo_rel = "modèle vide" if "erreur" not in fo else "illisible"
                fo = {}

        has_model = etat_ifc[0] in "AB" or etat_ifc.startswith("A2")
        has_plans = bool(pa) or bool(pn)
        if etat_ifc.startswith("A ") and has_plans:
            prop = "1 · Prêt (IFC architecte + plans)"
        elif etat_ifc.startswith("A ") or etat_ifc.startswith("A2"):
            prop = "2 · IFC à vérifier"
        elif etat_ifc.startswith("B"):
            prop = "3 · Maquette HRS à évaluer"
        elif has_plans and len(pa) >= 10:
            prop = "4 · Plans seulement (sans maquette)"
        else:
            prop = "5 · Hors périmètre pour l'instant"

        synth.append({
            "Origine": p["origine"].split(" ")[0], "Dossier": p["dossier"], "Année": year, "Canton": canton, "Projet": rest,
            "ID HRS probable": int(pid) if pid else None, "Fiabilité ID": conf, "Occurrences": nid or None,
            "Autres ID vus": ", ".join(others),
            "Base DEV (MDP)": (devids[pid] + ("" if tokens(devids[pid][4:]) & tokens(p["dossier"]) else "  ⚠ nom différent"))
                              if pid and pid in devids else "",
            "DEV, même nom": ", ".join(f for f in devids.values() if tokens(f[4:]) & tokens(p["dossier"])),
            "N° offre (FO)": fo.get("no_offre"), "Maître d'ouvrage (FO)": fo.get("mo"), "Type de bâtiment (FO)": fo.get("type_batiment"),
            "État IFC": etat_ifc, "IFC retenus": len(retained) or None,
            "Taille IFC retenus (Mo)": round(sum(f[1] for f in retained) / 1e6) if retained else None,
            "IFC (tous)": len(ifcs) or None, "Maquettes natives": len(natives) or None,
            "État plans PDF": etat_plans, "Plans archi": len(pa) or None, "Plans non précisés": len(pn) or None,
            "Plans autres": len(po) or None, "Dernier plan": dt.date.fromtimestamp(last_plan) if last_plan else None,
            "Plan de situation": "oui" if situ else "", "Dossier d'enquête": "oui" if enquete else "",
            "Tableaux surfaces / logements": sia or None, "Descriptif": "oui" if desc else "",
            "Fiche d'ouverture": ("oui" if fo else fo_rel) if fo_rel else "", "Proposition roadmap": prop,
            "Dossier principal des plans": main_dir, "Fichiers": len(files), "Taille dossier (Go)": round(sum(f[1] for f in files) / 1e9, 2),
            "Chemin": p["chemin"],
            "_fo": {k: _json(v) for k, v in fo.items() if k != "erreur"},   # carte d'identité (hors rapport)
        })
    liste = None
    if cfg.liste_hrs and cfg.liste_hrs.exists():
        liste = liste_hrs.enrich(synth, str(cfg.liste_hrs), devids, cfg, all_ids, serveur)
        synth = [_avec_liste(s) for s in synth]
    else:
        for s in synth:
            s.pop("_liste", None)
            s["_ligne_hrs"] = None
            v = s.pop("ID HRS probable")
            s.update({"ID HRS": v, "Source ID": "scan" if v else "", "Code affaire (liste)": "", "Projet (liste)": "",
                      "Rapprochement": "", "Statut (liste)": "", "Documentation (liste)": "", "ID scan": v,
                      "ID scan ≠ liste": ""})
    return {"synth": synth, "ifc_rows": ifc_rows, "plan_rows": plan_rows, "fo_rows": fo_rows, "liste": liste}


def _avec_liste(s):
    b = s.pop("_liste")
    d = {}
    for k, v in s.items():
        if k == "ID HRS probable":
            code = b[1]["code4"] if b else None
            d["ID HRS"] = int(code) if code else v
            d["Source ID"] = (("liste HRS" if b[4] else "liste HRS, à vérifier") if code else ("scan" if v else ""))
            d["Code affaire (liste)"] = b[1]["code"] if b else ""
            d["Projet (liste)"] = f'{b[1]["lieu"]} · {b[1]["nom"]}' if b else ""
            d["Rapprochement"] = ("sûr" if b[4] else "à vérifier") if b else ""
            d["Statut (liste)"] = b[1]["statut"] if b else ""
            d["Documentation (liste)"] = b[1]["documentation"] if b else ""
            d["ID scan"] = v
            ok = not (b and code and v and str(v) != code)
            d["ID scan ≠ liste"] = "" if ok else "⚠"
        else:
            d[k] = v
    d["_ligne_hrs"] = b[1] if b and b[4] else None      # ligne de la liste HRS, si le rapprochement est sûr
    return d


# ---------------------------------------------------------------- Excel
ORANGE, GRIS = "FF6600", "2D2D2D"
F = Font(name="Arial", size=9, color=GRIS)
FH = Font(name="Arial", size=9, bold=True, color="FFFFFF")
FILL = PatternFill("solid", fgColor=ORANGE)
THIN = Border(bottom=Side(style="thin", color="D9D9D9"))
ETAT_FILL = {"1": "FFE0CC", "2": "FFF2E6", "3": "F2F2F2"}


def sheet(ws, headers, rows, widths, dates=(), ints=()):
    ws.append(headers)
    for r in rows:
        ws.append(r)
    for c in ws[1]:
        c.font, c.fill = FH, FILL
        c.alignment = Alignment(wrap_text=True, vertical="center")
    ws.row_dimensions[1].height = 30
    for row in ws.iter_rows(min_row=2):
        for c in row:
            c.font, c.border = F, THIN
    for i, w in enumerate(widths, 1):
        ws.column_dimensions[get_column_letter(i)].width = w
    for col in dates:
        for c in ws[get_column_letter(col)][1:]:
            c.number_format = "DD.MM.YYYY"
    for col in ints:
        for c in ws[get_column_letter(col)][1:]:
            c.number_format = "#,##0"
    ws.freeze_panes = "C2"
    ws.auto_filter.ref = ws.dimensions
    ws.page_setup.paperSize = ws.PAPERSIZE_A4
    ws.page_setup.orientation = "landscape"
    ws.page_setup.fitToWidth = 1
    ws.page_setup.fitToHeight = 0
    ws.sheet_properties.pageSetUpPr.fitToPage = True


def ecrire_rapport(cfg: Reglages, res: dict, out: Path) -> None:
    synth, ifc_rows, plan_rows, fo_rows, liste = (res["synth"], [list(r) for r in res["ifc_rows"]],
                                                   [list(r) for r in res["plan_rows"]], res["fo_rows"], res["liste"])
    orig = ", ".join(r.origine for r in cfg.racines) + "".join(f", {o}" for o, _ in cfg.isoles)
    wb = openpyxl.Workbook()
    ws = wb.active
    ws.title = "Synthèse"
    heads = [k for k in synth[0] if not k.startswith("_")]     # « _fo », « _ligne_hrs » : pour l'inventaire
    WIDTH = {"Dossier": 38, "Projet": 30, "Projet (liste)": 30, "Autres ID vus": 18, "Base DEV (MDP)": 26,
             "DEV, même nom": 26, "Maître d'ouvrage (FO)": 26, "Type de bâtiment (FO)": 22, "État IFC": 30,
             "État plans PDF": 28, "Proposition roadmap": 30, "Dossier principal des plans": 50, "Chemin": 60,
             "Documentation (liste)": 26, "Statut (liste)": 16, "Code affaire (liste)": 11}
    order = sorted(synth, key=lambda s: (s["Proposition roadmap"], s["Origine"], -(s["Année"] or 0)))
    sheet(ws, heads, [[s[h] for h in heads] for s in order], [WIDTH.get(h, 9) for h in heads],
          dates=[heads.index("Dernier plan") + 1], ints=[heads.index("Fichiers") + 1])
    pcol = heads.index("Proposition roadmap") + 1
    for row in ws.iter_rows(min_row=2):
        color = ETAT_FILL.get(str(row[pcol - 1].value)[:1])
        if color:
            row[pcol - 1].fill = PatternFill("solid", fgColor=color)

    def to_date(rows, i):
        for r in rows:
            r[i] = dt.date.fromtimestamp(r[i])
            r[i - 1] = round(r[i - 1] / 1e6, 1)
        return rows

    sheet(wb.create_sheet("IFC"), ["Dossier", "Rôle", "Fichier", "Chemin relatif", "Taille (Mo)", "Modifié le", "Retenu", "Dossier projet"],
          to_date(ifc_rows, 5), [36, 18, 50, 90, 9, 11, 7, 50], dates=[6])
    sheet(wb.create_sheet("Plans PDF"), ["Dossier", "Auteur", "Fichier", "Chemin relatif", "Taille (Mo)", "Modifié le", "Dossier projet"],
          to_date(plan_rows, 5), [36, 14, 50, 90, 9, 11, 50], dates=[6])
    if fo_rows:
        sheet(wb.create_sheet("Fiches d'ouverture"), ["Dossier", "Fichier FO"] + list(FO_LABELS.keys()), fo_rows,
              [36, 40] + [14] * len(FO_LABELS))

    if liste:
        by_dossier = {s["Dossier"]: s for s in synth}
        LH = ["N°", "Code affaire", "Lieu", "Nom", "Canton", "Fin", "Statut", "Documentation", "Doc. surfaces SIA",
              "Affectation", "SBP (m2)", "Terrain (m2)", "Logements", "Places voiture", "Base DEV (MDP)",
              "Présent dans le scan", "Dossier(s) du scan", "État IFC", "État plans PDF", "Proposition roadmap",
              "Dossier du scan de même commune (à vérifier)", f"Trouvé ailleurs dans {cfg.lecteur} (à vérifier)"]
        rows_all, rows_abs = [], []
        for r in liste:
            ds = [d for _, d in r["dossiers"]]
            s0 = by_dossier.get(ds[0]) if ds else None
            row = [r["n"], r["code"], r["lieu"], r["nom"], r["canton"], r["fin"], r["statut"], r["documentation"],
                   r["doc_sia"], r["affectation"], r["sbp"], r["terrain"], r["logements"], r["places"], r["dev"],
                   "oui" if ds else "non", "; ".join(ds), s0["État IFC"] if s0 else "", s0["État plans PDF"] if s0 else "",
                   s0["Proposition roadmap"] if s0 else "", "" if ds else r["meme_commune"],
                   "" if ds else r["ailleurs"]]
            rows_all.append(row)
            if not ds:
                rows_abs.append(row)
        W = [5, 11, 22, 34, 6, 7, 18, 30, 9, 18, 9, 9, 9, 9, 28, 9, 45, 28, 28, 28, 50, 60]
        rows_abs.sort(key=lambda x: (str(x[6]), str(x[2])))
        sheet(wb.create_sheet("Absents", 1), LH, rows_abs, W)
        sheet(wb.create_sheet("Liste HRS"), LH, rows_all, W)

    leg = wb.create_sheet("Légende")
    legend = [
        [f"Rapport du scan de {cfg.lecteur} ({orig})", ""],
        ["Établi le", dt.date.today().strftime("%d.%m.%Y")],
        ["Projets", len(synth)],
        ["", ""],
        ["ID HRS probable", "Numéro « 1xxx.xx » le plus fréquent dans les noms de dossiers et de fichiers du projet. "
                            "Fiabilité forte : au moins 3 occurrences et 60 % des numéros vus. À confirmer."],
        ["Base DEV (MDP)", "Un MDP de ce numéro existe dans la base d'essai (réglage base_dev). "
                           "« ⚠ nom différent » : le numéro correspond, pas le nom."],
        ["DEV, même nom", "MDP de la base DEV dont le nom reprend un mot du nom du dossier (numéro à reprendre de là)."],
        ["N° offre (FO)", "Numéro de la fiche d'ouverture d'appel d'offres (calculation), différent du numéro HRS."],
        ["A · IFC architecte", "Au moins un IFC dont le nom ou le dossier désigne l'architecte (ARC, ARCH, Archi)."],
        ["A2 · IFC reçu, discipline à vérifier", "IFC sans indication de discipline, hors des dossiers de calculation."],
        ["B · IFC de calculation HRS", "Seulement des IFC produits par HRS pour le chiffrage (7. Calculation : EK, PIC, Easykutch)."],
        ["C · IFC inutilisable", "Seulement des IFC d'autres disciplines (structure, CVSE, géotechnique) ou copiés d'un autre projet."],
        ["D · Maquette native seule", "Revit ou ArchiCAD, sans IFC."],
        ["IFC retenus", "Après dédoublonnage (même nom, même taille) et dernier indice « #NN » par maquette."],
        ["Plans architecte", "PDF de plans (plan, coupe, façade, niveau, situation…) dont le nom ou le dossier désigne l'architecte. "
                             "Complet probable dès 10 plans distincts."],
        ["Proposition roadmap", "1 Prêt · 2 IFC à vérifier · 3 Maquette HRS à évaluer · 4 Plans seulement · 5 Hors périmètre pour l'instant."],
        ["ID HRS", "Code affaire de la « Liste projets pour Benchmarks » quand le dossier y est rapproché, sinon numéro du scan. "
                   "L'ID est une information facultative ; le nom du projet reste la clé (sans doublon)."],
        ["Rapprochement", "sûr : le code affaire est vu dans le dossier, ou au moins deux mots du nom correspondent. "
                          "à vérifier : un seul mot du nom et la commune."],
        ["ID scan ≠ liste", "Le numéro deviné par le scan diffère du code affaire de la liste : la liste fait foi."],
        ["Absents", "Projets de la liste HRS sans dossier rapproché dans les racines analysées. "
                             "La dernière colonne propose des dossiers ailleurs sur le serveur dont le nom ressemble."],
        ["Lecture seule","Le scan n'a rien modifié sur le serveur. Données confidentielles HRS."],
    ]
    for r in legend:
        leg.append(r)
    for row in leg.iter_rows():
        for c in row:
            c.font = F
            c.alignment = Alignment(wrap_text=True, vertical="top")
    leg["A1"].font = Font(name="Arial", size=12, bold=True, color=ORANGE)
    leg.column_dimensions["A"].width = 34
    leg.column_dimensions["B"].width = 110
    out.parent.mkdir(parents=True, exist_ok=True)
    wb.save(out)
