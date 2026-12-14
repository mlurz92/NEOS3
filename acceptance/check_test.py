import copy
import hashlib
import json
import tempfile
import unittest
from pathlib import Path

from check import blockers, validate

BASE=json.loads(Path(__file__).with_name("matrix.json").read_text(encoding="utf-8"))
COMMIT="a"*40

class Check(unittest.TestCase):
    def setUp(self):
        self.data=copy.deepcopy(BASE)
        self.tmp=tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root=Path(self.tmp.name).resolve()

    def test_existing_evidence_does_not_pass_release(self):
        self.assertEqual(len(blockers(self.data,COMMIT,self.root)),96)

    def test_missing_and_duplicate_identifiers_fail(self):
        self.data["peer_tests"][-1]=self.data["peer_tests"][0]
        with self.assertRaises(ValueError):
            validate(self.data)

    def test_false_pass_without_evidence_is_blocked(self):
        row=self.data["peer_tests"][0]
        row.update(status="passed",build_commit=COMMIT)
        self.assertTrue(any("Pflichtangaben" in message for message in blockers(self.data,COMMIT,self.root)))

    def test_verified_blob_is_bound_to_commit_and_hash(self):
        row=self.data["peer_tests"][0]
        report=self.root/"log.txt"
        report.write_bytes(b"synthetic fixture")
        row.update(status="passed",build_commit=COMMIT,test_id="TEST-SYNTHETIC",seed_id="SEED-A",
                   environment="isolated fixture", observed="test checker accepted fixture",
                   evidence="log.txt",sha256=hashlib.sha256(report.read_bytes()).hexdigest(),
                   executed_at="2026-12-14T12:00:00Z",retained_open_defects=[])
        self.assertTrue(all(not r.startswith("P01:") for r in blockers(self.data,COMMIT,self.root)))
        self.assertTrue(any("Build-Commit" in r for r in blockers(self.data,"b"*40,self.root)))
        report.write_bytes(b"changed")
        self.assertTrue(any("SHA-256" in r for r in blockers(self.data,COMMIT,self.root)))
        row["evidence"]="../log.txt"
        self.assertTrue(any("innerhalb" in r for r in blockers(self.data,COMMIT,self.root)))

if __name__=="__main__":
    unittest.main()
