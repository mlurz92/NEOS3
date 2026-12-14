# NEOS3 · Offline-fähiger Peer-Abgleich: Teilnachweis

Status: Entwicklungszweig, **kein Release, keine klinische Nutzung, keine echten Daten**. Der vorangegangene Raft-Machbarkeitstest bleibt getrennt. Er sperrt Schreibvorgänge ohne Mehrheit und erfüllt damit den aktuellen schriftlichen Auftrag für lokale Offline-Speicherung nicht.

## Ausgeführt und prüfbar

- Jede isolierte Testinstanz speichert signierte, inhaltlich adressierte Änderungspakete in einem eigenen SQLite-WAL mit `synchronous=FULL`. Anwendung des Pakets und Aktualisierung der sichtbaren Datensätze erfolgen in derselben SQLite-Transaktion. Ein Paket kann mehrere Datensätze ändern.
- Ein Paket identifiziert für jeden betroffenen Datensatz seine direkten Vorgänger. Unbekannte Vorgänger führen zu einem dauerhaft wartenden Paket. Ungültige Referenzen auf einen anderen Datensatz sperren das gesamte Paket. Originale, Herkunft und konkurrierende Köpfe bleiben erhalten; ein Löschkopf ist kein physisches Entfernen aus dem Journal. Es gibt keine Entscheidung nach Uhrzeit.
- Verschiedene Auflösungen konkurrieren erneut. Nur ein explizit dafür registrierter Testschlüssel darf mehrere Köpfe zusammenführen. Lokale Bearbeitung mit nicht mehr passender Basis wird abgelehnt. Die Netzkennung und die Schemaversion sind signiert.
- Gegenseitig gepinnte Testzertifikate schützen den direkten TLS-Transport. Der Nachweis bindet **nur Loopback** und wird außerhalb des Windows-Clients ausgeführt. Er benötigt keine separate Vermittlungsinstanz. Empfangene Einträge werden vor Fortschritt der Übertragungsposition gespeichert. Ein nicht mehr vorhandener bzw. abweichender Positionsanker beim Sender führt zu erneutem Abruf, niemals zur Löschung neuerer lokal bestätigter Änderungen. Gegenstelle, Transportzertifikat und signierender Testschlüssel werden getrennt geprüft.
- Bewusst begrenzter Test: kleine FIFO-Seiten, keine dauerhafte Peer-Autoerkennung, keine simulierte Klinikfreigabe. Schutz der lokalen vollständigen Kopie, klinische Rollen und Sperrregeln werden nicht von einem Testschlüssel abgeleitet.

Lokale Ausführung: `dotnet run --project PeerJournalChecks -c Release`. Die Tests erzeugen ausschließlich fiktive Datensätze und kurzlebige Testschlüssel. Ein fremdes bestehendes Datenbankformat wird nicht umgewidmet.

## Erforderlich vor Merge nach main

1. **Windows-Anwendung:** Bestehenden WPF-Modulen einen gemeinsamen relationalen Datenzugriff geben, der Änderungsvorgang, revisionsgebundenen Fachzustand und Audit atomar schreibt. Globale IDs, Fremdschlüssel und Domänenregeln umsetzen; verteilte Doppelbelegungen und Löschabhängigkeiten fachlich abnehmen. Konflikte, Warteschlange und Replikationszustände sichtbar machen. Kein unbemerkter Rückfall auf einen anderen Datenbestand.
2. **Betrieb und Sicherheit:** Mit Klinik-IT freigegebene Windows-Geräte, Verbindungswege, Zertifikatsprüfung und Schlüsselablage. Gegenseitige Registrierung, Sperren, Rotation, Benutzer-/Fachrollen und sichere Behandlung von veralteten Berechtigungen. Verschlüsselung des vollständigen lokalen Datenbestands einschließlich WAL, temporärer Dateien und Sicherungen; Wiederherstellung eines einzelnen Geräts und des gesamten Netzes prüfen. Keine echten Daten in diesem Zweig.
3. **Vollständiger Abgleich:** Begrenzte dauerhafte Übertragungswarteschlange, automatischer Abgleich ausschließlich geöffneter Clients beim Start, im Betrieb und nach Ausfällen, Quittungen pro Gegenstelle, Schutz vor Ressourcenerschöpfung und sichere Migration inkl. Neustart nach Teilmigration und alten Versionen. Neueste erreichbare Änderungen zusammenführen, statt eine fremde Datenbankdatei über die lokale Kopie zu schreiben.
4. **Freigabe:** Bestehende fachliche Lücken aus der Kapitelmatrix weiterhin abarbeiten. Windows-Client auf separaten Zielrechnern testen, portable Auslieferung ohne NEOS-Server und ohne serverseitige Startmechanismen verifizieren. Erst dann versionskontrolliert nach `main` mergen und ein neues GitHub-Release veröffentlichen.

Nicht garantierbar: sofort gleicher Inhalt auf getrennten Rechnern oder Erhalt einer noch nicht replizierten und nicht gesicherten Änderung, wenn ihr einziger Datenträger physisch zerstört wird. Nach Wiederverbindung muss die Replikation auf den bestätigten fachlichen Stand konvergieren und bestehende Konflikte erhalten.
