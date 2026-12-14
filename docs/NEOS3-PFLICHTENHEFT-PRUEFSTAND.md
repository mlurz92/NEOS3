# NEOS3 · Abgleich des Entwicklungsauftrags

Basis: schriftlicher **NEOS-Entwicklungsauftrag, Kapitel 1–32**, abgeglichen mit NEOS3 0.4.2 (Merge `bbd30b0`) und der späteren Korrektur: **Peer-Verbund ersetzt den zentralen NEOS-Server vollständig**. „Teilweise“ bedeutet, dass es eine vorhandene Funktion gibt, aber kein vollständiger Nachweis für das entsprechende Kapitel. Das ist eine Lückenliste, keine Abnahme.

| Kapitel | Nachgewiesener Stand / konkrete Lücke |
|---|---|
| 1 Projektziel | Teilweise. Native Organisation mit elf Modulen; kein abgeschlossener Ersatz aller Altprozesse. |
| 2 Technik inkl. 2.1 | Portable x64-EXE und optionales Benutzer-Setup vorhanden, kein Startskript oder zusätzlicher Runtime-Installationsschritt. GitHub-Windows-Prüfung vorhanden; reale Windows-10/11-Klinikumgebungen, Richtlinien und DPI noch nicht vollständig abgenommen. |
| 3 Gestaltung | Teilweise. Logo/Gehirngrafiken privat als Paket-Input, öffentlich nur Original-Favicon und Textmarke. Keine vollständige visuelle Abnahme gegen alle Vorlagen; Wochenplan- und Auswertungsreferenzen nicht vollständig umgesetzt. |
| 4 Oberfläche | Elf Module in richtiger Reihenfolge, Markierung und Planungsfilter vorhanden. Benutzer/Profil im freigegebenen Zielbetrieb, alle Layout-/DPI-Konfigurationen und Tastaturpfade gesondert nachweisen. |
| 5 Übersicht | Konfigurierbare Arbeitsbereiche, Tagesansicht, Aufklärungen und organisatorische Konfliktanzeige vorhanden. Reihenfolge/initiale reale Ausstattung und Live-Anzeige unter Peer-Ausfall abnehmen. |
| 6 Tagesplanung | Datumsnavigation, Bearbeitung, Auswahl und Filter teilweise vorhanden. Alle Kopier-, Aufklärungs-, Überschneidungs- und Eingabepfade abnehmen. |
| 7 Tabellen | F2, Inline-Entwürfe, begrenztes Block-Einfügen in bestehende Zeilen und einmaliger bestätigter Block-Undo. Voller Excel-artiger Bedienumfang, Copy/Paste und Undo unter Parallelbetrieb fehlen. |
| 8 Planungsspalten | Zeit, Dauer, Bereich, Fall, Personal, Art und Status vorhanden. Anzeige sämtlicher spezifizierter Spalten/Beziehungen inkl. Aufklärungsstatus, Filterung und benutzerdefinierter Ansichten durchgängig prüfen. |
| 9 Status-/Stationsfarben | Statusfarben vorhanden, Stationsfarben und konsistente Farblegende in allen Ansichten nicht vollständig abgenommen. |
| 10 Monatskalender | Monatsansicht, Navigation, lokale Feiertage, Tageswahl, Alt-Ziehen. Alle Terminaktionen, Ansichtswechsel und Kalenderexporte nicht voll abgenommen. |
| 11 Interventionen | Strukturierte Interventionen, Typen, Beteiligungsrollen und Detailtabellen vorhanden. Dynamische typspezifische Felder und umfassende Abnahme fehlen. |
| 12 Device/Material | Mehrfachzuordnung und historische Produktinformationen vorhanden. Vollständige Feld-/Kategorienprüfung, alle Gerätekombinationen und optionale Erweiterungen offen. |
| 13 Patienten | Patienten- und Fallverwaltung vorhanden. Gesamtabnahme von Such-, Verlaufs- und Rechtsprozessen fehlt. |
| 14 Aufklärungen | Modul und Fall-/Terminbezug vorhanden. Alle Tabellenfelder, Filter, Übergänge und Export-/Druckpfade abnehmen. |
| 15 Wochenplan | ISO-Kalenderwochen, bearbeitbare Wochenzeilen, Vorlagenkopie in leere Wochen. Archivschutz, freie wiederkehrende Strukturen, Einzelzellenkopie, Druck und Export nicht vollständig. |
| 16 Dienstplanung | Pflege von Diensten über Wochenliste. Kalender Mitarbeiter × Tage, Typen/Farben, Doppelbelegung, Monatsübersicht, Übergabe, Druck/Export und Sonderfälle offen. |
| 17 Aufgaben | Aufgabenliste und Bearbeitung. Mehrfachzuständigkeit, Wiedervorlage, Wiederholung, Überfälligkeit, Fälligkeitsanzeigen, Archiv, Filter und Export nicht vollständig. |
| 18 Auswertungen | Strukturierte Filter und gespeicherte Abfragen, XLSX/PDF/CSV nur für berechtigte Jahresaggregate. Voller Abfragegenerator, Ebenen, Diagramme, Berichte und genehmigter pseudonymisierter Export fehlen. |
| 19 Einstellungen | Stammdaten, Wochenvorlagen, Audit-Einsicht und Impressum. Individuelle Felder, Benutzer-/Rechteoberfläche und weitere Präferenzen fehlen. |
| 20 Datenhaltung | Strukturierte SQLite-Tabellen, Fremdschlüssel, Revisionen, Migration und historische Geräteinformationen. Vollständige Feld-/Historienabnahme und freigegebene Peer-Datenträger fehlen. |
| 21 Synchronisation | Baseline ist zentraler LAN-Test. Separater Peer-Machbarkeitstest untersucht Quorum, Ausfall und Nachlauf; **kein integrierter Peer-Modus**. |
| 22 Benutzer/Rollen | Serverbasierte Einzelzertifikate/Rollen im bisherigen LAN-Modus. Kein freigegebener Peer-Identitäts- und Rollenschutz, Windows-Login, Sperrzeit und modul-/aktionsgenaue Rechte unvollständig. |
| 23 Audit | Änderungsaudit in Test-SQLite. Keine unabhängige manipulationsgeschützte Aufbewahrung, kein vollständiger Audit-Nachweis aller Ziele. |
| 24 Datenschutz | Kein Internet/Cloud im bisherigen LAN-Pfad. Ruhender Schutz, Lösch- und Aufbewahrungskonzept und Betreiberfreigabe für vollständige Peer-Kopien fehlen. |
| 25 Sicherung | Verschlüsselte Testdatei und Verifikations-Restore per CLI vorhanden. Sicherungsplan, Rotation, unabhängige Wiederanlaufprobe und Peer-Restore noch offen. |
| 26 Export/Druck | Berechtigte Jahresaggregate in drei Formaten. Druck und weitere modulspezifische Exporte sowie klinische Zugriffsmatrix offen. |
| 27 Bedienbarkeit | Navigation, Rückmeldungen, Filtern und Animation vorhanden; systematische Erprobung von Fokus, Fehleraktionen, Barrierefreiheit und Zielauflösungen ausstehend. |
| 28 Entwicklung | Automatisierte Domänen-/LAN-Tests, SQL-Parameter, Migrationen und Build-Nachweise vorhanden. Produktionshärtung und unabhängige Sicherheitsprüfung fehlen. |
| 29 Test/Abnahme | Native UI-Smoketests, Core- und LAN-Regressionsprüfungen vorhanden. Keine vollständige Matrix aus den Unterkapiteln 29.1–29.7 auf Klinik-PCs. |
| 30 Bereitstellung | Portable ZIP, Setup und Prüfsummen für Testbuilds; separates Serverpaket der alten Architektur wird erst beim verifizierten vollständigen Peer-Ersatz aus der Distribution genommen. |
| 31 Entwicklungsvorgehen | Änderungen über geprüfte Branches und Releases. Funktionslücken und klinische Abnahme weiter offen. |
| 32 Unverhandelbare Anforderungen | Kein Vollnachweis. Insbesondere vollständig integrierter Peer-Verbund, vollständige Module, freigegebene Datenhaltung und Abnahme aller Vorlagen fehlen. |
 
**Zusatzvorgaben:** 0.4.2 enthält Original-Favicon in Client und Setup, Desktop-/Startmenü-Verknüpfungen und kurze Modulübergänge. Für den neuen Peer-Stand ist ein separater Nachweis vor einem Merge nötig. Ein Internetmodus für echte Klinikdaten widerspricht dem schriftlichen Auftrag; die Peer-Lösung bleibt klinikintern. Keine echten Patientendaten in der Entwicklungs- oder Prüfphase.
