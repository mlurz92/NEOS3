# NEOS3 · Prüfpfad für den klinischen Release

Der klinische Auslieferungsweg ist getrennt von GitHubs geschützter **Test-CI** und dem historischen Pakettest. Der historische Workflow baut nur noch auf ausdrücklichen Aufruf und hat keine Veröffentlichungsrechte. Der geschützte Kandidat bleibt mit fiktiven Daten gekennzeichnet, bis die Produktivanforderungen und Nachweise abgeschlossen sind. **Diese Werkzeuge geben keine klinische Freigabe und signieren keine Binärdatei.**

## Verbindlicher Eingabesatz

- Exakter Commit auf dem freigegebenen `main` und zugehörige finale Versionskennung in `release/version.txt`. Ein neuer Merge-Commit hat eine andere ID. Dafür sind neue, genau gebundene Nachweise nötig; ein verifizierter Fast-Forward ändert die Commit-ID nicht.
- Zwei vorab geprüfte und von der freigegebenen Stelle signierte Windows-Artefakte im privaten Release-Eingangsordner: `NEOS3-Portable-<Version>-win-x64.zip` und `NEOS3-Setup-<Version>-win-x64.exe`. Die Portable-EXE und der Installer sind Windows-Authenticode-signiert, mit vertrauenswürdigem Zeitstempel. Das ZIP enthält eine `NEOS3-BUILD.json` mit `commit`, `version`, `profile: clinical-peer` und `runtime: win-x64`. Es enthält keinen Server, keine klinischen Dateien oder Testdaten, keine privaten Schlüssel und keine Nachweise. Der signierte Installer muss genau dieses ZIP einbetten.
- Außerhalb des Repositories: `decision-matrix.json` und die redigierten, dem Commit zugeordneten lokalen Nachweise. Der Prüfer übernimmt keinen Nachweis oder internen Freigabeinhalt in den öffentlichen Release.
- `release-signed.json`: `schema: 1`, `scope: NEOS3-clinical-release`, `commit`, `version`, `profile: clinical-peer`, `matrix_sha256`, `client_sha256` und `files` (genau die beiden Dateinamen mit je einem SHA-256). Alle Hashes als kleingeschriebene 64-stellige Hexwerte.
- Vier unabhängige abgetrennte CMS-Signaturen der **identischen Manifestbytes**, von den für Klinik, Klinik-IT, Datenschutz und Distribution zuständigen Instanzen: `clinical.p7s`, `clinic_it.p7s`, `data_protection.p7s`, `signed_distribution.p7s`.
- Vertrauenswürdig unabhängig bereitgestellte JSON-Datei mit den fünf **öffentlichen** SHA-256-Fingerabdrücken der Zertifikate: `clinical`, `clinic_it`, `data_protection`, `signed_distribution`, `code_signing`. Die Windows-Vertrauenskette muss gültig sein. Keine privaten Schlüssel, Gesundheitsdaten oder internen Abnahmeunterlagen in GitHub hochladen.

## Reihenfolge

1. Klinik- und Sicherheitsprüfungen im vorgesehenen Testumfeld durchführen; Belege für genau den auszuliefernden Commit und die signierten Binärdateien in der Matrix erfassen. Testläufe, fehlende Nachweise und abweichende Hashes zählen nicht als bestanden.
2. Unter Windows auf einem verwalteten Rechner aus dem unveränderten Checkout zunächst **ohne** `-Publish` prüfen:
   `./scripts/Invoke-ClinicalRelease.ps1 -ExpectedSha <sha> -Version <version> -EvidenceRoot <privater Nachweisordner> -BundleRoot <Paketordner> -ApproverPins <verwaltete Pin-Datei>`.
3. Erst nach bestandener Prüfung sauberen, signierten und auf GitHub verifizierten annotierten Tag `v<version>` für den konkreten Main-Commit durch die zuständige Stelle bereitstellen. Auf ausdrücklichen Auftrag denselben Befehl mit `-Publish` ausführen. Er erstellt zuerst einen Entwurf im ausdrücklich festgelegten Repository, kontrolliert auf GitHub erneut den SHA-256 jedes Assets und veröffentlicht erst nach erneuter Prüfung von Tag und Main-Commit. Ein Fehler während des Uploads lässt den Entwurf unveröffentlicht. Keine bestehende Veröffentlichung wird überschrieben.
4. Signaturen, Freigaben und Nachweise bleiben beim Betreiber, nicht als öffentliche Release-Assets. Der öffentliche Release enthält nur die zwei signierten Programm-Pakete und deren Prüfsummenliste.

Die Tests mit fiktiven Dateien belegen ablehnendes Verhalten bei abweichenden Bytes, falschem Commit, Testprofil, unsicherem Archivinhalt oder offenen Nachweisen. Sie ersetzen weder einen positiven Klinik-Nachweis noch eine echte Authenticode-Signierung.
