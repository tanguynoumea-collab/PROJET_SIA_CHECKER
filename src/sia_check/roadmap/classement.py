"""Étape 7 : état roadmap de chaque projet et tableau Excel (charte HRS).

États (décisions de l'utilisateur du 04.12.2026), premier cas qui s'applique :
1. Projet Treegram : cité par l'utilisateur (décisions du fichier de réglages) ;
2. Projet BIM OK : un IFC exploitable (architecture, avec pièces IfcSpace et niveaux), « (IFC ATTIC) » si Easy-KUTCH ;
3. Projet BIM OK (IFC ATTIC à exporter) : affaire Easy-KUTCH native d'au moins 3 Mo, sans IFC exploitable ;
4. Projet BIM OK (à compléter par les plans) : IFC d'architecture sans pièces ;
5. Projet Plan : pas de maquette, mais des plans d'étages exploitables (PDF vectoriels) ;
6. Minimum non atteint : le reste, raison en remarque.
Une maquette prime toujours sur les plans. La colonne « Notes de l'équipe » est gardée d'un calcul à l'autre.
Méthode : docs/V8_PIPELINE_ANALYSE.md, § 7.
"""

from __future__ import annotations

import collections
import datetime
import logging
import json
import re
import unicodedata
from pathlib import Path
from urllib.parse import unquote

import openpyxl
from openpyxl.styles import Alignment, Border, Font, PatternFill, Side
from openpyxl.worksheet.page import PageMargins

from . import pdf as pdf_mod
from .ifc import ifc_projet, type_ifc
from .reglages import Reglages
from .sources import EK_MO

log = logging.getLogger("sia_check.roadmap")
ORANGE, GRIS = "FF6600", "2D2D2D"
ORDRE = {"Projet Treegram": 0, "Projet BIM OK": 1, "Projet Plan": 2, "Minimum non atteint": 3}
NOTES = "Notes de l'équipe"


def base(etat):
    """État roadmap sans la précision « (IFC ATTIC) »."""
    return str(etat).split(" (")[0]


def infos(r):
    fortes, autres = [], []
    if r["Fiche d'ouverture"] == "oui":
        fortes.append("fiche d'ouverture")
    if r["Rapprochement"] == "sûr":
        fortes.append("liste HRS")
    if r["Tableaux surfaces / logements"]:
        fortes.append("tableaux surfaces")
    if r["Descriptif"] == "oui":
        autres.append("descriptif")
    if r["Dossier d'enquête"] == "oui":
        autres.append("dossier d'enquête")
    if r["Plan de situation"] == "oui":
        autres.append("plan de situation")
    n = len(fortes) + len(autres)
    return ("Oui" if fortes and n >= 2 else "Partiel" if n else "Non"), fortes + autres


RUE = re.compile(r"\b(?:rue|ruelle|chemin|ch\.|avenue|av\.|route|rte|place|boulevard|bd|quai|all[ée]e|impasse|sentier|"
                 r"promenade|passage|esplanade|square|cours|[\w-]*(?:strasse|str\.|weg|gasse|platz))\b", re.I)


def _texte(v) -> str:
    """Valeur de cellule nettoyée : espaces, « © », tirets de case vide."""
    t = re.sub(r"\s+", " ", str(v)).strip(" ©®™") if v not in (None, "") else ""
    return "" if t in ("-", "—", "?", "/") else t


def _nombre(v) -> str:
    """« 12'450 m2 », 12450.0 → « 12450 » ; rien si ce n'est pas un nombre."""
    if isinstance(v, (int, float)) and not isinstance(v, bool):
        return str(round(v)) if v > 0 else ""
    m = re.match(r"^\s*(\d[\d'’ ]*)(?:[.,]\d+)?\s*(?:m2|m²)?\s*$", str(v or ""))
    return re.sub(r"\D", "", m.group(1)) if m else ""


def adresse(situation: str) -> str:
    """Rue et localité d'une « Situation du bâtiment » : « Parcelles n°101, Chemin des Essais, 1000 Lausanne » →
    « Chemin des Essais, 1000 Lausanne ». Rien sans nom de rue (des numéros de parcelle ne placent pas le projet)."""
    m = re.search(r"\b(\d{4}) ([A-ZÀ-Ü][\w'’ -]*\w)", situation or "")
    if not m:
        return ""
    avant = [x.strip() for x in re.split(r"[,;]", situation[:m.start()]) if x.strip()]
    rue = next((x for x in reversed(avant) if RUE.search(x)), "")
    rue = re.sub(r"^\d+\s*-\s*|\s+(?:à|a)$", "", rue)          # « 328 - Avenue des Essais 9 », « Chemin … 5-7 à »
    return f"{rue}, {m.group(1)} {m.group(2).strip()}" if rue else ""


def identite(r: dict) -> dict:
    """Faits de la carte d'identité repérés au scan (fiche d'ouverture, ligne de la liste HRS si le rapprochement est
    sûr) : l'app en préremplit la fiche du projet qu'elle crée. Seules les valeurs trouvées sont écrites."""
    fo, li = r.get("_fo") or {}, r.get("_ligne_hrs") or {}
    lieu = _texte(fo.get("lieu"))
    out = {
        "nom": _texte(li.get("nom")) or _texte(fo.get("nom")),
        "commune": _texte(li.get("lieu")) or (re.split(r"\s*[/,(]\s*", lieu)[0] if lieu else ""),
        "canton": _texte(li.get("canton"))[:2].upper(),
        "adresse": adresse(_texte(fo.get("situation"))),
        "terrain": _nombre(fo.get("terrain")) or _nombre(li.get("terrain")),
        "type_batiment": _texte(fo.get("type_batiment")),
        "type_projet": _texte(fo.get("type_projet")),
        "unite_ref": _texte(fo.get("unite_ref")),
        "affectation": _texte(li.get("affectation")),
        "logements": _nombre(li.get("logements")),
        "maitre_ouvrage": _texte(fo.get("mo")),
        "sources": ", ".join(n for n, x in (("fiche d'ouverture", fo), ("liste HRS", li)) if x),
    }
    return {k: v for k, v in out.items() if v}


def nom(dossier, canton, annee):
    reste = re.sub(r"^\d{4}[ _]*(?:[A-Z]{2}(?=[ _-]))?[ _]*(?:-\s*)?", "", dossier).strip(" _-")
    reste = re.sub(r"^(?:AG|AI|AR|BE|BL|BS|FR|GE|GL|GR|JU|LU|NE|NW|OW|SG|SH|SO|SZ|TG|TI|UR|VD|VS|ZG|ZH) (?=[A-Z])", "", reste)
    reste = re.sub(r"\s*_\s*", " · ", reste)
    reste = re.sub(r"\s+-\s+", " · ", reste)
    return f"{reste} ({canton or '?'}, {annee or '?'})"


def code(r, v=None):
    """Code affaire, après vérification (verif_codes.py) quand elle existe."""
    c = r["Code affaire (liste)"]
    if c and r["Rapprochement"] == "sûr":
        return f"Code {c}"
    if v:
        if v["verdict"] == "confirmé":
            return f"Code {v.get('code_ok') or v['code']} (vérifié : {v['preuve'].split(' ; liste')[0]})"
        if v["verdict"] == "corrigé":
            return f"Code {v['code_ok']} (corrigé : {v['preuve'].split(' ; ')[0]})"
        if v["verdict"] == "rejeté":
            return f"N° {v['code']} vu dans le dossier écarté : code d'un autre projet (référence citée dans l'offre)"
        if v["verdict"] == "non confirmé":
            return f"N° {v['code']} vu dans le dossier, absent de la liste HRS (code non confirmé)"
        return f"Code {v['code']} ? ({v['verdict']})"
    if c:
        return f"Code {c} ? (à confirmer)"
    if r["ID HRS"]:
        return f"Code {r['ID HRS']} ? (deviné)"
    return None


def _code_sur(texte: str | None) -> str | None:
    """« 1746.00 » d'un code sûr ou vérifié ; rien pour un code deviné, à confirmer ou écarté."""
    m = re.match(r"Code (\d{3,5}(?:\.\d{1,2})?)(?: \((?:vérifié|corrigé)|$)", texte or "")
    return m.group(1) if m else None


def cle(texte: str) -> str:
    """Clé stable d'un projet (nom du fichier de suivi partagé) : minuscules sans accents, tirets."""
    t = unicodedata.normalize("NFKD", texte).encode("ascii", "ignore").decode().lower()
    return re.sub(r"[^a-z0-9]+", "-", t).strip("-") or "projet"


def etat_projet(tg, v_ifc: str, ek: dict | None, v_pdf: str) -> tuple[str, str, bool, bool]:
    """(état roadmap, valeur IFC affichée, affaire EK retenue, IFC sans pièces) d'un projet."""
    ek_ok = bool(ek) and ek["mo_max"] >= EK_MO and not v_ifc.startswith("Oui")   # IFC ATTIC exportable de l'affaire EK
    sans_pieces = v_ifc == "Sans pièces"
    if ek_ok:
        v_ifc = "IFC ATTIC à exporter"
    if tg:
        etat = "Projet Treegram"
    elif v_ifc.startswith("Oui"):
        etat = "Projet BIM OK"
    elif ek_ok:                          # décision du 04.12.2026 : affaire Easy-KUTCH = projet BIM ATTIC
        etat = "Projet BIM OK (IFC ATTIC à exporter)"
    elif sans_pieces:                    # maquette sans pièces : projet BIM, complété grâce aux plans
        etat = "Projet BIM OK (à compléter par les plans)"
    elif v_pdf.startswith("Oui"):
        etat = "Projet Plan"
    else:
        etat = "Minimum non atteint"
    if v_ifc == "Oui (IFC ATTIC)" and etat in ("Projet Treegram", "Projet BIM OK"):
        etat += " (IFC ATTIC)"
    elif ek_ok and etat == "Projet Treegram":
        etat += " (IFC ATTIC à exporter)"
    return etat, v_ifc, ek_ok, sans_pieces


def cibles_pdf(cfg: Reglages, syn: list[dict], ifcs: dict, pdfs: dict, ek: dict) -> dict:
    """Projets à lire en entier (étape 4b), d'après un premier classement sans lecture complète."""
    out = {}
    for r in syn:
        d = r["Dossier"]
        v_ifc = ifc_projet(ifcs.get(d, []))[0]
        v_pdf = pdf_mod.pdf_projet(pdfs.get(d))[0]
        etat = etat_projet(cfg.treegram.get(d), v_ifc, ek.get(d), v_pdf)[0]
        if pdf_mod.cible(base(etat), v_pdf):
            out[d] = {"etat": base(etat), "pdf": v_pdf, "lien": cfg.reseau(r["Chemin"])}
    return out


def lignes(cfg: Reglages, syn: list[dict], origines: dict, ifcs: dict, pdfs: dict, complets: dict, codes: dict,
           ek: dict, natifs: dict) -> list[tuple]:
    """(projet, origine, état, IFC, plans, infos, remarques, chemin, détail) par projet, triées par état puis par nom.

    Le détail (dict) sert à l'inventaire lu par l'app : dossier, code affaire, IFC retenu, affaire Easy-KUTCH…
    """
    out = []
    for r in syn:
        d = r["Dossier"]
        v_ifc, b_ifc, note_ifc = ifc_projet(ifcs.get(d, []))
        etat_ifc = r["État IFC"] or ""
        if not ifcs.get(d) and etat_ifc.startswith("D"):
            note_ifc = "maquette native seule, pas d'IFC"
        v_pdf, note_pdf = pdf_mod.pdf_projet(pdfs.get(d))
        x = complets.get(d)
        if x:
            pre = cibles_pdf(cfg, [r], ifcs, pdfs, ek).get(d)     # cible actuelle (état et plans avant lecture complète)
            x = {**x, **({k: pre[k] for k in ("etat", "pdf")} if pre else {})}
        v_pdf, note_pdf = pdf_mod.pdf_approfondi(x, v_pdf, note_pdf)
        v_inf, sources = infos(r)
        tg = cfg.treegram.get(d)
        e = ek.get(d)
        etat, v_ifc, ek_ok, sans_pieces = etat_projet(tg, v_ifc, e, v_pdf)
        rem = []
        if tg:
            rem.append(f"Treegram « {tg[0]} »" + ("" if tg[1] else " (rattachement probable, à confirmer)") + " : " + tg[2])
        if d in cfg.remarques:
            rem.append(cfg.remarques[d].rstrip(". "))
        if d in cfg.codes and not cfg.codes[d][0]:          # décision : aucun code de la liste HRS pour ce dossier
            rem.append("Pas de code affaire" + (f" : {cfg.codes[d][1]}" if cfg.codes[d][1] else ""))
        elif (c := code(r, codes.get(d))) and not (tg and "code" in tg[2]):   # le code vérifié Treegram prime
            rem.append(c)
        if r["Base DEV (MDP)"]:
            rem.append("déjà dans la base DEV")
        if e and not v_ifc.startswith("Oui"):
            rem.append(f"affaire Easy-KUTCH : {e['archives']} archive{'s' if e['archives'] > 1 else ''}, la plus récente "
                       f"du {e['derniere']} ({e['mo_max']} Mo au plus), {e['chemin']}"
                       + ("" if ek_ok else " ; archive légère : maquette à vérifier"))
        if note_ifc:
            rem.append(("IFC existant : " if ek_ok and sans_pieces else "") + note_ifc)
        if natifs.get(d):
            lg, mo, rel = natifs[d][0]
            n = len(natifs[d])
            rem.append(f"maquette native d'architecte : {rel} ({lg}, {mo:.0f} Mo)"
                       + (f" et {n - 1} autre{'s' if n > 2 else ''}" if n > 1 else ""))
        if v_pdf != "Non" or base(etat) != "Minimum non atteint":
            rem.append("Plans : " + note_pdf)
        elif note_pdf:
            rem.append(note_pdf)
        if etat.endswith("(à compléter par les plans)") and not v_pdf.startswith("Oui"):
            rem.insert(0, "Attention : pas de jeu de plans exploitable pour compléter la maquette")
        if etat == "Minimum non atteint":
            pourquoi = {"Partiel": "plans d'étage vectoriels trop partiels", "Scans": "plans scannés seulement (pas de texte)"}
            raison = pourquoi.get(v_pdf, "pas de plans d'étage exploitables")
            raison = ("IFC sans pièces et " + raison) if sans_pieces else ("Ni IFC exploitable, " + raison)
            rem.insert(1 if tg else 0, raison)
        if sources:
            rem.append("infos : " + ", ".join(sources))
        txt = " ; ".join(rem)
        c_ok = None if (d in cfg.codes and not cfg.codes[d][0]) else _code_sur(code(r, codes.get(d)))
        ch = r["Chemin"]
        detail = {
            "dossier": d, "canton": r["Canton"] or "", "annee": str(r["Année"] or ""), "code": c_ok or "",
            "treegram": tg[0] if tg else "",
            "ifc_retenu": ({"fichier": b_ifc["fichier"], "chemin": ch + "\\" + b_ifc["rel"],
                            "logiciel": b_ifc.get("app_court", ""), "detail": b_ifc.get("detail", ""),
                            "exploitable": v_ifc.startswith("Oui")} if b_ifc else None),
            "easykutch": ({"chemin": ch + "\\" + e["chemin"], "mo": e["mo_max"], "date": e["derniere"]}
                          if e and ek_ok else None),
            "maquette_native": ({"chemin": ch + "\\" + natifs[d][0][2], "logiciel": natifs[d][0][0]}
                                if natifs.get(d) else None),
            "identite": identite(r),
        }
        out.append((nom(d, r["Canton"], r["Année"]), origines.get(r["Chemin"], r["Origine"]), etat, v_ifc, v_pdf, v_inf,
                    txt[:1].upper() + txt[1:], r["Chemin"], detail))
    for n_, rem in cfg.treegram_sans_dossier:
        out.append((n_, "", "Projet Treegram", "—", "—", "—", rem, "nom:" + n_,
                    {"dossier": "", "canton": "", "annee": "", "code": "", "treegram": n_, "ifc_retenu": None,
                     "easykutch": None, "maquette_native": None, "identite": {}}))
    out.sort(key=lambda l: (ORDRE[base(l[2])], l[0].lower()))
    return out


def lire_notes(cfg: Reglages, tableau: Path) -> dict:
    """Notes de l'équipe du tableau existant : {chemin du dossier (ou « nom:<projet> ») : note}."""
    if not tableau.exists():
        return {}
    try:
        ws = openpyxl.load_workbook(tableau)["Projets"]
    except Exception as ex:      # fichier ouvert dans Excel, abîmé
        log.warning("notes de l'équipe non relues (%s) : %s", tableau.name, ex)
        return {}
    entete = [c.value for c in ws[4]]
    if NOTES not in entete:
        return {}
    k = entete.index(NOTES)
    out = {}
    for r in ws.iter_rows(min_row=5):
        if not r[k].value:
            continue
        cle = cfg.affiche(unquote(r[1].hyperlink.target)) if r[1].hyperlink else "nom:" + str(r[0].value)
        out[cle] = r[k].value
    return out


def ecrire_tableau(cfg: Reglages, lignes: list[tuple], ifcs: dict, pdfs: dict, dst: Path, notes: dict) -> Path:
    """Écrit le tableau ; si `dst` est ouvert dans Excel, écrit « <nom> (nouveau).xlsx » à côté et le renvoie."""
    origines = ", ".join(dict.fromkeys([r.origine for r in cfg.racines] + [o for o, _ in cfg.isoles]))
    ordre = ORDRE
    out = openpyxl.Workbook()
    ws = out.active
    ws.title = "Projets"
    f = lambda **k: Font(name="Arial", color=k.pop("color", GRIS), **k)  # noqa: E731
    fin = Side(style="thin", color="BFBFBF")
    bord = Border(top=fin, bottom=fin, left=fin, right=fin)
    cpt = collections.Counter(base(l[2]) for l in lignes)
    attic = collections.Counter(base(l[2]) for l in lignes if l[2].endswith("(IFC ATTIC)"))
    acomp = collections.Counter(base(l[2]) for l in lignes if l[2].endswith("(à compléter par les plans)"))
    aexp = collections.Counter(base(l[2]) for l in lignes if l[2].endswith("(IFC ATTIC à exporter)"))
    ws["A1"] = f"{cfg.titre} : état roadmap après vérification des IFC et des plans"
    ws["A1"].font = f(bold=True, size=13)
    ws["A2"] = (f"Établi le {datetime.date.today():%d.%m.%Y} · {len(lignes)} projets · "
                + " · ".join(f"{k} : {cpt[k]}" + "".join(f", dont {v} {t}" for v, t in ((attic[k], "IFC ATTIC"), (aexp[k], "IFC ATTIC à exporter"), (acomp[k], "à compléter par les plans")) if v)
                              for k in ordre))
    ws["A2"].font = f(size=9, color="7F7F7F")
    ws.append([])
    ws.append(["Projet", "Dossier d'origine sur le serveur", "État roadmap", "IFC exploitable", "Plans PDF exploitables",
               "Infos carte d'identité", "Remarques", "Notes de l'équipe"])
    for c in ws[4]:
        c.font = f(bold=True, color="FFFFFF")
        c.fill = PatternFill("solid", fgColor=ORANGE)
        c.alignment = Alignment(horizontal="center", vertical="center", wrap_text=True)
        c.border = bord
    fond_etat = {"Projet Treegram": "DDEBF7", "Projet BIM OK": "C6E0B4", "Projet Plan": "E2F0D9", "À vérifier": "FFE5CC",
                 "Minimum non atteint": "EDEDED"}
    def fond(v):
        v = str(v or "")
        return ("E2F0D9" if v.startswith("Oui") or v == "IFC ATTIC à exporter" else "FFE5CC" if v in ("Partiel", "À vérifier", "Scans", "Sans pièces")
                else "EDEDED" if v == "Non" else None)
    liens = {}
    for l in lignes:
        ws.append(list(l[:7]) + [notes.get(l[7], "")])
        row = ws.max_row
        liens[row] = (l[7], l[1])
        for i, c in enumerate(ws[row]):
            c.font = f(size=9, bold=(i == 2))
            c.border = bord
            c.alignment = Alignment(vertical="top", wrap_text=True, horizontal="center" if 2 <= i <= 5 else "left")
            col = fond_etat[base(c.value)] if i == 2 else fond(c.value) if 3 <= i <= 5 else None
            if col:
                c.fill = PatternFill("solid", fgColor=col)
        o = ws.cell(row, 2)
        chemin, origine = liens.get(row, (None, None))
        if chemin and not chemin.startswith("nom:"):   # lien cliquable vers le dossier du projet (chemin réseau)
            o.hyperlink = cfg.reseau(chemin)
            o.value = origine
            o.font = f(size=9, color="0563C1", underline="single")
    for col, w in zip("ABCDEFGH", (34, 20, 18, 12, 13, 12, 80, 30)):
        ws.column_dimensions[col].width = w
    ws.row_dimensions[4].height = 30
    ws.freeze_panes = "B5"
    ws.auto_filter.ref = f"A4:H{ws.max_row}"
    ws.print_title_rows = "4:4"
    ws.page_setup.paperSize = ws.PAPERSIZE_A4
    ws.page_setup.orientation = "landscape"
    ws.page_setup.fitToWidth, ws.page_setup.fitToHeight = 1, 0
    ws.sheet_properties.pageSetUpPr.fitToPage = True
    ws.page_margins = PageMargins(left=0.4, right=0.4, top=0.5, bottom=0.5)
    ws.oddFooter.center.text = "Page &P / &N"

    # détail des IFC lus
    wi = out.create_sheet("IFC vérifiés")
    wi.append(["Dossier", "Fichier", "Rôle (nom)", "Logiciel", "Verdict", "Détail", "Pièces", "Niveaux", "Murs",
               "Portes + fenêtres", "Éléments techniques", "Taille (Mo)", "Lecture", "Chemin relatif"])
    for d in sorted(ifcs):
        for x in sorted(ifcs[d], key=lambda x: x["fichier"].lower()):
            c = x.get("counts", {})
            t, murs, ouv, mep = type_ifc(c) if c else ("", 0, 0, 0)
            wi.append([d, x["fichier"], x["role"], x.get("app_court", ""), x.get("verdict", ""), x.get("detail", ""),
                       c.get("IFCSPACE", 0), c.get("IFCBUILDINGSTOREY", 0), murs, ouv, mep, x["mo"],
                       "partielle" if x.get("echantillon") else "complète" if c else "", x["rel"]])
    # détail des plans
    wp = out.create_sheet("Plans vérifiés")
    wp.append(["Dossier", "PDF", "Plans d'étage repérés", "Dont architecte", "Niveaux (noms)", "Fichier lu", "Pages",
               "Format (mm)", "Mots", "Aires m²", "Échelle", "Vectoriel", "Chemin relatif"])
    for d in sorted(pdfs):
        p = pdfs[d]
        for x in p["lus"] or [{}]:
            wp.append([d, p["pdf"], p["candidats"], p["candidats_archi"], ", ".join(p["niveaux"]), x.get("fichier", ""),
                       x.get("pages"), " × ".join(map(str, x.get("format_mm", []))), x.get("mots"), x.get("aires_m2"),
                       "oui" if x.get("echelle") else "", "oui" if x.get("mots", 0) > 50 else ("non" if x else ""),
                       x.get("rel", "")])
    for w in (wi, wp):
        for c in w[1]:
            c.font = f(bold=True, color="FFFFFF")
            c.fill = PatternFill("solid", fgColor=ORANGE)
            c.alignment = Alignment(wrap_text=True, vertical="center")
        for row in w.iter_rows(min_row=2):
            for c in row:
                c.font = f(size=9)
        w.freeze_panes = "B2"
        w.auto_filter.ref = w.dimensions
        w.column_dimensions["A"].width = 34
        w.column_dimensions["B"].width = 40 if w is wi else 8
        w.column_dimensions["F"].width = 40 if w is wp else 28

    lg = out.create_sheet("Légende")
    for ligne in [
        ("Dossier d'origine sur le serveur", f"Dossier de tête dans {cfg.lecteur} ({origines}) ; le lien "
                                             "ouvre le dossier du projet sur le partage réseau."),
        ("Projet Treegram", "Projet cité par l'utilisateur comme traité avec Treegram (décisions du fichier de réglages). "
                            "Rattachement vérifié par les références HRS et les codes de la liste HRS ; la preuve est "
                            "en remarque. « Probable, à confirmer » : nom proche seulement."),
        ("Projet BIM OK", "Au moins un IFC exploitable par l'algorithme : maquette d'architecture (murs, portes, fenêtres) "
                          "avec des pièces IfcSpace et des niveaux. Les IFC techniques (CVSE) ou de structure ne conviennent pas."),
        ("… (à compléter par les plans)", "Maquette d'architecture lue en entier mais sans pièces IfcSpace (parfois avec "
                                          "murs et ouvertures en éléments génériques) : projet BIM dont les pièces et "
                                          "surfaces seront complétées grâce aux plans (décision du 04.12.2026)."),
        ("… (IFC ATTIC à exporter)", "Pas d'IFC exploitable, mais l'affaire Easy-KUTCH de la calculation est dans le dossier "
                                     "(archive .wdz d'au moins 3 Mo, chemin en remarque) : l'IFC ATTIC peut en être exporté. "
                                     "Compté comme Projet BIM OK (décision du 04.12.2026). Une archive plus légère est seulement "
                                     "signalée en remarque."),
        ("… (IFC ATTIC)", "L'IFC exploitable est une maquette Attic+ / Easy-KUTCH faite par la calculation HRS, et non un "
                          "IFC d'architecte. Comptée comme Projet BIM OK (décision du 04.12.2026)."),
        ("Projet Plan", "Pas d'IFC exploitable, mais des plans d'étages en PDF vectoriels (texte lisible), pour le futur "
                        "pipeline d'extraction des surfaces SIA depuis les PDF."),
        ("Minimum non atteint", "Ni IFC exploitable ni jeu de plans d'étage vectoriels : le projet ne peut pas être traité "
                                "pour l'instant. La raison est en remarque (IFC sans pièces, plans scannés, plans trop partiels)."),
        ("IFC exploitable", "Oui : IFC d'architecture avec pièces. Oui (IFC ATTIC) : maquette Easy-KUTCH de la calculation "
                            "HRS, qui contient pièces et murs ; comptée comme Projet BIM OK (décision du 04.12.2026). Sans pièces : IFC d'architecture lu en entier, sans aucune "
                            "pièce IfcSpace (demander un export avec les zones). Contenu lu fichier par fichier (onglet « IFC vérifiés »)."),
        ("Plans PDF exploitables", "Plans d'étage repérés au nom (coupes, façades, détails, plans techniques écartés), puis "
                                   "4 au plus ouverts par projet (onglet « Plans vérifiés »). Oui : vectoriels et plusieurs "
                                   "niveaux ou jeu multipage. Lecture complète (04.12.2026) pour les cas douteux et les projets sans plans : tous les "
                                   "PDF du dossier ouverts (150 au plus), 8 pages par fichier. Oui : au moins 3 pages de plans "
                                   "d'étage vectoriels. Partiel : 1 ou 2 pages. Scans : plans scannés seulement. « Auteur non "
                                   "précisé » : aucun architecte cité au cartouche."),
        ("Infos carte d'identité", "Oui : fiche d'ouverture remplie, liste HRS (rapprochement sûr) ou tableaux de surfaces, "
                                   "plus une autre source. Partiel : seulement descriptif, dossier d'enquête ou plan de situation."),
        ("Maquette native d'architecte", "Revit, ArchiCAD, Vectorworks ou Allplan de l'architecte (PIC, chantier, "
                                         "technique, structure et terrain exclus), signalée en remarque : en réserve pour "
                                         "un nouvel export IFC (avec les zones et les niveaux) si l'IFC présent est incomplet."),
        ("Notes de l'équipe", "Colonne libre : ce qui y est écrit est gardé quand le tableau est recalculé (même dossier)."),
        ("Code", "« Code 1746.00 » : code affaire de la liste HRS. « vérifié » : le code ou le nom du projet de la liste "
                 "se retrouve dans le dossier. « corrigé » : code établi par les références HRS. « N° … écarté » : numéro vu "
                 "dans le dossier mais attribué à un autre projet dans la liste HRS. « non confirmé » : numéro absent de la liste."),
    ]:
        lg.append(ligne)
    for row in lg.iter_rows():
        row[0].font = f(bold=True)
        row[1].font = f()
        for c in row:
            c.alignment = Alignment(vertical="top", wrap_text=True)
    lg.column_dimensions["A"].width = 26
    lg.column_dimensions["B"].width = 110
    dst.parent.mkdir(parents=True, exist_ok=True)
    try:
        out.save(dst)
    except PermissionError:
        autre = dst.with_name(f"{dst.stem} (nouveau){dst.suffix}")
        out.save(autre)
        log.warning("%s est ouvert : tableau écrit dans %s", dst.name, autre.name)
        return autre
    return dst


def ecrire_inventaire(cfg: Reglages, lignes: list[tuple], dst: Path, notes: dict) -> Path:
    """Inventaire lu par le module Roadmap de l'app (JSON, une entrée par projet, mêmes données que le tableau).

    La clé de chaque projet (nom du dossier, sinon nom Treegram) nomme son fichier de suivi partagé : elle ne change pas
    d'un calcul à l'autre. Deux dossiers homonymes (racines différentes) reçoivent un suffixe d'origine.
    """
    vues: dict[str, int] = {}
    projets = []
    for l in lignes:
        det = l[8]
        k = cle(det["dossier"] or "treegram " + l[0])
        if k in vues:
            vues[k] += 1
            k = f"{k}-{cle(l[1] or 'bis')}"
        vues.setdefault(k, 1)
        chemin = "" if l[7].startswith("nom:") else l[7]
        projets.append({
            "cle": k, "nom": l[0], "origine": l[1], "chemin": chemin, "lien": cfg.reseau(chemin) if chemin else "",
            "etat": l[2], "categorie": base(l[2]), "ifc": l[3], "plans": l[4], "infos": l[5], "remarques": l[6],
            "notes": notes.get(l[7], ""), **det,
        })
    cpt = collections.Counter(p["categorie"] for p in projets)
    doc = {
        "version": 1,
        "titre": cfg.titre,
        "etabli": f"{datetime.datetime.now():%d.%m.%Y %H:%M}",
        "tableau": cfg.tableau.name,
        "compteurs": {k: cpt.get(k, 0) for k in ORDRE},
        "projets": projets,
    }
    dst.parent.mkdir(parents=True, exist_ok=True)
    tmp = dst.with_suffix(".tmp")
    tmp.write_text(json.dumps(doc, ensure_ascii=False, indent=1), encoding="utf-8")
    tmp.replace(dst)                      # l'app ne lit jamais un fichier à moitié écrit
    return dst
