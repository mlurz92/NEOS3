using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Neos;
using Neos.PeerJournal;

string root=Path.Combine(Path.GetTempPath(),"neos3-migration-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
using var migrator=ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var writer=ECDsa.Create(ECCurve.NamedCurves.nistP256);
Guid network=Guid.NewGuid(), ns=Guid.NewGuid();
byte[] vault=RandomNumberGenerator.GetBytes(32);
DeviceGrant[] grants=[new(migrator.ExportSubjectPublicKeyInfo(),true,true,true),
    new(writer.ExportSubjectPublicKeyInfo(),true,true)];
string Place(string name)=>Path.Combine(root,name);
Journal Node(string name)=>new(Place(name+".sqlite"),network,grants);
try{
    var store=new Store(Place("source.sqlite"),"DEMO-MIGRATION");
    store.Initialize();store.Seed();
    store.Save("tasks",null,0,new Dictionary<string,string?>{
        ["title"]="DEMO-UEBERNAHME-MARKER",["day"]="2026-12-14",["status"]="Offen",["priority"]="Normal",["notes"]="0034"
    },new Mutation(Guid.NewGuid(),"DEMO-FINGERPRINT"));
    var source=Place("source.sqlite");
    var originalHash=HashFile(source);
    var preview=LegacyMigration.Inspect(source,network,ns);
    Check(preview.Schema==3&&preview.Tables.Length==23&&preview.Tables.Any(t=>t.Table=="audit"&&t.Rows>0)&&
        preview.Tables.Any(t=>t.Table=="applied_operations"&&t.Rows==1)&&preview.Tables.Any(t=>t.Table=="appointments"&&t.Links>0),
        "Probelauf inventarisiert Fach-, Audit- und Vorgangstabellen mit ihren Beziehungen");
    Check(preview.Digest==LegacyMigration.Inspect(source,network,ns).Digest&&HashFile(source)==originalHash,
        "Wiederholte Vorschau ist deterministisch und verändert die Quell-DB nicht");
    var archive=Place("independent.aes");
    LegacyMigration.SaveIndependentArchive(source,preview,archive,vault);
    Check(!Encoding.UTF8.GetString(File.ReadAllBytes(archive)).Contains("DEMO-UEBERNAHME-MARKER",StringComparison.Ordinal)
        &&HashFile(source)==originalHash,"Authentifiziert verschlüsseltes Archiv ohne Datenfeld im Klartext");
    Throws<IOException>(()=>LegacyMigration.SaveIndependentArchive(source,preview,archive,vault),"Vorhandene Sicherung wird nicht überschrieben");
    var a=Node("target-a");
    Throws<UnauthorizedAccessException>(()=>LegacyMigration.ApplyApprovedArchive(a,writer,preview,archive,vault),
        "Schreibberechtigter ohne Initialisierungsrecht darf keinen Altbestand übernehmen");
    Check(a.Offer(0).Count==0,"Abgewiesene Initialübernahme hinterlässt keine Journaleinträge");
    var badKey=RandomNumberGenerator.GetBytes(32);
    Throws<CryptographicException>(()=>LegacyMigration.ApplyApprovedArchive(a,migrator,preview,archive,badKey),
        "Falscher Archivschlüssel wird vor jeder Zieländerung abgewiesen");
    var corrupted=File.ReadAllBytes(archive);corrupted[^1]^=1;File.WriteAllBytes(Place("changed.aes"),corrupted);
    Throws<CryptographicException>(()=>LegacyMigration.ApplyApprovedArchive(a,migrator,preview,Place("changed.aes"),vault),
        "Verändertes Archiv wird vor jeder Zieländerung abgewiesen");
    Check(a.Offer(0).Count==0,"Authentifizierungsfehler verändern das Ziel nicht");
    var wrongNetwork=new Journal(Place("other-network.sqlite"),Guid.NewGuid(),grants);
    Throws<InvalidDataException>(()=>LegacyMigration.ApplyApprovedArchive(wrongNetwork,migrator,preview,archive,vault),
        "Vorschau eines anderen Netzes kann nicht übernommen werden");

    var first=a;
    var fault=Node("target-fault");
    using(var con=Connection(Place("target-fault.sqlite"))){
        using var command=con.CreateCommand();
        command.CommandText="""
            CREATE TRIGGER proof_abort BEFORE INSERT ON heads
            WHEN (SELECT count(*) FROM heads)=3
            BEGIN SELECT RAISE(ABORT,'DEMO-Abbruch'); END;
            """;
        command.ExecuteNonQuery();
    }
    Throws<SqliteException>(()=>LegacyMigration.ApplyApprovedArchive(fault,migrator,preview,archive,vault),
        "Erzwungener Fehler nach mehreren Zeilen bricht die Initialübernahme ab");
    Check(Node("target-fault").Offer(0).Count==0,"Rollback lässt auch nach Neuöffnung keine Teilübernahme zurück");
    Check(LegacyMigration.ApplyApprovedArchive(a,migrator,preview,archive,vault),"Freigegebene Vorschau wird aus dem authentifizierten Archiv übernommen");
    Check(!LegacyMigration.ApplyApprovedArchive(a,migrator,preview,archive,vault),"Dieselbe Initialübernahme wird nicht wiederholt");
    int count=preview.Tables.Sum(x=>x.Rows);
    var offered=All(a);
    Check(offered.Count==count+1,"Vollständiger Zeilenbestand plus ein separates Manifest");
    var b=Node("target-b");
    b.Receive(offered[^1].Change);
    Throws<InvalidDataException>(()=>LegacyMigration.ApplyApprovedArchive(b,migrator,preview,archive,vault),
        "Früh eingetroffenes Manifest genügt ohne die übrigen Datensätze nicht");
    foreach(var item in Enumerable.Reverse(offered))b.Receive(item.Change);
    Check(!LegacyMigration.ApplyApprovedArchive(b,migrator,preview,archive,vault)&&All(b).Count==offered.Count,
        "Gegenstelle kann denselben Altbestand in umgekehrter Übertragungsreihenfolge vollständig nachweisen");
    var unauthorisedPeer=new Journal(Place("restricted.sqlite"),network,[new(migrator.ExportSubjectPublicKeyInfo(),true,true)]);
    Throws<UnauthorizedAccessException>(()=>unauthorisedPeer.Receive(offered[0].Change),
        "Gegenstelle akzeptiert ein signiertes Bootstrap-Ereignis nur mit gesonderter Freigabe");

    var onlyTask=store.Read("tasks").Rows.Cast<System.Data.DataRow>().Single(r=>Equals(r["title"],"DEMO-UEBERNAHME-MARKER"));
    var taskId=LegacyMigration.ReferenceId(ns,"tasks",Convert.ToInt64(onlyTask["id"]).ToString(CultureInfo.InvariantCulture));
    using(var json=JsonDocument.Parse(b.Inspect(taskId).Heads.Single().Value!)){
        var cells=json.RootElement.GetProperty("Cells").EnumerateArray().ToArray();
        Check(cells.Single(x=>x.GetProperty("Name").GetString()=="notes").GetProperty("Text").GetString()=="0034",
            "Altdaten behalten führende Nullen und Text ohne stille Konvertierung");
    }
    var appointment=store.Read("appointments").Rows[0];
    var appointmentId=LegacyMigration.ReferenceId(ns,"appointments",Convert.ToInt64(appointment["id"]).ToString(CultureInfo.InvariantCulture));
    var caseId=LegacyMigration.ReferenceId(ns,"cases",Convert.ToInt64(appointment["case_id"]).ToString(CultureInfo.InvariantCulture));
    using(var json=JsonDocument.Parse(a.Inspect(appointmentId).Heads.Single().Value!)){
        var rel=json.RootElement.GetProperty("Cells").EnumerateArray().Single(x=>x.GetProperty("Name").GetString()=="case_id");
        Check(rel.GetProperty("Reference").GetGuid()==caseId&&b.Inspect(caseId).Heads.Length==1,
            "Fachverweis Termin zu Fall bleibt mit stabiler Ziel-ID nachvollziehbar");
    }
    Check(LegacyMigration.ReferenceId(Guid.NewGuid(),"tasks",Convert.ToInt64(onlyTask["id"]).ToString(CultureInfo.InvariantCulture))!=taskId,
        "Identische Alt-IDs verschiedener Quellnamensräume bleiben getrennt");

    store.Save("tasks",null,0,new Dictionary<string,string?>{
        ["title"]="DEMO späterer Commit",["day"]="2026-12-14",["status"]="Offen",["priority"]="Normal"
    });
    Throws<InvalidDataException>(()=>LegacyMigration.SaveIndependentArchive(source,preview,Place("stale.aes"),vault),
        "Geänderte Quelle nach Freigabe verlangt eine neue Vorschau");
    Check(!File.Exists(Place("stale.aes")),"Für abweichenden Stand bleibt kein Archivrest zurück");
    var newer=LegacyMigration.Inspect(source,network,ns);var newArchive=Place("later.aes");
    LegacyMigration.SaveIndependentArchive(source,newer,newArchive,vault);
    Throws<InvalidOperationException>(()=>LegacyMigration.ApplyApprovedArchive(first,migrator,newer,newArchive,vault),
        "Zweiter unterschiedlicher Initialbestand überschreibt keine existierende Replik");
    Check(All(first).Count==offered.Count,"Vorhandene Replik nach abgewiesener Übernahme unverändert");

    var fk=Place("fk.sqlite");File.Copy(source,fk);
    using(var con=Connection(fk)){
        using var cmd=con.CreateCommand();cmd.CommandText="PRAGMA foreign_keys=OFF; UPDATE appointments SET case_id=999999;";cmd.ExecuteNonQuery();
    }
    Throws<InvalidDataException>(()=>LegacyMigration.Inspect(fk,network,ns),"Existierender, aber verwaister Fremdschlüssel blockiert Vorschau");
    var additional=Place("unknown-table.sqlite");File.Copy(source,additional);
    using(var con=Connection(additional)){
        using var cmd=con.CreateCommand();cmd.CommandText="CREATE TABLE sqliteX_extra(id INTEGER PRIMARY KEY);";cmd.ExecuteNonQuery();
    }
    Throws<InvalidDataException>(()=>LegacyMigration.Inspect(additional,network,ns),"Unbekannte Tabelle wird nicht still verworfen");
    foreach(int version in new[]{1,2}){
        var old=Place("source-v"+version+".sqlite");
        using var con=Connection(old);
        var assembly=typeof(Store).Assembly;
        foreach(var name in new[]{"Schema.sql","V2.sql"}.Take(version)){
            using var stream=assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(x=>x.EndsWith("."+name)))!;
            using var text=new StreamReader(stream);using var cmd=con.CreateCommand();cmd.CommandText=text.ReadToEnd();cmd.ExecuteNonQuery();
        }
        using(var cmd=con.CreateCommand()){cmd.CommandText="INSERT INTO wards(name) VALUES('DEMO ursprünglich');";cmd.ExecuteNonQuery();}
        Check(LegacyMigration.Inspect(old,network,Guid.NewGuid()).Schema==version,"Ältestände mit Schema "+version+" werden versionsabhängig geprüft");
    }
}finally{CryptographicOperations.ZeroMemory(vault);Directory.Delete(root,true);}

static string HashFile(string path){using var s=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(s));}
static SqliteConnection Connection(string path){
    var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());c.Open();return c;
}
static List<JournalPageItem> All(Journal journal){
    long last=0;var result=new List<JournalPageItem>();
    while(journal.Offer(last,64) is {Count:>0} page){last=page[^1].Sequence;result.AddRange(page);}
    return result;
}
static void Check(bool ok,string message){
    if(!ok)throw new InvalidOperationException(message);
    Console.WriteLine("OK "+message);
}
static void Throws<T>(Action body,string message) where T:Exception {
    try{body();}catch(T){Console.WriteLine("OK "+message);return;}
    throw new InvalidOperationException(message);
}
