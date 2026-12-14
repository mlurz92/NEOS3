# NEOS3 – Abschlussstand der 0.4.1-Testrunde

**Keine Echt- oder Patientendaten. Keine Klinikfreigabe.**

| Bereich | Ergänzung | Noch offen |
|---|---|---|
| Tabellen und Kalender | Rechteckige Einfügeblöcke sind atomar; Rollen und Revisionen werden auch im LAN geprüft. Rücknahme des letzten bestätigten Blocks innerhalb der Ansicht. Terminverschieben per Alt+Ziehen für Kalenderdatum und Übersichtsbereich; Bestätigung vor Speicherung. | Beliebiger Undo-Verlauf, Masseneingabe neuer Fälle in Einfügeblöcken und erweiterter Anwenderabnahmetest für alle Maus-/Tastaturpfade. |
| Betrieb und Upgrade | Optionales Setup für das Benutzerkonto mit Integritätsprüfung, getrenntem Datenverzeichnis und nebeneinander liegenden Versionen sowie Desktop- und Startmenü-Verknüpfungen. Portable ZIP bleibt. | Keine Suche nach beliebigen alten portablen Ordnern; notwendige Bestandssicherung/Migration abgestimmt vornehmen. Keine automatisierte Löschung alter Versionen; kein automatischer Schema-Downgrade. Kliniksignierung und freigegebener Updateprozess fehlen. |
| Freigabe und Qualität | Release-Archiv enthält getrennte Softwarekomponenten und Prüfsummen; Windows-Smoke-Test ist eine Voraussetzung der öffentlichen Release-Automation. | Klinik-PCs, Kliniknetz, DPI, reale Last, Wiederanlauf nach Netz- oder Storage-Ausfall und Workflows mit unabhängigen Testpersonen abnehmen. |
| Verbleibende Fachpunkte | Stand 0.3.0 bleibt erhalten: strukturierte Interventions- und Device-Daten, Kalender, Wochenplan, Abfragen und auf Jahresaggregate begrenzte Exporte. | Dienstplan-Sonderregeln, individuell erweiterbare Datenfelder, weitergehende Diagramm-/Druckfunktionen und genehmigte pseudonymisierte Forschungsdatenexporte, vollständiger Pflichtenheft-Nachweis. |

Die technische und organisatorische [Freigabeprüfung](FREIGABEPRUEFUNG.md) bleibt maßgeblich. Eine Veröffentlichung als GitHub-Vorabrelease ist **keine** Produktions- oder Datenschutzfreigabe.
