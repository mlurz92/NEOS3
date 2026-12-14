# NEOS3 · Machbarkeitstest für echten Peer-Betrieb

Dieses Projekt ersetzt den NEOS-Server **noch nicht**. Es ist weder mit dem Windows-Client verbunden noch Bestandteil eines Release. Es akzeptiert keine vorhandene Datenbank und schreibt nur synthetische Aufgaben. Raft-Kommunikation des Versuchs ist ausschließlich an Loopback gebunden und **nicht** für ein LAN oder echte Daten freigegeben.

## Reproduzieren

```sh
dotnet build PeerProof -c Release -p:RestoreLockedMode=true
python PeerProof/check.py dotnet PeerProof/bin/Release/net10.0/PeerProof.dll
```

Der Test startet drei gleichberechtigte Prozesse mit separaten Datenverzeichnissen, statischer Mitgliederliste und persistenter Raft-Historie. Nur ein gewählter Knoten darf Schreibvorgänge vorschlagen; die Rückmeldung erfolgt nach Raft-Commit. Zwei von drei Knoten bilden die nötige Mehrheit. Unbestätigte Änderungen werden nicht als gespeichert angezeigt. Das Testprogramm repliziert ein kleines konsistentes SQLite-Abbild aus der vorhandenen NEOS-Domänenlogik, begrenzt auf 2 MiB. Es vergleicht den Inhalt und die Integrität der Datenbanken auf allen Knoten. Vollabbilder pro Schreibvorgang sind nur das Testverfahren, kein vorgesehenes Produktionsprotokoll.

## Zielvertrag für die vollständige Ablösung

- **Kein separater NEOS-Server, kein Cloud-Dienst, keine gemeinsam geöffnete SQLite-Datei.** Jeder angemeldete, freigegebene Windows-Client startet einen gleichberechtigten Knoten. Der temporär gewählte führende Knoten ist austauschbar, kein dauerhaft festgelegter Rechner.
- Stimmrecht über verwaltete Gerätezertifikate, Ende-zu-Ende-Knotenauthentisierung, Freigabeliste mit Geräte-ID/Endpunkt und Fingerabdruck. Jedes Mitglied muss im selben Verbund autorisiert sein. Adressen allein genügen nicht. Änderung der stimmberechtigten Liste in einem bestätigten Mitgliedschaftsvorgang; keine getrennte manuelle Neueinrichtung von Teilgruppen desselben Verbunds. Portfreigaben und Peer-Erreichbarkeit im Kliniknetz sind Voraussetzungen, nicht durch Benutzerrechte zu umgehen.
- Vollständige lokale Kopien auf verwalteten Geräten, verschlüsselt inklusive WAL, Replikationslog, temporärer Daten und Schlüsselverwaltung. Fachrollen über die fachliche API durchsetzen. Der Benutzer darf die vollständige Kopie nicht außerhalb seiner Rolle lesen können; dafür ist eine durch Klinik-IT bereitgestellte Vertrauens- und Rechtegrenze zwischen Benutzer und Knotenprozess nötig.
- Reihenfolge, Revision, Audit und Deduplizierung gemeinsam festschreiben. Der Client muss bestätigte, unbestätigte und konfligierende Änderungen unterscheiden. Für die dauerhafte produktive Verarbeitung nur deterministische fachliche Änderungen mit stabiler Vorgangs-ID replizieren; Vollabbilder nur zum Join/Restore, mit Versions- und Integritätsprüfung. Keine unkontrollierte Datenbankdatei-Synchronisation.
- Ein Client zeigt nach Start den lokalen Stand als „nicht synchronisiert“, bis die bestätigten Änderungen angewandt sind. Bei fehlender Mehrheit kein bestätigtes Schreiben; nur ausdrücklich als veraltet gekennzeichnete Anzeige nach Klinikvorgabe. Drei Mitglieder tolerieren einen Ausfall, fünf zwei. Keine Zusage gegen Verlust aller Sicherungen oder aller tragenden Datenträger.
- Abnahme vor Merge und Release: native WPF-Einbindung aller Module, bidirektionale Kommunikation unter Windows mit Standardkonten, Zertifikatsprüfung und Rollen, Wiederanlauf nach harter Unterbrechung, Mehrheitsverlust, Versions- und Datenmigration, Snapshot bei spätem Beitritt, Konflikte, belastbare Datenmengen, unabhängige verschlüsselte Sicherungs- und Rücksicherungsprobe. Klinik-IT und Datenschutz müssen die Verteilung vollständiger Kopien ausdrücklich freigeben. Erst danach die alte Serverdistribution aus dem Release entfernen.

Grundlagen: [DotNext/Raft](https://dotnet.github.io/dotNext/features/cluster/raft.html) und [Raft-Paper](https://raft.github.io/raft.pdf).
