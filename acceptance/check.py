"""§44/46 evidence preflight. It cannot grant clinical approval or sign a release."""
import hashlib
import json
import re
import sys
from datetime import datetime
from pathlib import Path

PEER = {f"P{i:02}" for i in range(1, 47)}
CHAPTER = {f"S{i:02}" for i in range(1, 47)}
SIGNOFFS = {"clinical", "clinic_it", "data_protection", "signed_distribution"}
STATES = {"not_run", "component_only", "failed", "passed"}
FIELDS = ("expected", "test_id", "seed_id", "environment", "observed", "evidence", "sha256", "executed_at")

def unique_rows(rows, field, expected):
    if not isinstance(rows, list) or not all(isinstance(row, dict) for row in rows):
        raise ValueError(f"{field}: Tabelle fehlt")
    found = [row.get(field) for row in rows]
    if len(found) != len(expected) or set(found) != expected:
        raise ValueError(f"{field}: ID fehlt, ist doppelt oder unbekannt")

def nonempty(value):
    return isinstance(value, str) and bool(value.strip())

def valid_commit(commit):
    return isinstance(commit, str) and re.fullmatch(r"[a-f0-9]{40}", commit) is not None

def validate(data):
    if not isinstance(data, dict) or data.get("schema") != 1 or data.get("scope") != "NEOS3-Peer-1.0":
        raise ValueError("Unbekannte Abnahmematrix")
    unique_rows(data.get("peer_tests"), "id", PEER)
    unique_rows(data.get("sections"), "id", CHAPTER)
    unique_rows(data.get("signoffs"), "id", SIGNOFFS)
    for row in data["peer_tests"] + data["sections"] + data["signoffs"]:
        if row.get("status") not in STATES:
            raise ValueError(f'{row["id"]}: unbekannter Status')
        if not nonempty(row.get("expected")):
            raise ValueError(f'{row["id"]}: Beschreibung fehlt')
        if row["status"] in {"component_only","failed"} and not nonempty(row.get("note")):
            raise ValueError(f'{row["id"]}: Einschränkung fehlt')

def safe_evidence(root, rel):
    if not nonempty(rel):
        raise ValueError("Ungültiger Belegpfad")
    candidate = (root / rel).resolve()
    if not candidate.is_relative_to(root) or not candidate.is_file():
        raise ValueError("Beleg muss als lokale Datei innerhalb des Nachweisverzeichnisses existieren")
    with candidate.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()

def blockers(data, commit, evidence_root):
    validate(data)
    if not valid_commit(commit):
        raise ValueError("Build-Commit muss genau 40 Hex-Zeichen enthalten")
    results = []
    for row in data["peer_tests"] + data["sections"] + data["signoffs"]:
        rid = row["id"]
        if row["status"] != "passed":
            results.append(f'{rid}: {row["status"]}')
            continue
        try:
            if row.get("build_commit") != commit:
                raise ValueError("Nachweis gehört nicht zum vorgegebenen Build-Commit")
            if not all(nonempty(row.get(f)) for f in FIELDS):
                raise ValueError("Pflichtangaben für Abnahme fehlen")
            date = datetime.fromisoformat(row["executed_at"].replace("Z","+00:00"))
            if date.tzinfo is None:
                raise ValueError("Zeitangabe ohne Zeitzone")
            if row.get("retained_open_defects") != []:
                raise ValueError("Offene Fehler müssen geklärt sein")
            if not re.fullmatch(r"[a-f0-9]{64}",row["sha256"]) or safe_evidence(evidence_root,row["evidence"]) != row["sha256"]:
                raise ValueError("SHA-256 des Belegs stimmt nicht überein")
        except (ValueError,OSError) as exc:
            results.append(f"{rid}: {exc}")
    return results

if __name__ == "__main__":
    try:
        mode, matrix, *args = sys.argv[1:]
        data = json.loads(Path(matrix).read_text(encoding="utf-8"))
        if mode == "validate" and not args:
            validate(data)
            print("Schema vollständig; keine Aussage über bestandene Abnahmepunkte.")
        elif mode == "release-preflight" and len(args)==2:
            failures=blockers(data,args[0],Path(args[1]).resolve())
            for failure in failures: print(failure,file=sys.stderr)
            if failures:
                print(f"{len(failures)} offene oder ungültige Nachweise; kein Release.",file=sys.stderr)
                sys.exit(3)
            print("Belegstruktur geprüft. Signatur und schriftliche Freigaben separat verifizieren.")
        else:
            raise ValueError("validate <matrix> oder release-preflight <matrix> <commit> <belegordner>")
    except (OSError,ValueError,TypeError) as exc:
        print(exc,file=sys.stderr)
        sys.exit(2)
