# Interner NEOS-Demobetrieb für die Klinik-IT

**Keine Echt- oder Patientendaten.** Der Prototyp arbeitet ohne Internet, Cloud, DNS-Discovery oder Telemetrie. Netzänderungen, Dienstinstallation, Zertifikate und Freigabe erfolgen allein durch die Klinik-IT. Ein vorhandener Produktionsserver wird nicht berührt.

## Sicherheit und Topologie
- Dedizierter Testhost im freigegebenen Kliniksegment, vom Client erreichbarer interner DNS-Name, aufgelöst ausschließlich in private Adressen. Pilotserver bindet genau eine konfigurierte private IP; nicht auf alle Interfaces. Für rein lokalen Test Loopback.
- Ein freigegebener eingehender TCP-Port auf dem Server, nur aus den Test-Clientsubnetzen; keine eingehenden Clientports. Kein Portforwarding ins Internet. Kein Proxy und keine Weiterleitung; der Client prüft Servernamen und Zertifikatskette über Windows.
- Der Testhost speichert eine einzige SQLite-Datenbank im **lokalen Datenträger des Servers**, nicht auf einer gemeinsam geöffneten SMB-Datei. SQLite dient hier als synthetischer Testdatenspeicher mit einem Serverprozess, WAL und optimistischen Revisionen. Rückmeldung nach Transaktionsabschluss; konkurrierende Updates liefern HTTP 409. Bei unbestätigter Anfrage zuerst aktualisieren, nicht blind doppelt speichern. Der Klinikclient speichert im Netzmodus keine Kopie der Datenbank.
- Für jeden Tester eigenes Clientzertifikat mit privatem Schlüssel im Zertifikatsspeicher seines Windows-Benutzers, Ausgabe und Sperren über IT. Der Testserver pinnt die SHA-256-Fingerprints der ausdrücklich zugeordneten Clientzertifikate und prüft die zeitliche Gültigkeit. Ein Sperrfall erfordert Entfernen der Zuordnung, Neustart und Widerruf in der Klinik-PKI. Produktionsbetrieb erfordert eine geprüfte Kombination aus PKI-Lebenszyklus, Geräteidentität und klinischem Rollenmodell.
- Konfigurationsdateien im freigegebenen Serverordner per ACL schützen. Server-PFX getrennt mit ACL und Geheimnisverwaltung. Passwort als `NEOS_SERVER_PFX_PASSWORD` aus dem Dienstkonto-Kontext bereitstellen. Keine PFX-Datei oder Passwörter verteilen.
- Rollen im synthetischen Test: `read` liest Planungsdaten, `plan` bearbeitet Planungsbereiche, `clinical` bearbeitet zusätzlich Interventionen, `research` nutzt nur die Testabfrage, `admin` sieht auch das Änderungsprotokoll. Kein Echtbetrieb. Lokale Datenbank lässt sich durch Personen mit Dateizugriff manipulieren; der Audit-Trail ist noch kein revisionssicheres Archiv.
- Initiale Ansicht lädt Daten vom Server, ein Versionspoll aktualisiert bei Fokus ohne aktiven Eingabefokus. F5 erzwingt erneutes Laden. Bei Unterbrechung wird **nicht** auf eine lokale Datenbank umgeschaltet.

## Konfiguration einschalten
1. Windows-Demoserver bereitstellen und gültiges Serverzertifikat einer von den Testclients vertrauten internen CA mit passendem DNS-SAN konfigurieren. Konfiguration nur lokal speichern.
2. Build auf dem Testhost starten: `NEOS-Server.exe server-demo.json` (Argument für Administratoren, nicht zum normalen Clientstart erforderlich). Statt der Platzhalter genaue IP, Port, Pfade und Fingerprints setzen. Kein Internetzugang.
3. Im portablen Client-Ordner optional `clinic-demo.json` ablegen, dann `NEOS.exe` öffnen. Ohne Datei verbleibt der Client im lokalen Testbetrieb. Mit Datei wird kein unsicherer Fallback verwendet.
4. Über zwei Testclients zunächst Lese-/Schreibrechte, Start-Synchronisierung, 409-Konflikte, Netzabbruch und Zertifikatswechsel prüfen. Status und Bedienbarkeit auf den vorgesehenen Windows-Rechnern bestätigen, bevor eine Echtinstallation geplant wird.

`server-demo.json` (nur Struktur; die Werte sind keine funktionsfähige Konfiguration):

```json
{
  "address": "127.0.0.1",
  "port": 7443,
  "serverPfx": "PFAD_ZUM_SERVERZERTIFIKAT.pfx",
  "database": "neos-demo.sqlite",
  "people": [
    {"fingerprint":"64_HEXZEICHEN_SHA256_DES_CLIENTZERTIFIKATS","actor":"DEMO-A","role":"admin"}
  ]
}
```

`clinic-demo.json` (Platzhalter):
```json
{"endpoint":"https://HOSTNAME_DER_KLINIK_IT:7443/","clientSha256":"64_HEXZEICHEN_SHA256_DES_CLIENTZERTIFIKATS"}
```

Für den Produktivbetrieb fehlen u.a. Freigabe der Klinik-IT, Penetrationsprüfung, Härtung, Zugriffs-/Lösch- und Archivierungskonzept, ruhende Verschlüsselung, unabhängige Wiederherstellungsprüfung, Anwendungssignierung und zugesicherte Betriebsprozesse.

## Verschlüsselte Testsicherung und unabhängige Rücksicherung (ab 0.2)
Der serverseitige CLI-Befehl ist für einen von der IT verwalteten, gesonderten Backup-Job vorgesehen; kein Client muss geöffnet sein. Der Zeitplan, Aufbewahrung, Ausfallsignal und Rotation bleiben Betreiberaufgaben. In einer gesicherten Testumgebung führt die IT z. B. aus:

1. Einen zufälligen 256-Bit-Schlüssel im IT-Geheimnisspeicher verwalten und nur im Prozesskontext des Backup-Jobs als Base64 in `NEOS_BACKUP_KEY_B64` bereitstellen. Schlüssel getrennt vom Sicherungsziel und wiederherstellbar verwahren.
2. `NEOS-Server.exe --backup PFAD_ZUR_DATENBANK/neos-demo.sqlite NEUE_DATEI.neosbak`
3. In getrenntem geschütztem Wiederherstellungsordner: `NEOS-Server.exe --restore-verify NEUE_DATEI.neosbak NEUE_PRUEFDATEI.sqlite`
4. Ergebnisse und Exitcode kontrollieren. Die laufende Datenbank wird nie ersetzt. Prüfdateien getrennt schützen und nach geregelter Frist löschen. Einen Probeausfall mit einem zweiten Betreiberkonto durchspielen.

Verschlüsselte Ausgabe wird erst veröffentlicht, wenn sie vollständig geschrieben ist; Probewiederherstellung erst nach Authentifizierung des gesamten Inhalts und den DB-Prüfungen. Backup erfordert kurzfristig einen Klartext-Snapshot **im geschützten Ordner der Live-Testdatenbank**. Wiederherstellung schreibt Klartext **in den für die Prüfung freigegebenen Ordner**. Deshalb auch temporäre Dateien und Wiederherstellung nur auf freigegebenem verschlüsseltem Datenträger mit begrenzten ACLs zulassen. Ein Prozessabbruch kann ein Staging-Artefakt zurücklassen; danach den separaten Testordner kontrolliert bereinigen. Ein verloren gegangener Schlüssel kann nicht wiederhergestellt werden.

Ab 0.2 sind Zugriffe auf Planungsdaten und Einzelfallauswertungen enger getrennt. Die Zertifikatszuordnung kann für `admin`, `clinical` und `research` separat `"export": true` erhalten; Standard ist `false`. Auch mit diesem Recht sind Serverexporte auf Jahresaggregate oberhalb der Mindestfallzahl beschränkt. Keine klinischen Rohdatenexporte in diesem Paket.
