"""Roadmap d'intégration (sia_check.roadmap) : un faux serveur, la commande complète, les règles d'état."""

import json
from pathlib import Path

import openpyxl
import pytest

from sia_check.roadmap import classement, listage, pipeline, reglages, sources


def _ifc(path: Path, pieces: int, murs: int = 25, portes: int = 12, app: str = "ArchiCAD 27") -> None:
    lignes = ["ISO-10303-21;", "HEADER;", f"FILE_NAME('m.ifc','2024',(''),(''),'','{app}','');",
              "FILE_SCHEMA(('IFC2X3'));", "ENDSEC;", "DATA;", "#1= IFCBUILDINGSTOREY('g',$,'Rez',$,$,$,$,$,.ELEMENT.,0.);"]
    k = 2
    for typ, n in (("IFCSPACE", pieces), ("IFCWALL", murs), ("IFCDOOR", portes)):
        for i in range(n):
            nom = f"'P{i}','Chambre'" if typ == "IFCSPACE" else f"'{typ}{i}',$"
            lignes.append(f"#{k}= {typ}('g{k}',$,{nom},$,$,$,$,.ELEMENT.,.INTERNAL.,$);")
            k += 1
    lignes += ["ENDSEC;", "END-ISO-10303-21;"]
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lignes) + "\n", encoding="latin-1")


@pytest.fixture
def serveur(tmp_path):
    """Faux serveur : 2 racines (dont un sous-dossier d'archives), un dossier exclu, un projet isolé."""
    S = tmp_path / "srv"
    _ifc(S / "B5" / "2020_VD_Lausanne_Alpha" / "4 Plans" / "Alpha_ARC.ifc", pieces=12)
    wdz = S / "B5" / "2021_GE_Genève_Beta" / "7. Calculation" / "EK" / "Archive Affaire 21-004 Beta.wdz"
    wdz.parent.mkdir(parents=True)
    wdz.write_bytes(b"\0" * 3_200_000)
    (S / "B5" / "2021_GE_Genève_Beta" / "7. Calculation" / "EK" / "Archive Bible prix.wdz").write_bytes(b"\0" * 5_000_000)
    _ifc(S / "B5" / "2019_FR_Bulle_Gamma" / "ARC" / "Gamma_ARC.ifc", pieces=0)        # sans pièces
    (S / "B5" / "2018_VS_Sion_Zeta").mkdir(parents=True)                               # rien
    (S / "B5" / "2011 - 2019" / "2012 VD - Nyon - Delta").mkdir(parents=True)
    (S / "B5" / "2011 - 2019" / "2012 VD - Nyon - Delta" / "note.txt").write_text("x")
    (S / "B9" / "DEV" / "Perdu" / "2015_VD_Perdu_X").mkdir(parents=True)
    rvt = S / "B9" / "DEV" / "2022_NE_Neuchâtel_Eta" / "Archi" / "Eta_ARC.rvt"
    rvt.parent.mkdir(parents=True)
    rvt.write_bytes(b"\0" * 1000)
    (S / "B9" / "DEV" / "2022_NE_Neuchâtel_Eta" / "PIC").mkdir()
    (S / "B9" / "DEV" / "2022_NE_Neuchâtel_Eta" / "PIC" / "PIC_chantier.rvt").write_bytes(b"\0" * 1000)
    _ifc(S / "B3" / "2025_VD_Renens_Epsilon" / "ARC" / "Epsilon_ARC.ifc", pieces=15)
    R = tmp_path / "Roadmap"
    R.mkdir()
    reg = {
        "serveur": {"lecteur": str(S), "partage": str(S)},
        "racines": [{"origine": "Offres A", "dossiers": ["B5", "B5\\2011 - 2019"]},
                    {"origine": "B9 - DEV", "dossiers": ["B9\\DEV"], "exclure": ["Perdu"]}],
        "projets_isoles": [{"origine": "Offres C", "chemin": "B3\\2025_VD_Renens_Epsilon"}],
        "travail": "travail",
        "decisions": {
            "treegram": [{"dossier": "2012 VD - Nyon - Delta", "nom": "Delta", "sur": True, "preuve": "référence"}],
            "treegram_sans_dossier": [{"nom": "Introuvable", "remarque": "nom à préciser"}],
            "codes": [{"dossier": "2018_VS_Sion_Zeta", "code": "", "preuve": "code d'un autre projet"}],
        },
    }
    f = R / "roadmap.json"
    f.write_text(json.dumps(reg, ensure_ascii=False), encoding="utf-8")
    return f


def _tableau(path: Path) -> dict:
    ws = openpyxl.load_workbook(path)["Projets"]
    return {r[0].value: [c.value for c in r] for r in ws.iter_rows(min_row=5)}


def test_commande_complete(serveur):
    cfg = reglages.charger(serveur)
    assert [o for o, _ in listage.projets(cfg)].count("Offres A") == 5   # « 2011 - 2019 » n'est pas un projet
    dst = pipeline.executer(cfg, lire_fo=False)
    assert dst == cfg.tableau and cfg.rapport.exists()
    T = _tableau(dst)
    etat = {k.split(" (")[0]: v[2] for k, v in T.items()}
    assert etat["Lausanne · Alpha"] == "Projet BIM OK"
    assert etat["Genève · Beta"] == "Projet BIM OK (IFC ATTIC à exporter)"          # archive « Bible » écartée
    assert etat["Bulle · Gamma"] == "Projet BIM OK (à compléter par les plans)"
    assert etat["Sion · Zeta"] == "Minimum non atteint"
    assert "Pas de code affaire : code d'un autre projet" in T["Sion · Zeta (VS, 2018)"][6]     # code rejeté par décision
    assert etat["Nyon · Delta"] == "Projet Treegram"
    assert etat["Renens · Epsilon"] == "Projet BIM OK"                               # projet isolé
    assert etat["Introuvable"] == "Projet Treegram"
    assert not any("Perdu" in k for k in T)
    eta = next(v for k, v in T.items() if k.startswith("Neuchâtel · Eta"))
    assert "Eta_ARC.rvt" in eta[6] and "PIC_chantier" not in eta[6]                   # maquette native d'architecte
    assert T["Renens · Epsilon (VD, 2025)"][1] == "Offres C"


def test_inventaire_pour_l_app(serveur):
    """inventaire.json, à côté du tableau : clés stables, IFC retenu, affaire EK, lancé par sia-check --roadmap."""
    from sia_check import cli
    assert cli.main(["--roadmap", "--reglages", str(serveur), "--sans-fo"]) == 0
    cfg = reglages.charger(serveur)
    inv = json.loads(cfg.inventaire.read_text(encoding="utf-8"))
    P = {p["cle"]: p for p in inv["projets"]}
    assert len(P) == len(inv["projets"]) == 8
    assert sum(inv["compteurs"].values()) == 8
    alpha = P["2020-vd-lausanne-alpha"]
    assert alpha["categorie"] == "Projet BIM OK" and alpha["ifc_retenu"]["exploitable"]
    assert alpha["ifc_retenu"]["chemin"].endswith("4 Plans\\Alpha_ARC.ifc") and Path(alpha["ifc_retenu"]["chemin"]).exists()
    beta = P["2021-ge-geneve-beta"]
    assert beta["easykutch"]["chemin"].endswith("Archive Affaire 21-004 Beta.wdz") and beta["ifc_retenu"] is None
    assert P["2018-vs-sion-zeta"]["code"] == ""                                       # code écarté par décision
    assert P["treegram-introuvable"]["chemin"] == "" and P["treegram-introuvable"]["categorie"] == "Projet Treegram"
    assert P["2025-vd-renens-epsilon"]["origine"] == "Offres C"


def test_notes_gardees_et_sans_serveur(serveur):
    cfg = reglages.charger(serveur)
    dst = pipeline.executer(cfg, lire_fo=False)
    wb = openpyxl.load_workbook(dst)
    ws = wb["Projets"]
    k = [c.value for c in ws[4]].index(classement.NOTES) + 1
    for r in range(5, ws.max_row + 1):
        if str(ws.cell(r, 1).value).startswith(("Sion · Zeta", "Introuvable")):
            ws.cell(r, k).value = "à revoir avec l'architecte"
    wb.save(dst)
    dst = pipeline.executer(cfg, serveur=False, lire_fo=False)
    T = _tableau(dst)
    notes = {n.split(" (")[0]: v[7] for n, v in T.items() if v[7]}
    assert notes == {"Sion · Zeta": "à revoir avec l'architecte", "Introuvable": "à revoir avec l'architecte"}


def test_ordre_des_etats():
    ek = {"mo_max": 4.0}
    assert classement.etat_projet(("T", True, ""), "Oui (IFC ATTIC)", None, "Non")[0] == "Projet Treegram (IFC ATTIC)"
    assert classement.etat_projet(None, "Oui", ek, "Non")[0] == "Projet BIM OK"                 # IFC exploitable d'abord
    assert classement.etat_projet(None, "Sans pièces", ek, "Oui")[0] == "Projet BIM OK (IFC ATTIC à exporter)"
    assert classement.etat_projet(None, "Sans pièces", None, "Oui")[0] == "Projet BIM OK (à compléter par les plans)"
    assert classement.etat_projet(None, "Non", {"mo_max": 1.2}, "Oui")[0] == "Projet Plan"      # archive légère
    assert classement.etat_projet(None, "Non", None, "Partiel")[0] == "Minimum non atteint"


def test_natifs_hors_pic_et_sauvegardes():
    P = [{"dossier": "d", "fichiers": [["Archi\\A_ARC.rvt", 5e7, 0], ["Archi\\A_ARC.0003.rvt", 5e7, 0],
                                       ["7. Calculation\\PIC\\PIC.rvt", 9e7, 0], ["STR\\Structure.rvt", 9e7, 0],
                                       ["PIC\\maquette.ifc.RVT", 9e7, 0], ["Relevés\\existant.pla", 9e7, 0]]}]
    assert sources.natifs_archi(P) == {"d": [("Revit", 50.0, "Archi\\A_ARC.rvt")]}


def test_identite_pour_la_fiche():
    """Carte d'identité repérée au scan (fiche d'ouverture, liste HRS sûre) : préremplit la fiche du projet créé."""
    a = classement.adresse
    assert a("Parcelles n°101, 102, DP 9, Chemin des Essais, 1000 Lausanne") == "Chemin des Essais, 1000 Lausanne"
    assert a("Avenue de Morges 26, 1004 Lausanne") == "Avenue de Morges 26, 1004 Lausanne"
    assert a("Bahnhofstrasse 10, 8001 Zürich") == "Bahnhofstrasse 10, 8001 Zürich"
    assert a("328 - Avenue des Essais 9, 1200 Genève") == "Avenue des Essais 9, 1200 Genève"
    assert a("Chemin de la Prairie 5-7 à, 1180 Rolle") == "Chemin de la Prairie 5-7, 1180 Rolle"
    assert a("Parcelle 123, 1200 Genève") == ""                          # pas de rue : rien
    r = {"_fo": {"nom": "Tour Alpha©", "lieu": "Lausanne / VD", "situation": "Chemin des Essais, 1000 Lausanne",
                 "type_batiment": "Mixte", "type_projet": "Construction", "terrain": "4'250 m2", "mo": "Alpha SA"},
         "_ligne_hrs": {"nom": "Tour Alpha", "lieu": "Lausanne", "canton": "VD", "terrain": "-", "logements": "221",
                        "affectation": "Logement, Commerce"}}
    i = classement.identite(r)
    assert i == {"nom": "Tour Alpha", "commune": "Lausanne", "canton": "VD", "adresse": "Chemin des Essais, 1000 Lausanne",
                 "terrain": "4250", "type_batiment": "Mixte", "type_projet": "Construction",
                 "affectation": "Logement, Commerce", "logements": "221", "maitre_ouvrage": "Alpha SA",
                 "sources": "fiche d'ouverture, liste HRS"}
    assert classement.identite({"_fo": {"lieu": "Bulle (FR)"}, "_ligne_hrs": None}) == {
        "commune": "Bulle", "sources": "fiche d'ouverture"}
    assert classement.identite({}) == {}
