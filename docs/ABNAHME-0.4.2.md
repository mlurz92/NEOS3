# NEOS3 0.4.2 · Abnahme und verbleibende Punkte

| Bereich | Prüfkriterium |
|---|---|
| Navigation | Windows-Smoke-Test rendert alle elf Module und prüft, dass drei schnelle Anforderungen nur die letzte Ansicht aufbauen. Erneute Auswahl desselben Moduls baut sie nicht neu auf. Während einer laufenden Speicherung bleibt das Modul stehen. |
| Animation | Nur ein tatsächlicher Modulwechsel animiert (kurze Verschiebung des Inhalts und Einblenden der Überschrift); kein Überblenden alter Datensätze. F5 und automatische Aktualisierung animieren nicht. „Animationseffekte aus“ oder hoher Kontrast deaktivieren den Übergang. Bildrate und optische Wirkung auf Klinik-PCs sind separat abzunehmen. |
| Installation | Native Windows-Prüfung startet den Client mit eingebettetem App-Icon und prüft die Benutzerinstallation zweimal sowie Desktop- und Startmenü-Verknüpfungen. Öffentliches Setup ist nicht kliniksigniert. |

## Weiterhin offen: fachliche und klinische Abnahme

1. **Fachlich:** Dienstplan-Sonderregeln, konfigurierbare Datenfelder, weitere Diagramme und Druckvorlagen sowie ein genehmigter pseudonymisierter Forschungsdatenexport. Priorität und Abnahmeszenarien mit den Verantwortlichen bestätigen.
2. **Technisch:** Tauglichkeit auf Klinik-PCs mit Standardkonto, Kliniknetz, DPI, reale Last, Wiederanlauf, Sicherungsautomatisierung und unabhängige Wiederherstellungsprobe, Schutz der laufenden Datenbank, Audit-Aufbewahrung, geprüfte Signierung und Update-Verteilung.
3. **Organisatorisch:** Klinik-IT und Datenschutz geben die Zielumgebung, Berechtigungen und Betriebsvorgaben frei. Erst nach fachlicher Anwenderabnahme und dokumentierter Freigabe mit echten Daten arbeiten.

Siehe [Pflichtenheft-Abgleich 0.4](PFLICHTENHEFT-ABGLEICH-0.4.md) und [Freigabeprüfung](FREIGABEPRUEFUNG.md). Bis dahin ausschließlich fiktive Daten.
