# NEOS3 · Prüfnachweis und Freigabesperren · 0.2.0

**Status: technischer Prüfstand, kein Produktivbetrieb. Keine Freigabe zur Eingabe, Migration oder Verarbeitung realer Patientendaten.** Diese Liste dient der technischen und organisatorischen Prüfung durch den Betreiber. Sie ist keine Erklärung der Rechtskonformität, keine Risikoabwägung des Betreibers und kein Medizinproduktebescheid.

## Geprüfte Änderungen dieser Version
- Zwei parallel schreibende Testclients überschreiben sich nicht. Die Revision wird beim Speichern in derselben Transaktion überprüft.
- Wiederholte Änderungen mit identischer benutzergebundener Vorgangs-ID und identischem Inhalt werden genau einmal wirksam. Quittung und Änderung werden atomar gespeichert; Wiederverwendung einer ID für abweichenden Inhalt wird abgewiesen. Der Client unternimmt bei unklarem Transportausgang einen Wiederholungsversuch mit unveränderter ID. Wenn beide fehlschlagen, muss vor erneutem manuellem Anlegen der Serverbestand geprüft werden. Keine Offline-Warteschlange.
- LAN-Leseansichten werden gemeinsam aus einem konsistenten Datenbanksnapshot geladen. Der Transfer läuft nicht auf dem Oberflächen-Thread. Alte Antworten nach einem Ansichtswechsel werden verworfen. Die größeren Tests laufen auf Loopback in Linux mit fiktiven Daten; dies ist keine Leistungszusage für STG.
- Die Nur-Lese-Planungsrolle erhält keine Interventions- oder Materialtabellen und in ausgewählten Planungstabellen keine Geburtsdaten, Geschlechtsangaben oder Notizfelder. Die Forschungsrolle erhält nur nicht filterbare Jahresaggregate mit mindestens fünf Interventionen. Keine Einzelfälle und kein Freitext, kein Export ohne separat gesetzte Berechtigung. Der Server protokolliert die Erzeugung eines Exportdatensatzes, nicht die tatsächliche Weiterverwendung auf dem Client. Die Regel ist Datenminimierung, keine Garantie der Anonymisierung.
- Ein separater Betreiberbefehl erzeugt für den synthetischen Test eine verschlüsselte Sicherungsdatei. Probewiederherstellung prüft Integrität und Fremdschlüssel ohne Überschreiben des aktiven Datenbestands. Das Verfahren schützt die **Backup-Datei**, nicht die laufende SQLite-Datenbank oder temporäre Klartextdateien. Es ersetzt keine Klinik-Sicherung.
- Die Migration vom alten lokalen Datenbankschema bewahrt vorhandene fiktive Datensätze. Nach Migration nicht mit der alten EXE auf dieselbe Datenbank zugreifen.

## Freigabesperren · verbleibende Nachweise und Verantwortliche

| Bereich | Vor einem Einsatz mit Echtpatienten erforderlich | Federführung |
|---|---|---|
| Zweck und klinische Abhängigkeit | Schriftlicher Zweck, Systemgrenzen, Abgrenzung zu RIS/KIS/PACS, keine Verwendung zur Diagnose- oder Therapieentscheidung ohne gesonderte Bewertung. Fehlerfolgen bei falschem Termin, falscher Zuordnung und verspätetem Update durchspielen. | Fachbereich / Medizinprodukteverantwortliche |
| Datenschutz und Rechtsgrundlage | Datenfluss, Pflichtfelder, Empfänger, Rechtsgrundlage, Aufbewahrung, Berichtigung und Löschung, Forschungsexporte und Bewertung einer Datenschutz-Folgenabschätzung dokumentieren. | Datenschutz / Rechtsstelle |
| Standort und Speicherung | Freigegebener interner Test-/Produktionsbetrieb mit organisatorisch getrennten Umgebungen. Dienstkonto, ACLs, Verschlüsselung des Live-Datenträgers inklusive DB, WAL, temporärer Dateien und Sicherungen nachweisen. Keine Daten auf unverwalteten Arbeitsplätzen oder frei zugänglichen Freigaben. | Klinik-IT / Informationssicherheit |
| Benutzerrechte und PKI | Rollen fachlich abnehmen, minimale Rechte je Team/Fall und Exporte begrenzen. Ausgabeverfahren, Entzug, Zertifikatsprüfung, Erneuerung und Notfallsperre testen. Eindeutige Personenbindung der Zertifikate mit Windows-Anmeldung und Inaktivitätssperre bewerten. | IAM / Fachbereich |
| Audit und Nachweis | Schreibschutz und Aufbewahrung auch gegen privilegierte Änderungen: separat angebundener manipulationsgeschützter Logspeicher und Zugriffs-/Ereignisprüfung. Test-Audit in der SQLite-Datei erfüllt diese Anforderungen nicht alleine. | Informationssicherheit / IT-Betrieb |
| Betriebsfähigkeit und Rückfall | Netzwerkstörungen auf echten Clientrechnern testen, definierte maximale Ausfallzeit und maximalen Datenverlust vereinbaren; unabhängige, automatische Sicherung mit Schlüssel-Notfallübung und dokumentierter Rückfall auf freigegebenes Alternativverfahren. Der Demo-Server ist ein einzelner Prozess, ohne HA-Freigabe. | IT-Betrieb / Fachbereich |
| Abnahmetest unter Windows | Start ohne Adminrechte, Anwendungsfreigabe nach Klinikrichtlinie, 100/125/150/200 % DPI, Tastatur/Screenreader, mehrere Clients im echten VLAN, repräsentativer Tagesbestand, Speicher- und Antwortzeiten, standardisierter Mehrplatz-Störfalltest. | Klinik-IT / Fachbereich |
| Unabhängige technische Prüfung | Bedrohungsmodell, signierter Build, Abhängigkeitsinventar, Schwachstellenprüfung, reproduzierbarer Build, sichere Updates, Rollback nach Schemaänderung und Freigabevermerk des Betreibers. | Informationssicherheit / IT-Betrieb |
| Funktionale Vollständigkeit | Zellbearbeitung wie Excel, erweiterte Filter und Spalten, erweiterbare Datenfelder, XLSX/PDF für weitere berechtigungsgesteuerte Inhalte, klinisch pseudonymisierte Forschungsdaten, vollständige Dienstplanlogik und Update-Installer gegen Pflichtenheft abnehmen. | Fachbereich / Entwicklung |

**Abbruchkriterien für einen Pilotversuch:** unklarer Speicherstatus, falsche Patienten-/Fallzuordnung, unzulässiger Abruf oder Export, veralteter Plan, fehlende Wiederherstellbarkeit, oder unkontrollierter Zugriff auf Sicherung/Datendateien. Erst beheben und erneut abnehmen, nicht mit Echtdaten „weiterprobieren“. Vorläufige Tests ausschließlich mit bereits fiktiv erzeugten Datensätzen, keine bloß umbenannten Echtfälle.

## Normativer Ausgangspunkt für die fachliche Prüfung
- [DSGVO, insbesondere Art. 9, 25, 32 und 35](https://eur-lex.europa.eu/legal-content/DE/TXT/?uri=CELEX%3A32016R0679)
- [§ 391 SGB V: IT-Sicherheit in Krankenhäusern](https://www.gesetze-im-internet.de/sgb_5/__391.html)
- [Europäische Kommission: MDCG 2019-11 Rev. 1 zur Zweckbestimmung, Qualifizierung und Klassifizierung von Software](https://health.ec.europa.eu/latest-updates/update-mdcg-2019-11-rev1-qualification-and-classification-software-regulation-eu-2017745-and-2025-06-17_en)
