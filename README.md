# NEOS3 · native Windows-Testversion

Neuroradiologisches Organisations- und Ressourcen-System. **Ausschließlich fiktive Daten. Nicht für klinischen Routinebetrieb oder echte Patientendaten freigegeben.**

## Bedienung
ZIP in einen eigenen beschreibbaren Ordner entpacken und `NEOS.exe` starten. Einmalig werden neutrale Beispieldaten im Verzeichnis `Testdaten` erzeugt. Laufzeit und SQLite-Bibliothek werden mitgeliefert; kein Browser, keine Installation, keine PowerShell, keine Cloud und kein Administratorkonto für den Client. Mit Doppelklick oder F2 öffnet sich die Bearbeitung einer markierten Tabellenzeile. Ein Klick auf einen Monatstag wechselt in die Tagesplanung. Im Wochenplan wird eine Vorlage nur übernommen, solange die Zielwoche leer ist.

Die Desktopansicht enthält elf bedienbare Funktionsbereiche. Geräte, Beteiligungsrollen und Interventionstypen haben historische Zuordnungen. Der Ergebnistabulator enthält für den synthetischen Test Datumsfenster, Suchwort, Device-Einschluss und -Ausschluss, gespeicherte Filter und CSV. Der Client startet ohne Server und ohne Netzwerk. Das separate interne Mehrplatzprofil ist in [der IT-Anleitung](docs/IT-LAN-DEMO.md) beschrieben.

## Build und Prüfungen
- Entwicklungswerkzeuge: .NET SDK 10 und Python 3/OpenSSL für den TLS-Integrationstest. SDK und NuGet-Daten werden nur beim **Bau**, nicht beim Betrieb benötigt.
- `dotnet run --project Checks -c Release`: SQLite- und Domänenprüfungen, nur fiktive Daten.
- `dotnet build Server -c Release` und `python Checks/lan-check.py dotnet Server/bin/Release/net10.0/NEOS-Server.dll`: lokale Mehrclient-Prüfung mit kurzlebigen Testzertifikaten.
- Nach Merge auf `main`: `dotnet publish Desktop/NEOS.csproj -c Release -r win-x64 --self-contained -p:RuntimeFrameworkVersion=10.0.11 -o out/portable`. Der Desktop ist WPF, der Server .NET/Kestrel. WPF lässt sich von Linux mit Windows-Zielunterstützung kompilieren, aber nicht nativ ausführen.
- Optionaler Windows-Demoserver: `dotnet publish Server/Server.csproj -c Release -r win-x64 --self-contained -p:RuntimeFrameworkVersion=10.0.11 -o out/server`.
- Branding-Dateien werden mit Freigabe als separater privater Paket-Input unter `Brand/logo.png`, `Brand/header.png`, `Brand/sidebar.png` bereitgestellt. Ohne diese nutzt der Client die Textmarke. Keine Referenz-Screenshots oder Datenbanken im Repository.

## Noch offen
Kein vollumfänglicher Abnahmestand des Pflichtenhefts. Noch ausstehend: vollständiger Excel-artiger Bedienumfang, vollständige Filter- und Reportlogik, konfigurierbare Datenfelder, weitere berechtigungsgesteuerte XLSX-/PDF-Exporte, pseudonymisierte Forschungsfreigaben, automatisierte Backups und Wiederherstellung per Oberfläche, Update-Installer, klinisches Rollen-/Rechtekonzept, belastbare Datenverschlüsselung im Ruhezustand und Windows-Abnahmetest inklusive DPI und Klinik-Firewall. Die geplante Mehrbenutzer-Absicherung muss unabhängig geprüft werden. Der lokale Test verarbeitet keine Daten ohne die aktiven Datei- und Gerätezugriffsrechte des Windows-Benutzers, ist aber keine Schutzlösung für personenbezogene Daten.

Das Datenbankschema wird als SQL-Quelle mitgeliefert. Dateien, Zertifikate, Schlüssel und Zugangsdaten gehören nicht ins öffentliche Repository.

## Version 0.2.0 · Härtung vor der Klinikabnahme
- Netzwerkansichten laden gebündelt und im Hintergrund; konkurrierende und wiederholte Mutationen sind unterscheidbar.
- Geringere Datenfreigabe für Planung/Lesen und Forschung; Exportrecht separat und nur für Jahresaggregate.
- Authentifizierte verschlüsselte Testdatensicherung mit geprüfter Wiederherstellung; Live-Datenbankverschlüsselung bleibt Betreiberanforderung.
- Die [Freigabeprüfung und offenen Abnahmen](docs/FREIGABEPRUEFUNG.md) sind Teil des Stands. Die Änderungen sind keine Freigabe für echte Patientendaten.

## Version 0.3.0 · Arbeitsabläufe
Native Zellbearbeitung mit Einfügezeile, direkt zugängliche Monatsplanung, einklappbare Planungsfilter, gespeicherte fachliche Auswertungsfilter und XLSX-/PDF-/CSV-Ausgabe freigegebener **Jahresaggregate**. Zum Test bitte client- und serverseitig denselben Versionsstand verwenden. Der [Pflichtenheft-Abgleich für 0.3.0](docs/PFLICHTENHEFT-ABGLEICH-0.3.md) beschreibt den Umfang und verbleibende Punkte.

## Version 0.4.1 · Arbeitsalltag und Auslieferung
- Tabellen: Mit Strg+V einen rechteckigen TSV-Block ab der gewählten Zelle in **vorhandene** Zeilen übernehmen. Höchstens 40 Zeilen pro Vorgang. Identitäts-, Fall- und Verknüpfungsfelder bleiben von Blockänderungen ausgenommen. Strg+Z widerruft den zuletzt bestätigten Einfügeblock der Ansicht, nur solange die betroffenen Revisionen unverändert sind.
- Termine: In Monatsplanung oder Übersicht einen Termin mit **Alt+Ziehen** auf einen anderen Tag bzw. Arbeitsbereich verschieben. Der Zielwechsel wird vor dem Speichern bestätigt. Die Terminzeit bleibt erhalten; ein Versionskonflikt ändert nichts. Alternativ Datum und Arbeitsbereich in den Detailfeldern ändern.
- Installation: Beide Betriebsarten bleiben verfügbar. Portable Version: NEOS.exe direkt aus dem entpackten Ordner. Optionales Setup mit Desktop- und Startmenü-Verknüpfung: nur für das aktuelle Windows-Konto, keine Anforderung von Administratorrechten. Programmdateien unter %LocalAppData%/Programs/NEOS3, installierter Testdatenbestand getrennt unter %LocalAppData%/NEOS3/State/Testdaten. Geprüfte Programminhalte werden in einen neuen Versionsordner geschrieben; die vorherige Version wird nicht gelöscht. Vorhandene portable Testdaten werden nicht automatisch gefunden, migriert oder gelöscht.
- Veröffentlichungsregel: GitHub-Vorabrelease aus einem Merge-Commit auf main, mit Windows-Prüfung, separaten Client-/Server-/Setup-Dateien und SHA-256-Prüfsummen. Kein Startskript auf Anwender-PCs. PowerShell wird nur beim CI-Bau verwendet. Die öffentliche Fassung enthält das ausdrücklich gewählte Favicon als App-Icon, keine übrigen privat beigesteuerten Grafiken, keine Datenbanken und keine Klinik-Konfiguration.
- Das Setup ist unsigniert. Sicherheitsrichtlinien bleiben unverändert. Dieses Programm bleibt ausschließlich ein Teststand mit fiktiven Daten; siehe [Freigabeprüfung](docs/FREIGABEPRUEFUNG.md).
