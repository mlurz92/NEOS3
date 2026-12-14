# NEOS3 · Nativer Peer-Teilnachweis unter Windows

**Nur fiktive Daten, nur Loopback, kein Klinikbetrieb.** Der reguläre Windows-Client wurde nicht auf einen produktiven Peer-Speicher umgestellt. Die elf Module nutzen im Arbeitszweig weiterhin den bisherigen Testpfad. `--peer-demo` öffnet das native Testfenster für genau eine synthetische Aufgabe und zwei getrennte lokale Journale. Beim regulären Programmstart startet dieses Fenster nicht. Der Test greift nicht auf bestehende NEOS-Daten zu.

## Funktion und Prüfszenario

- Native Oberfläche zeigt Startabgleich, erreichten Eingangshorizont und Offline-/Teilstand als Text. Im isolierten Test muss der Offline-Hinweis vor dem ersten Speichern bestätigt werden. „Lokal gespeichert“ ist nicht „auf allen Peers repliziert“.
- Die Gegenstelle wird im gleichen Prozess an einem eigenen Loopback-Port geöffnet und nutzt ein eigenes Journal und Testzertifikat. Ein echter mTLS-Abgleich überträgt die Änderung. Keine externe Vermittlung, kein separater Testserver.
- Eine inzwischen eingetroffene Änderung wird angezeigt, ohne den bereits geöffneten Entwurf zu überschreiben. Ein Speicherversuch auf der alten Basis wird abgelehnt und der Entwurf bleibt sichtbar. Konkurrierende Varianten werden angezeigt und können in diesem Testfenster durch eine ausdrücklich ausgewählte Variantenentscheidung geschlossen werden. Die Entscheidung repliziert als neue Operation. Eine durchgängige Konfliktbearbeitung für die Fachmodule ist noch nicht integriert.
- Schließen blockiert neue Bedienaktionen, wartet auf laufende lokale Arbeiten und beendet beide Peer-Laufzeiten. Der native Smoke-Test versucht danach eine Verbindung zu beiden freigegebenen Ports und erwartet, dass beide geschlossen sind. Testdaten und Schlüssel sind absichtlich kurzlebig; stabile Geräteidentität und klinisches Backup sind nicht umgesetzt.
- In der regulären Navigation werden Hintergrund und Beschriftung der Modultasten beim Start gesetzt. Der WPF-Test prüft die Farben der tatsächlich instanziierten Tasten, im normalen Modus mit mindestens 4,5:1 als Orientierungswert für normalen Text. Die Windows-Hochkontrastpalette wird verwendet, wenn beim Rendern aktiv. Kein Ersatz für die vollständige DPI-/Themes-/Assistenzabnahme.

Der [Freigabecheck](../acceptance/matrix.json) behandelt dies als Teilnachweis. Ausführbarer Entwicklercheck: `scripts/Check-PeerWindows.ps1`. Das PowerShell-Skript dient nur der CI-Verifikation; es ist keine Laufzeitvoraussetzung. Der Workflow erstellt **kein GitHub-Release**.

Vor Gesamtfreigabe fehlen weiterhin gemeinsamer Peer-Datenzugriff aller Fachmodule, kompatible Migration, lokale vollständige Verschlüsselung, Rollen/Benutzerauthentifizierung, betriebliches Gerätemanagement sowie vollständige technische, klinische und datenschutzrechtliche Abnahme gemäß finalem Pflichtenheft.
