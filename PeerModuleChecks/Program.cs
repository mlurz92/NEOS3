using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using Neos;
using Neos.PeerJournal;
using Microsoft.Data.Sqlite;

var root=Path.Combine(Path.GetTempPath(),"neos3-module-proof-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
using var ka=ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var kb=ECDsa.Create(ECCurve.NamedCurves.nistP256);
byte[] escrow=RandomNumberGenerator.GetBytes(32);
Guid network=Guid.NewGuid();
DeviceGrant[] grants=[new(ka.ExportSubjectPublicKeyInfo(),true,true,true),new(kb.ExportSubjectPublicKeyInfo(),true,true)];
string PathAt(string s)=>Path.Combine(root,s);
Journal Node(string s)=>new(PathAt(s+".sqlite"),network,grants);
try{
    var old=new Store(PathAt("legacy.sqlite"),"DEMO Quelle");
    old.Initialize();old.Seed();
    var plan=LegacyMigration.Inspect(PathAt("legacy.sqlite"),network,Guid.NewGuid());
    LegacyMigration.SaveIndependentArchive(PathAt("legacy.sqlite"),plan,PathAt("archive.aes"),escrow);
    var a=Node("a");var b=Node("b");var fragment=Node("fragment");
    LegacyMigration.ApplyApprovedArchive(a,ka,plan,PathAt("archive.aes"),escrow);
    var initial=Entries(a);
    fragment.Receive(initial[^1].Change);
    Throws<InvalidDataException>(()=>new PeerModuleData(fragment,kb,"DEMO Fragment").Read("patients"),
        "Manifest ohne Fachbestand liefert keine scheinbar leere Patientenliste");
    foreach(var item in Enumerable.Reverse(initial))b.Receive(item.Change);
    var pa=new PeerModuleData(a,ka,"DEMO A");var pb=new PeerModuleData(b,kb,"DEMO B");
    foreach(var t in Model.Sheets){
        var av=pa.Read(t.Table);var bv=pb.Read(t.Table);
        Check(av.Rows.Count==old.Read(t.Table).Rows.Count&&RowsEqual(av,bv),"Projektionsdaten auf beiden Peers: "+t.Table);
    }
    var appointment=pa.Read("appointments").Rows[0];
    long caseId=Id(appointment,"case_id");
    var linked=pa.Read("cases").Rows.Cast<DataRow>().Single(r=>Id(r)==caseId);
    Check(pa.Read("patients").Rows.Cast<DataRow>().Any(r=>Id(r)==Id(linked,"patient_id")),
        "Termin-Fall-Patient-Beziehung bleibt nach Umnummerierung auflösbar");
    Check(RowsEqual(pa.Research(null,null,"","",""),pb.Research(null,null,"","","")),
        "Auswertung verwendet replizierte relationale Sicht");
    Check(RowsEqual(pa.Overlaps(DateOnly.FromDateTime(DateTime.Today)),pb.Overlaps(DateOnly.FromDateTime(DateTime.Today))),
        "Überschneidungsprüfung verwendet auf beiden Peers dieselben Verweise");

    pa.Save("patients",null,0,Fields(("code","DEMO-PEER-NEU"),("name","Fiktiver Peer-Fall"),("dob","1985-01-02"),("sex","unbekannt")));
    var patient=pa.Read("patients").Rows.Cast<DataRow>().Single(r=>Equals(r["code"],"DEMO-PEER-NEU"));
    pa.Save("cases",null,0,Fields(("patient_id",N(Id(patient))),("number","DEMO-FALL-NEU")));
    var visit=pa.Read("cases").Rows.Cast<DataRow>().Single(r=>Equals(r["number"],"DEMO-FALL-NEU"));
    long area=Id(pa.Read("areas").Rows[0]);
    pa.Save("appointments",null,0,Fields(("case_id",N(Id(visit))),("area_id",N(area)),("day","2030-01-07"),
        ("start","08:00"),("minutes","30"),("status","Geplant"),("notes","Neu angelegt")));
    var newVisit=One(pa,"appointments","notes","Neu angelegt");
    pa.Save("consents",null,0,Fields(("case_id",N(Id(visit))),("appointment_id",N(Id(newVisit))),
        ("day","2030-01-07"),("status","Offen")));
    pa.Save("interventions",null,0,Fields(("case_id",N(Id(visit))),("appointment_id",N(Id(newVisit))),
        ("day","2030-01-07"),("indication","DEMO-Peer-Eingriff"),("anesthesia","Lokal")));
    var intervention=One(pa,"interventions","indication","DEMO-Peer-Eingriff");
    long staff=Id(pa.Read("staff").Rows[0]);
    pa.Save("intervention_types",null,0,Fields(("intervention_id",N(Id(intervention))),("type_id",N(Id(pa.Read("types").Rows[0])))));
    pa.Save("participation",null,0,Fields(("intervention_id",N(Id(intervention))),("staff_id",N(staff)),("role_id",N(Id(pa.Read("roles").Rows[0])))));
    var device=pa.Read("devices").Rows[0];
    pa.Save("materials",null,0,Fields(("intervention_id",N(Id(intervention))),("device_id",N(Id(device))),("size","007 Fr"),("quantity","2"),("status","Verwendet")));
    pa.Save("shifts",null,0,Fields(("day","2030-01-07"),("staff_id",N(staff)),("type","Tagdienst"),("start","08:00"),("end","10:00")));
    pa.Save("queries",null,0,Fields(("name","DEMO-Peer-Auswertung"),("word","DEMO-Peer-Eingriff")));
    Check(pa.CopyWeek(new DateOnly(2030,1,7),"Beispielwoche")==2,"Wochenplan wird als signierte Mehrzeilenänderung geschrieben");
    pa.Save("tasks",null,0,Fields(("title","DEMO modulübergreifend"),("day","2030-01-07"),("status","Offen"),("priority","Normal")));
    var task=One(pa,"tasks","title","DEMO modulübergreifend");
    Check(pa.SaveBatch("tasks",[new(Id(task),Id(task,"rev"),new(){{"notes","Peer-Masseneingabe"}})])==1,
        "Tabellenänderung und Audit werden gemeinsam veröffentlicht");
    var beforeBlocked=Entries(a).Count;
    Throws<SqliteException>(()=>pa.Delete("patients",Id(patient),Id(patient,"rev")),
        "Ein von einem Fall referenzierter Patient kann nicht still gelöscht werden");
    Check(Entries(a).Count==beforeBlocked,"Fachfehler erzeugt keine halbe Peer-Transaktion");
    foreach(var item in Entries(a))b.Receive(item.Change);
    foreach(var name in new[]{"patients","cases","appointments","consents","interventions","intervention_types","participation",
                              "materials","shifts","queries","week_rows","tasks"})
        Check(RowsEqual(pa.Read(name),pb.Read(name)),"Geschriebene Fachänderung auf der Gegenstelle: "+name);
    Check(pb.Research(null,null,"DEMO-Peer-Eingriff","","").Rows.Count>0,"Replizierte Intervention erscheint in fachlicher Auswertung");
    Check(pb.Audit().Rows.Count==pa.Audit().Rows.Count,"Audit-Stände werden gemeinsam mit Fachänderungen repliziert");
    Check(pb.Audit().Rows.Cast<DataRow>().Any(r=>Equals(r["entity"],"patients")&&Id(r,"target")==Id(patient)),
        "Audit einer Peer-Änderung behält den stabilen Fachbezug");
    var beforeExport=pb.Audit().Rows.Count;
    _=pb.ExportAggregate();
    Check(pb.Audit().Rows.Count==beforeExport+1,"Abgesicherter Aggregatexport hinterlässt Journal-Audit");
    var current=One(pb,"tasks","title","DEMO modulübergreifend");
    pb.Delete("tasks",Id(current),Id(current,"rev"));
    foreach(var item in Entries(b))a.Receive(item.Change);
    Check(!pa.Read("tasks").Rows.Cast<DataRow>().Any(r=>Equals(r["title"],"DEMO modulübergreifend")),"Löschung ist auf der Gegenstelle sichtbar");

    VerifyRoles(a,ka,network);
    var independent=pa.Read("areas").Rows[0];
    pa.Save("areas",Id(independent),Id(independent,"rev"),Fields(("name","DEMO Bereich A")));
    pb.Save("areas",Id(independent),Id(independent,"rev"),Fields(("name","DEMO Bereich B")));
    foreach(var item in Entries(b))a.Receive(item.Change);
    Throws<JournalConflict>(()=>pa.Read("appointments"),"Fachansicht verschweigt keinen Konflikt im freigegebenen Stand");
    Throws<InvalidOperationException>(()=>pa.Backup(PathAt("not-a-backup.sqlite")),
        "Materialisierte Sicht wird nicht als vollständige Peer-Sicherung ausgegeben");
}finally{CryptographicOperations.ZeroMemory(escrow);Directory.Delete(root,true);}

static string N(long x)=>x.ToString(CultureInfo.InvariantCulture);
static long Id(DataRow r,string column="id")=>Convert.ToInt64(r[column],CultureInfo.InvariantCulture);
static DataRow One(PeerModuleData s,string t,string col,string value)=>s.Read(t).Rows.Cast<DataRow>().Single(r=>Equals(r[col],value));
static Dictionary<string,string?> Fields(params (string,string)[] values)=>values.ToDictionary(x=>x.Item1,x=>(string?)x.Item2);
static bool RowsEqual(DataTable a,DataTable b)=>a.Rows.Count==b.Rows.Count&&a.Columns.Cast<DataColumn>().Select(c=>c.ColumnName)
    .SequenceEqual(b.Columns.Cast<DataColumn>().Select(c=>c.ColumnName))&&a.Rows.Cast<DataRow>().Zip(b.Rows.Cast<DataRow>())
    .All(pair=>pair.First.ItemArray.SequenceEqual(pair.Second.ItemArray));
static List<JournalPageItem> Entries(Journal j){
    var all=new List<JournalPageItem>();long after=0;
    while(j.Offer(after,64) is {Count:>0} page){all.AddRange(page);after=page[^1].Sequence;}
    return all;
}
static void Check(bool good,string message){
    if(!good)throw new InvalidOperationException(message);
    Console.WriteLine("OK "+message);
}
static void Throws<T>(Action action,string message) where T:Exception{
    try{action();}catch(T){Console.WriteLine("OK "+message);return;}
    throw new InvalidOperationException(message);
}

static void VerifyRoles(Journal journal,ECDsa device,Guid network){
    using var it=ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var security=ECDsa.Create(ECCurve.NamedCurves.nistP256);
    byte[] first=it.ExportSubjectPublicKeyInfo(),second=security.ExportSubjectPublicKeyInfo();
    const string sid="S-1-5-21-1001-1002-1003-1004";
    string deviceId=Protocol.Identity(device);
    DateTimeOffset now=DateTimeOffset.UtcNow;
    var doc=new PeerRoleDocument("neos3-synthetic-role-v1",network,deviceId,sid,3,now.AddMinutes(-1),now.AddMinutes(6),
        [new("tasks",PeerPermission.Read|PeerPermission.Create),new("consents",PeerPermission.Read|PeerPermission.Update)],
        PeerSpecial.Aggregate);
    SignedPeerRole Sign(PeerRoleDocument p){
        byte[] body=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(p);
        return new(body,it.SignData(body,HashAlgorithmName.SHA256),security.SignData(body,HashAlgorithmName.SHA256));
    }
    var signed=Sign(doc);
    PeerRoleSession Open(SignedPeerRole p,Guid? net=null,string? id=null,string? user=null,byte[]? anchor2=null)
      =>PeerRoleSession.Verify(p,first,anchor2??second,net??network,id??deviceId,user??sid,3);
    Throws<UnauthorizedAccessException>(()=>Open(signed,user:"S-1-5-21-1001-1002-1003-1005"),"Anderes Windows-Konto abgewiesen");
    Throws<UnauthorizedAccessException>(()=>Open(signed,net:Guid.NewGuid()),"Netzübergreifende Rolle abgewiesen");
    Throws<UnauthorizedAccessException>(()=>Open(signed,id:new string('A',64)),"Gerätewechsel ohne Rollenfreigabe abgewiesen");
    Throws<UnauthorizedAccessException>(()=>Open(signed,anchor2:first),"Ein einzelner Schlüssel kann keine zweite Freigabe ersetzen");
    var broken=signed.Payload.ToArray();broken[^2]^=1;
    Throws<UnauthorizedAccessException>(()=>Open(signed with {Payload=broken}),"Manipulierter Rolleninhalt abgewiesen");
    Throws<UnauthorizedAccessException>(()=>Open(Sign(doc with {Epoch=2})),"Unterhalb der bereitgestellten Mindestepoche kein Start");
    Throws<UnauthorizedAccessException>(()=>Open(Sign(doc with {Expires=now.AddDays(31)})),"Richtlinie mit mehr als 30 Tagen Gültigkeit abgewiesen");
    Throws<UnauthorizedAccessException>(()=>Open(Sign(doc with {Issued=now.AddDays(-2),Expires=now.AddMinutes(-1)})),"Abgelaufenes Rollenprofil öffnet keine Sitzung");
    Throws<UnauthorizedAccessException>(()=>Open(Sign(doc with {Tables=[new("*",PeerPermission.Read)]})),"Keine impliziten Platzhalterrechte");
    var session=Open(signed);var data=new AuthorizedPeerData(journal,device,session);
    var baseline=Entries(journal).Count;
    Throws<UnauthorizedAccessException>(()=>data.Read("patients"),"Ohne explizites Leserecht keine Patientenansicht");
    Throws<UnauthorizedAccessException>(()=>data.Audit(),"Aggregatrolle verleiht kein Audit-Leserecht");
    Throws<UnauthorizedAccessException>(()=>data.Research(null,null,"","",""),"Aggregatrolle verleiht keine Einzelzeilen");
    Throws<UnauthorizedAccessException>(()=>data.ExportAggregate(),"Aggregat ansehen ist kein Exportrecht");
    Throws<UnauthorizedAccessException>(()=>data.Backup("not-a-backup.sqlite"),"Fachrolle verleiht keinen Sicherungszugriff");
    Check(data.AggregateView().Columns.Cast<DataColumn>().Select(c=>c.ColumnName)
        .SequenceEqual(new[]{"Zeitraum","Interventionen","Materialeinheiten"}),"Nur aggregierte Ausgabespalten");
    Check(Entries(journal).Count==baseline,"Abgewiesene Aktionen und reine Anzeige hinterlassen keine Fachänderung");
    var staffId=Id(new PeerModuleData(journal,device,"Fixture").Read("staff").Rows[0]);
    Throws<UnauthorizedAccessException>(()=>data.Save("tasks",null,0,Fields(("staff_id",N(staffId)))),
        "Zuordnung zu einer Tabelle ohne Leserecht ist nicht zulässig");
    data.Save("tasks",null,0,Fields(("title","DEMO Rollenbindung"),("day","2030-01-08"),("status","Offen"),("priority","Normal")));
    var row=data.Read("tasks").Rows.Cast<DataRow>().Single(r=>Equals(r["title"],"DEMO Rollenbindung"));
    Throws<UnauthorizedAccessException>(()=>data.Save("tasks",Id(row),Id(row,"rev"),Fields(("notes","Nicht erlaubt"))),"Anlegen verleiht kein Änderungsrecht");
    Throws<UnauthorizedAccessException>(()=>data.SaveBatch("tasks",[new(Id(row),Id(row,"rev"),new(){{"notes","Nicht erlaubt"}})]),"Masseneingabe kann Änderungsrecht nicht umgehen");
    Throws<UnauthorizedAccessException>(()=>data.Delete("tasks",Id(row),Id(row,"rev")),"Anlegen verleiht kein Löschrecht");
    var consent=data.Read("consents").Rows[0];
    Throws<UnauthorizedAccessException>(()=>data.Save("consents",Id(consent),Id(consent,"rev"),Fields(("status","Aufgeklärt"))),"Freigaberelevanter Aufklärungsstatus im Teilbetrieb blockiert");
    Check(new PeerModuleData(journal,device,"Fixture").Audit().Rows.Cast<DataRow>().Any(r=>Equals(r["actor"],sid)&&Equals(r["entity"],"tasks")),
        "Audit verwendet die signiert gebundene Windows-Identität");
    session.End();
    Throws<UnauthorizedAccessException>(()=>data.Read("tasks"),"Beendete Sitzung bricht auch direkte Fachaufrufe ab");
    var beforeRollback=Entries(journal).Count;
    var stoppedAtCommit=new PeerModuleData(journal,device,"Fixture",
        ()=>throw new UnauthorizedAccessException("Rolle unmittelbar vor dem Commit beendet."));
    Throws<UnauthorizedAccessException>(()=>stoppedAtCommit.Save("tasks",null,0,
       Fields(("title","DEMO gestoppter Commit"),("day","2030-01-08"),("status","Offen"),("priority","Normal"))),
       "Entzogene Berechtigung vor Commit lehnt Änderung ab");
    Check(Entries(journal).Count==beforeRollback&&!stoppedAtCommit.Read("tasks").Rows.Cast<DataRow>()
       .Any(r=>Equals(r["title"],"DEMO gestoppter Commit")),"Abbruch rollt Fachdaten und Audit gemeinsam zurück");
    var near=DateTimeOffset.UtcNow;
    var expiring=Open(Sign(doc with {Issued=near.AddMinutes(-1),Expires=near.AddSeconds(2)}));
    var expiredData=new AuthorizedPeerData(journal,device,expiring);
    Check(SpinWait.SpinUntil(()=>!expiring.IsActive,TimeSpan.FromSeconds(5)),"Eine bereits geöffnete Sitzung läuft automatisch ab");
    Throws<UnauthorizedAccessException>(()=>expiredData.Read("tasks"),"Nach Ablauf keine bereits erlaubte Tabelle mehr lesbar");
}
