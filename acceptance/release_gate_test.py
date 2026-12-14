import copy
import hashlib
import json
import tempfile
import unittest
import zipfile
from pathlib import Path

from release_gate import verify_inputs

MATRIX = json.loads(Path(__file__).with_name("matrix.json").read_text(encoding="utf-8"))
SHA = "a" * 40
VERSION = "1.0.0"

def sha(blob):
    return hashlib.sha256(blob).hexdigest()

class ReleaseGateTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.bundle = self.root / "staging"
        self.bundle.mkdir()
        self.dataset = copy.deepcopy(MATRIX)
        self.setup = self.bundle / f"NEOS3-Setup-{VERSION}-win-x64.exe"
        self.setup.write_bytes(b"MZ synthetic, not signed")
        self.portable = self.bundle / f"NEOS3-Portable-{VERSION}-win-x64.zip"
        self.exe = b"MZ synthetic test executable"
        self.zip()
        self.matrix = self.root / "decision-matrix.json"
        report = b"fixture, not clinical evidence"
        (self.root / "test-proof.txt").write_bytes(report)
        for group in ("peer_tests", "sections", "signoffs"):
            for row in self.dataset[group]:
                row.update(status="passed", build_commit=SHA, test_id=row["id"], seed_id="FIXTURE",
                           environment="fixture", observed="fixture", evidence="test-proof.txt",
                           sha256=sha(report), executed_at="2026-12-14T12:00:00Z", retained_open_defects=[])
        self.save_manifest()

    def zip(self, additional=None):
        with zipfile.ZipFile(self.portable,"w") as archive:
            archive.writestr("NEOS.exe",self.exe)
            archive.writestr("NEOS.runtimeconfig.json",b"{}")
            archive.writestr("e_sqlcipher.dll",b"synthetic sqlcipher")
            archive.writestr("NEOS3-BUILD.json",json.dumps({
                "commit":SHA,"version":VERSION,"profile":"clinical-peer","runtime":"win-x64"}))
            if additional: archive.writestr(additional,b"bad")

    def save_manifest(self, profile="clinical-peer", commit=SHA):
        self.matrix.write_text(json.dumps(self.dataset),encoding="utf-8")
        self.manifest=self.root / "release-signed.json"
        self.manifest.write_text(json.dumps({
            "schema":1,"scope":"NEOS3-clinical-release","commit":commit,"version":VERSION,
            "profile":profile,"matrix_sha256":sha(self.matrix.read_bytes()),
            "client_sha256":sha(self.exe),"files":{
                self.portable.name:sha(self.portable.read_bytes()),self.setup.name:sha(self.setup.read_bytes())}
        }),encoding="utf-8")

    def verify(self):
        return verify_inputs(self.manifest,self.matrix,self.root,self.bundle,SHA,VERSION)

    def test_hash_and_structure_only_pass_fixture(self):
        # The Windows gate still must validate independent CMS and Authenticode signatures.
        self.assertEqual(self.verify().client_sha256,sha(self.exe))

    def test_test_profile_cannot_be_promoted(self):
        self.save_manifest(profile="synthetic-protected-test")
        with self.assertRaisesRegex(ValueError,"Produktivprofil"):
            self.verify()

    def test_manifest_incorrect_commit_fails(self):
        self.save_manifest(commit="b"*40)
        with self.assertRaisesRegex(ValueError,"Commit"):
            self.verify()

    def test_changed_binary_fails(self):
        self.setup.write_bytes(b"MZ something else")
        with self.assertRaisesRegex(ValueError,"Paket-Hash"):
            self.verify()

    def test_matrix_requires_validation_even_with_matching_digest(self):
        self.dataset["peer_tests"][0]["status"]="component_only"
        self.dataset["peer_tests"][0]["note"]="nur fixture"
        self.save_manifest()
        with self.assertRaisesRegex(ValueError,"P01: component_only"):
            self.verify()

    def test_server_secret_or_ambiguous_path_are_rejected(self):
        for name in ("Server.exe","runtimes/token.dpapi","NEOS3-Server.dll","other.pfx","../outside","neos.exe"):
            with self.subTest(name=name):
                self.zip(name)
                self.save_manifest()
                with self.assertRaises(ValueError):
                    self.verify()

    def test_matrix_cannot_be_replaced_after_binding(self):
        self.matrix.write_bytes(b"{}")
        with self.assertRaisesRegex(ValueError,"Matrix-Hash"):
            self.verify()

    def test_append_non_release_files_to_bundle_fails(self):
        (self.bundle/"unreviewed-note.txt").write_bytes(b"not approved")
        with self.assertRaisesRegex(ValueError,"genau"):
            self.verify()

if __name__=="__main__":
    unittest.main()
