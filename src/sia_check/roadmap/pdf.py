"""Étape 4 : lecture des plans PDF (lecture seule) et verdict « plans exploitables » par projet.

4a. Échantillon : plans d'étage candidats au nom (coupes, façades, détails, techniques, situation, PIC… écartés),
    niveaux comptés au nom, 4 PDF ouverts au plus par projet (architecte et plus récents d'abord).
4b. Lecture complète, pour les cas non tranchés : tous les PDF du dossier (administratifs et techniques écartés au
    nom), 150 au plus, 8 pages par fichier. Une page est un plan d'étage si elle a du texte, un format de plan, un mot
    de niveau ou « plan » et une échelle ou des aires en m², et n'est pas une coupe ou une façade. Le cartouche donne
    l'architecte.
Un PDF qui ne s'ouvre pas par son chemin est relu par le chemin long (\\\\?\\UNC\\…), en mémoire.
Reprise : les JSON sont réécrits après chaque projet. Méthode : docs/V8_PIPELINE_ANALYSE.md, § 4.
"""

from __future__ import annotations

import collections
import json
import logging
import os
import re
import time
import unicodedata
from multiprocessing import Pool
from pathlib import Path

import openpyxl

from .reglages import Reglages

log = logging.getLogger("sia_check.roadmap")
MAXI = 150   # PDF ouverts au plus par projet en lecture complète (indices de plan au nom d'abord, puis les plus gros)

EXCLU = re.compile(
    r"coupe|cpe\b|fa[cç]ade|elevation|élévation|situation|\bsit\b|detail|détail|\bdet\b|sch[eé]ma|synopti|rep[eé]rage|"
    r"coordination|incendie|aeai|cvs|elec|[eé]lectri|sanit|chauff|ventil|\bmep\b|\bcv\b|struct|armature|coffrage|"
    r"ing[eé]nieur|g[eé]otech|d[eé]moli|paysag|am[eé]nagement|ext[eé]rieur|cadastre|g[eé]om[eè]tre|canalis|"
    r"\bcfc\b|soumission|finition|menuiser|serrur|carrelage|faux.plafond|plafond|\bstatique|\bbeton|b[eé]ton|"
    r"\bpic\b|installation de chantier|signal|g[eé]n[eé]ral|cahier|devis|contrat|convention|planning|bpe|"
    r"photo|perspective|rendu|image|visuel|esquisse|maquette", re.I)
NIVEAU = re.compile(
    r"rez|\brdc\b|ground|\bgf\b|[eé]tage|\betg\b|niveau|level|sous[- ]?sol|\bss ?-?\d|\bs0?\d\b|\bsb\b|"
    r"attique|combles|\bn ?-?\d{1,2}\b|\be ?-?\d{1,2}\b|\br ?\+ ?\d|\bniv\b|\bpl(?:an)?s? ?(?:du|d['’])?", re.I)
PLAN = re.compile(r"\bplans?\b|\bpla\b|\bpln\b|\bpl\b|grundriss|overall plan", re.I)


def n(s):
    s = unicodedata.normalize("NFKD", str(s or ""))
    return "".join(c for c in s if not unicodedata.combining(c)).lower()


def niveau_de(nom):
    t = n(nom)
    if re.search(r"sous[- ]?sol|\bss ?-?\d|\bs0?\d\b|\bsb\b|-1\b|n-\d", t):
        return "sous-sol"
    if re.search(r"rez|\brdc\b|ground|\bgf\b|\bn ?0\d?\b|\be ?0\b|\br\b", t):
        return "rez"
    if re.search(r"attique|combles", t):
        return "attique"
    m = re.search(r"(?:[eé]tage|\betg|level|\bn|\be|\br ?\+) ?(\d{1,2})\b", t)
    if m:
        return f"étage {int(m.group(1))}"
    return None


def candidat(r):
    if r["Auteur"] == "Autre discipline":
        return False
    nom = r["Fichier"]
    chemin = r["Chemin relatif"] or ""
    if nom.startswith("._"):      # fichier parasite macOS (AppleDouble), pas un PDF
        return False
    if EXCLU.search(n(nom)) or EXCLU.search(n(os.path.dirname(chemin)).split("\\")[-1] if "\\" in chemin else ""):
        return False
    return bool(NIVEAU.search(n(nom)) or PLAN.search(n(nom)))


def _long(path: str) -> str:
    if os.name == "nt" and path.startswith("\\\\") and not path.startswith("\\\\?\\"):
        return "\\\\?\\UNC\\" + path[2:]
    return path


def _ouvrir_doc(path: str):
    """Document PyMuPDF, ou le message d'erreur. Lecteur décroché : on réessaie ; chemin trop long : lu en mémoire."""
    import pymupdf
    err = ""
    for essai in range(4):
        try:
            return pymupdf.open(path)
        except Exception as ex:   # lecteur décroché, PDF abîmé, chemin trop long
            err = str(ex)
            if "no such file" in err.lower() or "cannot open" not in err.lower():
                time.sleep(10 * (essai + 1) if essai < 3 else 0)
            else:
                break
    try:
        data = open(_long(path), "rb").read()
    except OSError as ex:
        return f"illisible : {ex}"
    if not data:
        return "fichier vide (0 octet)"
    try:
        return pymupdf.open(stream=data, filetype="pdf")
    except Exception as ex:
        return str(ex) or err


def _ouvrir_echantillon(path):
    out = {"chemin": path}
    doc = _ouvrir_doc(path)
    if isinstance(doc, str):
        out["erreur"] = doc[:200]
        return out
    try:
        out["pages"] = doc.page_count
        p = doc[0]
        w, h = p.rect.width / 72 * 25.4, p.rect.height / 72 * 25.4
        out["format_mm"] = [round(max(w, h)), round(min(w, h))]
        txt = p.get_text("text") or ""
        out["mots"] = len(txt.split())
        t = n(txt)
        out["aires_m2"] = len(re.findall(r"\d[\d'’ ]*[.,]?\d*\s*m(?:2|²)", txt))
        out["echelle"] = bool(re.search(r"1\s*[:/]\s*(50|100|200|250|500)\b", t))
        out["niveau_txt"] = bool(re.search(r"rez|etage|sous-sol|niveau|attique|combles", t))
        out["archi_txt"] = bool(re.search(r"architect", t))
        imgs = p.get_images()
        out["images"] = len(imgs)
        try:
            out["traits"] = len(p.get_cdrawings()) if out["mots"] < 30 else None
        except Exception:
            out["traits"] = None
    except Exception as ex:
        out["erreur"] = str(ex)[:200]
    finally:
        doc.close()
    return out


def projets(rapport, cfg):
    wb = openpyxl.load_workbook(rapport, read_only=True)
    rows = list(wb["Plans PDF"].iter_rows(values_only=True))
    R = [dict(zip(rows[0], r)) for r in rows[1:]]
    par = collections.defaultdict(list)
    for r in R:
        par[r["Dossier"]].append(r)
    out = []
    for d, L in par.items():
        cands = [r for r in L if candidat(r)]
        uniq = {}
        for r in cands:
            uniq.setdefault(n(r["Fichier"]), r)
        cands = list(uniq.values())
        niveaux = sorted({x for x in (niveau_de(r["Fichier"]) for r in cands) if x})
        tri = sorted(cands, key=lambda r: (r["Auteur"] != "Architecte", -(r["Modifié le"].timestamp() if r["Modifié le"] else 0)))
        # un échantillon varié : 4 fichiers de dossiers différents si possible
        ech, vus = [], set()
        for r in tri:
            dd = os.path.dirname(r["Chemin relatif"])
            if dd in vus and len(tri) > 8:
                continue
            vus.add(dd)
            ech.append(r)
            if len(ech) == 4:
                break
        out.append({"dossier": d, "pdf": len(L), "archi": sum(r["Auteur"] == "Architecte" for r in L),
                    "candidats": len(cands), "candidats_archi": sum(r["Auteur"] == "Architecte" for r in cands),
                    "niveaux": niveaux, "exemples": [r["Fichier"] for r in tri[:6]],
                    "echantillon": [{"fichier": r["Fichier"], "rel": r["Chemin relatif"], "auteur": r["Auteur"],
                                     "chemin": cfg.reseau(r["Dossier projet"] + "\\" + r["Chemin relatif"])} for r in ech]})
    return out


def un_projet(p):
    p = dict(p)
    p["lus"] = [{**e, **_ouvrir_echantillon(e["chemin"])} for e in p["echantillon"]]
    return p


def _ecrire(dst: Path, done) -> None:
    tmp = dst.with_suffix(dst.suffix + ".tmp")
    tmp.write_text(json.dumps(done, ensure_ascii=False), encoding="utf-8")
    os.replace(tmp, dst)


def echantillon(cfg: Reglages, rapport: Path, dst: Path, processus: int = 3) -> int:
    """4a : lit l'échantillon des projets pas encore lus et complète `dst` (verif_pdf.json)."""
    todo = projets(rapport, cfg)
    done = {}
    if dst.exists():
        done = {x["dossier"]: x for x in json.loads(dst.read_text(encoding="utf-8"))}
    todo = [p for p in todo if p["dossier"] not in done]
    log.info("PDF (échantillon) : %d projets à lire (%d déjà lus)", len(todo), len(done))
    t0 = time.time()
    if todo:
        with Pool(processus) as pool:
            for i, r in enumerate(pool.imap_unordered(un_projet, todo), 1):
                done[r["dossier"]] = r
                _ecrire(dst, list(done.values()))
                vect = sum(1 for x in r["lus"] if x.get("mots", 0) > 50)
                log.info("%d/%d %s · candidats %d · niveaux %d · vectoriels %d/%d · %.0f s", i, len(todo),
                         r["dossier"][:45], r["candidats"], len(r["niveaux"]), vect, len(r["lus"]), time.time() - t0)
    return len(todo)


def lire_echantillon(dst: Path) -> dict:
    return {p["dossier"]: p for p in json.loads(dst.read_text(encoding="utf-8"))} if dst.exists() else {}


# ---------------------------------------------------------------- 4b. lecture complète
ADMIN = re.compile(r"facture|contrat|devis|\bpv\b|proces.verbal|offre|soumission|cahier|planning|attestation|"
                   r"certificat|assurance|commande|bulletin|rapport|note de calcul|descriptif|cfc|budget|"
                   r"estimation|decompte|garantie|courrier|lettre|formulaire|questionnaire|reponse|fiche|"
                   r"\bcv\b|reference|plaquette|organigramme|statuts|extrait|registre|police|bon\b", re.I)
TECH = re.compile(r"\bcvs|\bcvc|sanit|electri|\belec|chauff|ventil|sprinkl|\bmcr\b|armature|coffrage|struct|"
                  r"geotech|canalis|\bipe\b|\bing\b", re.I)


def fichiers(cib, P, cfg):
    par = {}
    for p in P:
        if p["dossier"] not in cib:
            continue
        L = []
        for nom, taille, _ in p["fichiers"]:
            base = os.path.basename(nom)
            if not nom.lower().endswith(".pdf") or base.startswith("._") or taille < 60_000:
                continue
            if ADMIN.search(n(base)) or TECH.search(n(base)):
                continue
            indice = bool(NIVEAU.search(n(base)) or PLAN.search(n(base)))
            if cib[p["dossier"]]["etat"] == "Projet Plan" and not indice:
                continue     # plans déjà jugés bons : on ne cherche que l'auteur, sur les plans d'étage
            L.append({"rel": nom, "octets": taille, "indice": indice,
                      "chemin": cfg.long(p["chemin"] + "\\" + nom)})
        L.sort(key=lambda f: (not f["indice"], -f["octets"]))
        par[p["dossier"]] = L[:MAXI]
    return par


def page_info(p):
    w, h = p.rect.width / 72 * 25.4, p.rect.height / 72 * 25.4
    fmt = max(w, h)
    txt = p.get_text("text") or ""
    t = n(txt)
    mots = len(txt.split())
    aires = len(re.findall(r"\d[\d'’ ]*[.,]?\d*\s*m(?:2|²)", txt))
    ech = bool(re.search(r"1\s*[:/]\s*(50|100|200|250|500)\b", t))
    niv = bool(re.search(r"\brez\b|etage|sous-sol|niveau|attique|combles|\bplan\b", t))
    plan = mots > 50 and fmt >= 410 and niv and (ech or aires > 0)
    scan = mots <= 30 and fmt >= 410 and len(p.get_images()) >= 1
    archi = None
    m = re.search(r"architect[a-z]*\s*[:\-]?\s*([^\n]{3,60})", txt, re.I)
    if m:
        archi = " ".join(m.group(1).split())[:60]
    return {"fmt": round(fmt), "mots": mots, "aires": aires, "plan": plan, "scan": scan, "archi": archi,
            "coupe": bool(re.search(r"\bcoupe|facade|elevation", t)) and not re.search(r"\bplan\b", t)}


def ouvrir_complet(f):
    out = {"rel": f["rel"], "octets": f["octets"]}
    doc = _ouvrir_doc(f["chemin"])
    if isinstance(doc, str):
        out["erreur"] = doc[:150]
        return out
    try:
        out["pages"] = doc.page_count
        P = [page_info(doc[i]) for i in range(min(8, doc.page_count))]
        out["plans"] = sum(x["plan"] and not x["coupe"] for x in P)
        out["scans"] = sum(x["scan"] for x in P)
        out["aires"] = sum(x["aires"] for x in P if x["plan"])
        out["archi"] = sorted({x["archi"] for x in P if x["archi"]})[:3]
        out["fmt"] = max((x["fmt"] for x in P), default=0)
    except Exception as ex:
        out["erreur"] = str(ex)[:150]
    finally:
        doc.close()
    return out


def un_projet_complet(args):
    d, L = args
    return d, [ouvrir_complet(f) for f in L]


def complet(cfg: Reglages, cib: dict, P: list[dict], dst: Path, processus: int = 4) -> int:
    """4b : lecture complète des projets ciblés {dossier: {etat, pdf, lien}} pas encore lus ; complète `dst`."""
    par = fichiers(cib, P, cfg)
    done = json.loads(dst.read_text(encoding="utf-8")) if dst.exists() else {}
    todo = [(d, v) for d, v in par.items() if d not in done]
    log.info("PDF (lecture complète) : %d projets ciblés, %d à lire, %d PDF", len(cib), len(todo),
             sum(len(v) for _, v in todo))
    for d, v in todo:
        if not v:                                  # aucun PDF à ouvrir : constat sans lecture
            done[d] = {**cib[d], "lus": []}
    todo = [(d, v) for d, v in todo if v]
    if len(done):
        _ecrire(dst, done)
    t0 = time.time()
    if todo:
        with Pool(processus) as pool:
            for i, (d, res) in enumerate(pool.imap_unordered(un_projet_complet, todo), 1):
                done[d] = {**cib[d], "lus": res}
                _ecrire(dst, done)
                log.info("%d/%d %s · %d PDF · plans %d · scans %d · %.0f s", i, len(todo), d[:45], len(res),
                         sum(x.get("plans", 0) for x in res), sum(x.get("scans", 0) for x in res), time.time() - t0)
    return len(todo)


def lire_complet(dst: Path) -> dict:
    return json.loads(dst.read_text(encoding="utf-8")) if dst.exists() else {}


def cible(etat: str, v_pdf: str) -> bool:
    """Projets à lire en entier : sans maquette ni plans sûrs, ou plans partiels, douteux ou sans auteur."""
    return etat == "Minimum non atteint" or v_pdf in ("Oui (auteur non précisé)", "Partiel", "À vérifier")


# ---------------------------------------------------------------- verdicts
def pdf_projet(p):
    if not p or p["pdf"] == 0:
        return "Non", "aucun plan PDF"
    if p["candidats"] == 0:
        return "Non", f"{p['pdf']} PDF, aucun plan d'étage (coupes, façades, détails ou plans techniques)"
    lus = [x for x in p["lus"] if "erreur" not in x]
    # plan d'étage vectoriel : du texte, un repère de plan (niveau, échelle, aires) et un format de plan
    vect = [x for x in lus if x.get("mots", 0) > 50
            and (x.get("niveau_txt") or x.get("echelle") or x.get("aires_m2", 0) > 0)
            and (max(x.get("format_mm") or [0]) >= 410 or x.get("pages", 1) >= 3 or x.get("aires_m2", 0) > 0)]
    texte = [x for x in lus if x.get("mots", 0) > 50]
    scans = [x for x in lus if x.get("mots", 0) <= 30 and x.get("images", 0) >= 1]
    aires = any(x.get("aires_m2", 0) > 0 for x in vect)
    multi = any(x.get("pages", 1) >= 3 for x in vect)
    niveaux = [x for x in p["niveaux"] if not (x.startswith("étage ") and int(x[6:]) > 45)]   # numéros de plan
    detail = (f"{p['candidats']} plans d'étage repérés"
              + (f" ({', '.join(niveaux[:6])}{'…' if len(niveaux) > 6 else ''})" if niveaux else "")
              + f" ; échantillon : {len(vect)}/{len(lus)} vectoriels" + (", aires en m² lisibles" if aires else ""))
    if vect and (len(niveaux) >= 2 or multi or p["candidats"] >= 4):
        return ("Oui" if p["candidats_archi"] or any(x.get("archi_txt") for x in vect) else "Oui (auteur non précisé)"), detail
    if vect:
        return "Partiel", detail + " ; jeu incomplet"
    if texte:
        return "À vérifier", detail + " ; PDF lisibles mais pas clairement des plans d'étage"
    if scans:
        return "À vérifier", detail + " ; plans scannés (pas de texte)"
    return "À vérifier", detail + " ; échantillon illisible"


def pdf_approfondi(x, v_pdf, note_pdf):
    """Verdict des plans après la lecture complète (verif_pdf2.py), quand le projet en a eu une."""
    if not x:
        return v_pdf, note_pdf
    ok = [f for f in x["lus"] if "erreur" not in f]
    plans = [f for f in ok if f.get("plans")]
    pages = sum(f["plans"] for f in plans)
    scans = [f for f in ok if f.get("scans") and not f.get("plans")]
    archi = any(f.get("archi") for f in plans)
    if x["pdf"] == "Oui (auteur non précisé)" and x["etat"] == "Projet Plan":
        if archi:
            return "Oui", note_pdf + " ; architecte cité au cartouche des plans (lecture complète)"
        return v_pdf, note_pdf + " ; auteur toujours non précisé après lecture des cartouches"
    det = (f"lecture complète de {len(x['lus'])} PDF : {len(plans)} avec plans d'étage vectoriels ({pages} page{'s' if pages > 1 else ''})"
           + (f", {len(scans)} scan{'s' if len(scans) > 1 else ''} de plans" if scans else "") + (", architecte cité au cartouche" if archi else ""))
    if pages >= 3:
        return ("Oui" if archi else "Oui (auteur non précisé)"), det
    if pages >= 1:
        return "Partiel", det
    if len(scans) >= 3:
        return "Scans", det
    return "Non", det if x["lus"] else "aucun PDF de plan dans le dossier (lecture complète)"
