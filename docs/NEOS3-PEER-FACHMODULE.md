# NEOS3 · Gemeinsamer Peer-Datenzugriff für Fachmodule

**Arbeitszweig, fiktive Daten, keine klinische Produktfreigabe.** Die native Prüfung startet die regulären elf WPF-Ansichten explizit mit einem Peer-Datenadapter, nicht mit der normalen Einzelplatzdatenbank. Der Standardstart ist unverändert. Kein Merge und kein Preview-Release durch den Test.

## Was funktional angebunden ist

- Der Adapter prüft das Initialmanifest, die tatsächlichen Initialereignisse und deren kanonische Prüfsumme. Ein früh angekommenes Manifest genügt nicht. Wartende, quarantänisierte, kollidierende oder fachlich verwaiste Zustände werden nicht als leere, vollständige oder sichere Fachansicht dargestellt.
- Aus dem verifizierten Stand entsteht eine ausschließlich im Arbeitsspeicher gehaltene SQLite-Projektion. Stabile Peer-UUIDs werden deterministisch in lokale numerische Bezeichner übersetzt; Fremdschlüssel werden daraus rekonstruiert. Historische Rollen-/Materialbezeichnungen werden beim Wiederaufbau nicht durch aktuelle Stammdaten überschrieben.
- Die vorhandenen Fachregeln prüfen lokale CRUD-, Tabellenblock- und Wochenplanänderungen in einer Wegwerfprojektion. Das Delta wird einschließlich Audit als ein zusammenhängendes, signiertes Ereignis veröffentlicht. Hat sich das lokale Journal seit der zugrunde liegenden Projektion geändert, wird der Commit abgelehnt. Eine zu große Operation wird nicht in unbemerkte Teilcommits zerlegt.
- Lesepfade, Konfliktprüfung bei Terminen, Auswertungen und der bisherige Jahresaggregatexport laufen gegen die relationale Peer-Sicht. Der Aggregatexport hinterlässt ein Peer-Audit. Das Audit neuer Vorgänge speichert einen stabilen Fachbezug. Die Projektion ist kein Backup.
- Das WPF-Szenario wartet auf eine per mTLS verbundene Loopback-Gegenstelle, lässt diese eine synthetische Fachaufgabe schreiben und rendert anschließend alle elf Module mit dem replizierten Adapter. Es ist kein vollständiger UI-Akzeptanztest für jede Fachaktion. `PeerModuleChecks` prüft die fachlichen Schreib- und Lesepfade separat.

## Noch nicht als Klinik-Client nachgewiesen

Der Adapter materialisiert im Test kleine Bestände neu; skalierbare fortlaufende Projektion und Lasttest fehlen. Produktive Geräteaufnahme, lokale Benutzer-/Aktionsrechte, Feld-Merge mit domänenspezifischen Invarianten, benutzbare Konfliktauflösung je Fachmodul, klinische Datenverschlüsselung, Backup/Restore und Freigabe am konkreten Betriebspunkt fehlen. Bei Konflikten liefert dieser Stand absichtlich keine scheinbar vollständige Fachsicht. Die bisherigen Fachfunktionen der Basismodule werden nicht durch diese Anbindung automatisch vollständig.

Die gemeldete Architekturfreigabe ist von der technischen und klinischen Abnahme des konkreten Builds zu trennen. Die verbindliche Abnahmematrix bleibt maßgeblich.
