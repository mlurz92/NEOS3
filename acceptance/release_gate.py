"""Structural and digest checks only. Invoke-ClinicalRelease.ps1 enforces signatures."""
import argparse
import hashlib
import json
import re
import shutil
import stat
import sys
import zipfile
from dataclasses import dataclass
from pathlib import Path

from check import blockers, valid_commit

MAX_ZIP = 420_000_000
MAX_EXE = 300_000_000
SAFE_PART = re.compile(r"[A-Za-z0-9._+-]{1,140}")
RESERVED = {"AUX", "CON", "NUL", "PRN", *(f"COM{i}" for i in range(10)), *(f"LPT{i}" for i in range(10))}
FORBIDDEN_SUFFIX = {".db",".sqlite",".sqlite3",".sqlite-wal",".sqlite-shm",".dpapi",".aes",
                    ".neosbackup",".pfx",".p12",".key",".pem",".p7s",".csv",".xlsx",".dcm",".zip"}
REQUIRED = {"NEOS.exe", "NEOS.runtimeconfig.json", "e_sqlcipher.dll", "NEOS3-BUILD.json"}

@dataclass(frozen=True)
class Verified:
    files: dict[str, str]
    client_sha256: str
    portable: Path

def key_pairs(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"Doppelter JSON-Schlüssel: {key}")
        result[key] = value
    return result

def json_bytes(data):
    return json.loads(data.decode("utf-8-sig"), object_pairs_hook=key_pairs)

def normal_file(path):
    if path.is_symlink() or not path.is_file() or getattr(path.lstat(),"st_file_attributes",0) & 0x400:
        raise ValueError("Keine reguläre lokale Datei.")
    return path

def digest_stream(f):
    return hashlib.file_digest(f, "sha256").hexdigest()

def digest_file(path, maximum):
    if not 0 < normal_file(path).stat().st_size <= maximum:
        raise ValueError("Unzulässige Paketgröße.")
    with path.open("rb") as f:
        return digest_stream(f)

def read_small(path, maximum):
    with normal_file(path).open("rb") as f:
        data=f.read(maximum+1)
    if not 0 < len(data) <= maximum:
        raise ValueError("Unzulässige Nachweisgröße.")
    return data

def zip_manifest(path, commit, version, client_hash):
    with zipfile.ZipFile(path) as archive:
        entries=archive.infolist()
        if not 4 <= len(entries) <= 2000 or sum(x.file_size for x in entries) > MAX_ZIP:
            raise ValueError("Unzulässige Entpackgröße des Peer-Pakets.")
        files=set()
        seen=set()
        for item in entries:
            name=item.filename.rstrip("/")
            parts=name.split("/")
            key=name.casefold()
            kind=stat.S_IFMT(item.external_attr >> 16)
            if (not name or key in seen or "\\" in name or kind not in (0,stat.S_IFREG,stat.S_IFDIR)
                or item.flag_bits & 1 or any(not SAFE_PART.fullmatch(x) or x in (".","..") or x.endswith(".")
                    or x.split(".")[0].upper() in RESERVED for x in parts)):
                raise ValueError("Mehrdeutiger oder unsicherer Eintrag im Peer-Paket.")
            seen.add(key)
            if item.is_dir():
                continue
            leaf=parts[-1]
            if (Path(leaf).suffix.lower() in FORBIDDEN_SUFFIX or leaf.casefold() in
                {"activation.json","clinic-demo.json","server.exe","server.dll","peer-policy.json"}
                or re.match(r"(?i)^neos3?[-_. ]?(?:test)?server",leaf)
                or any(x.casefold() in {"server","testserver","testdaten","patienten","evidence","brand"} for x in parts[:-1])):
                raise ValueError("Daten, Schlüssel oder NEOS-Server sind im Release-Paket unzulässig.")
            files.add(name)
        folded={f.casefold() for f in files}
        for file in files:
            parts=file.split("/")
            if any("/".join(parts[:i]).casefold() in folded
                   for i in range(1,len(parts))):
                raise ValueError("Datei und Verzeichnis teilen sich denselben Pfad.")
        if not REQUIRED.issubset(files):
            raise ValueError("Geschützter Peer-Client, SQLCipher oder Build-Identität fehlt.")
        if archive.getinfo("NEOS3-BUILD.json").file_size > 8192:
            raise ValueError("Build-Identität ist zu groß.")
        if json_bytes(archive.read("NEOS3-BUILD.json")) != {
            "commit":commit, "version":version,"profile":"clinical-peer","runtime":"win-x64"
        }:
            raise ValueError("Portable Build-Identität passt nicht zum freigegebenen Produktivprofil.")
        with archive.open("NEOS.exe") as exe:
            if digest_stream(exe)!=client_hash:
                raise ValueError("NEOS.exe stimmt nicht mit der freigegebenen Prüfsumme überein.")

def verify_inputs(manifest_path,matrix_path,evidence_root,bundle,commit,version):
    if not valid_commit(commit) or not re.fullmatch(r"[1-9]\d{0,3}\.\d{1,4}\.\d{1,4}",version):
        raise ValueError("Commit oder finale Versionskennung ist ungültig.")
    manifest=json_bytes(read_small(manifest_path,65536))
    if not isinstance(manifest,dict) or set(manifest)!={"schema","scope","commit","version","profile","matrix_sha256","client_sha256","files"}:
        raise ValueError("Unbekanntes Release-Manifest.")
    if type(manifest["schema"]) is not int or manifest["schema"]!=1 or manifest["scope"]!="NEOS3-clinical-release" or manifest["profile"]!="clinical-peer":
        raise ValueError("Kein NEOS3-Produktivprofil.")
    if manifest["commit"]!=commit or manifest["version"]!=version:
        raise ValueError("Freigabe gehört zu einem anderen Commit oder einer anderen Version.")
    matrix=read_small(matrix_path,2_000_000)
    if hashlib.sha256(matrix).hexdigest()!=manifest["matrix_sha256"]:
        raise ValueError("Matrix-Hash stimmt nicht mit dem Release-Manifest überein.")
    missing=blockers(json_bytes(matrix),commit,evidence_root.resolve(strict=True))
    if missing:
        raise ValueError(f"{len(missing)} Freigaben/Nachweise offen oder ungültig: "+"; ".join(missing))
    client_hash=manifest["client_sha256"]
    if not isinstance(client_hash,str) or not re.fullmatch("[a-f0-9]{64}",client_hash):
        raise ValueError("Fehlender Hash der signierten NEOS.exe.")
    portable=f"NEOS3-Portable-{version}-win-x64.zip"
    setup=f"NEOS3-Setup-{version}-win-x64.exe"
    expected={portable,setup}
    if not isinstance(manifest["files"],dict) or set(manifest["files"])!=expected:
        raise ValueError("Das Manifest muss genau Portable-Paket und Installer enthalten.")
    if {p.name for p in bundle.iterdir()}!=expected:
        raise ValueError("Das Auslieferungsverzeichnis muss genau die beiden geprüften Pakete enthalten.")
    for name in sorted(expected):
        measured=digest_file(bundle/name,MAX_ZIP if name==portable else MAX_EXE)
        if measured != manifest["files"][name]:
            raise ValueError(f"Paket-Hash stimmt nicht: {name}")
    zip_manifest(bundle/portable,commit,version,client_hash)
    return Verified(manifest["files"],client_hash,bundle/portable)

if __name__=="__main__":
    args=argparse.ArgumentParser()
    args.add_argument("--manifest",type=Path,required=True)
    args.add_argument("--matrix",type=Path,required=True)
    args.add_argument("--evidence",type=Path,required=True)
    args.add_argument("--bundle",type=Path,required=True)
    args.add_argument("--commit",required=True)
    args.add_argument("--version",required=True)
    args.add_argument("--extract-client",type=Path,required=True)
    opt=args.parse_args()
    try:
        v=verify_inputs(opt.manifest,opt.matrix,opt.evidence,opt.bundle,opt.commit,opt.version)
        with zipfile.ZipFile(v.portable) as package, package.open("NEOS.exe") as source, opt.extract_client.open("xb") as target:
            shutil.copyfileobj(source,target)
        if digest_file(opt.extract_client,MAX_EXE)!=v.client_sha256:
            raise ValueError("Extrahierter Client stimmt nicht mit dem Release-Manifest überein.")
        print(json.dumps(v.files))
    except (OSError,ValueError,TypeError,zipfile.BadZipFile,RuntimeError) as e:
        print(f"Release verweigert: {e}",file=sys.stderr)
        sys.exit(3)
