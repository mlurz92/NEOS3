using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Neos.PeerJournal;
using Neos;

if(args is not ["encrypted"] and not ["standard"])
    throw new ArgumentException("Expected encrypted or standard.");
bool encrypted=args[0]=="encrypted";
string root=Path.Combine(Path.GetTempPath(),"neos3-protected-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
using var identity=ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var relay=ECDsa.Create(ECCurve.NamedCurves.nistP256);
Guid network=Guid.NewGuid();
DeviceGrant[] grants=[new(identity.ExportSubjectPublicKeyInfo(),true,true,true),new(relay.ExportSubjectPublicKeyInfo(),true,true)];
byte[] key=RandomNumberGenerator.GetBytes(32);
string At(string name)=>Path.Combine(root,name);
try {
  if(!encrypted){
   string absent=At("must-stay-absent.sqlite");
   Expect<PlatformNotSupportedException>(()=>Journal.OpenEncrypted(absent,network,grants,key),
       "Standard-SQLite kann geschützten Start nicht vortäuschen");
   Check(!File.Exists(absent)&&!File.Exists(absent+"-wal"),"Fehlende Engine legt keine Klartextdatenbank an");
   return;
  }
  string missing=At("candidate-missing.sqlite");
  Expect<SqliteException>(()=>Journal.OpenEncrypted(missing,network,grants,key,requireExisting:true),
      "Geschützter Regelstart erzeugt kein neues Journal");
  Check(!File.Exists(missing),"Fehlende Replik bleibt unverändert");
  var empty=At("empty.sqlite");File.WriteAllBytes(empty,[]);
  Expect<InvalidDataException>(()=>Journal.OpenEncrypted(empty,network,grants,key,requireExisting:true),
      "Vorhandene leere Datei wird nicht als bereitgestelltes Journal initialisiert");
  Check(new FileInfo(empty).Length==0,"Leere Datei bleibt unverändert");
  var path=At("active.sqlite");
  var row=Guid.NewGuid();
  const string marker="DEMO_PLAINTEXT_MUST_NOT_BE_VISIBLE_872005";
  const string later="DEMO_PLAINTEXT_WAL_PAGE_912744";
  using(var active=Journal.OpenEncrypted(path,network,grants,key)){
   active.Publish(identity,new RecordEdit(row,[],marker));
   Check(active.Inspect(row).Heads.Single().Value==marker,"Geschütztes Journal schreibt und liest mit dem lokalen Schlüssel");
   var db=File.ReadAllBytes(path);
   Check(!db.AsSpan().StartsWith("SQLite format 3\0"u8)&&!Contains(db,marker),
       "Datenbankheader und synthetischer Fachtext stehen nicht im Klartext");
   var builder=new SqliteConnectionStringBuilder{DataSource=path,Password="x'"+Convert.ToHexString(key)+"'",Pooling=false};
   using(var watcher=new SqliteConnection(builder.ToString())){
    watcher.Open();
    using var pinned=watcher.BeginTransaction(deferred:true);
    using var read=watcher.CreateCommand();read.Transaction=pinned;read.CommandText="SELECT count(*) FROM heads;";
    _=read.ExecuteScalar();
    active.Publish(identity,new RecordEdit(row,[active.Inspect(row).Heads.Single().Operation],later));
    // The writer is closed and the read transaction pins the fixture WAL. On
    // Windows the raw observer must also share write access with SQLite's handle.
    using var walFile=new FileStream(path+"-wal",FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
    var wal=new byte[checked((int)walFile.Length)];
    walFile.ReadExactly(wal);
    Check(wal.Length>32&&!Contains(wal,later)&&!Contains(wal,marker),"Aktives WAL enthält keine synthetischen Inhalte im Klartext");
    pinned.Commit();
   }
   Check(active.Inspect(row).Heads.Single().Value==later,"Neue geschützte Revision bestätigt");
  }
  string initialDigest=Digest(path);
  byte[] wrong=RandomNumberGenerator.GetBytes(32);
  try{
   Expect<SqliteException>(()=>Journal.OpenEncrypted(path,network,grants,wrong),
        "Falscher SQLCipher-Schlüssel verhindert den Start");
  }finally{CryptographicOperations.ZeroMemory(wrong);}
  Check(Digest(path)==initialDigest,"Falscher Schlüssel verändert die Datei nicht");
  Expect<SqliteException>(()=>new Journal(path,network,grants),
      "Unverschlüsselter Start kann geschützte Datei nicht lesen");
  using(var reopened=Journal.OpenEncrypted(path,network,grants,key))
   Check(reopened.Inspect(row).Heads.Single().Value==later,"Bestätigter Schreibstand nach Schließen und Wiederöffnen wieder lesbar");

  string clear=At("plain.sqlite");
  using(var plain=new Journal(clear,network,grants))plain.Publish(identity,new RecordEdit(row,[],marker));
  string plainDigest=Digest(clear);
  Expect<SqliteException>(()=>Journal.OpenEncrypted(clear,network,grants,key),
      "Bestehende Klartextdatei wird nicht still als verschlüsselt übernommen");
  Check(Digest(clear)==plainDigest,"Abgewiesener Altbestand wurde nicht umgeschrieben");

  string changed=At("damaged.sqlite");
  byte[] altered=File.ReadAllBytes(path);altered[55]^=0x40;File.WriteAllBytes(changed,altered);
  Expect<SqliteException>(()=>Journal.OpenEncrypted(changed,network,grants,key),
      "Beschädigte verschlüsselte erste Seite verhindert den Start");

  string replicaPath=At("replica.sqlite");byte[] replicaKey=RandomNumberGenerator.GetBytes(32);
  try{
   using var a=Journal.OpenEncrypted(path,network,grants,key);
   using var b=Journal.OpenEncrypted(replicaPath,network,grants,replicaKey);
   foreach(var change in a.Offer(0))b.Receive(change.Change);
   Check(b.Inspect(row).Heads.SequenceEqual(a.Inspect(row).Heads),
       "Replikation überträgt Ereignisse zwischen unterschiedlich verschlüsselten lokalen Journalen");
   Expect<SqliteException>(()=>Journal.OpenEncrypted(replicaPath,network,grants,key),
       "Datenbankschlüssel eines Geräts öffnet nicht die Replik einer anderen Instanz");
  }finally{CryptographicOperations.ZeroMemory(replicaKey);}

  if(!OperatingSystem.IsWindows()){
   string outside=At("redirect-destination");Directory.CreateDirectory(outside);
   Directory.CreateSymbolicLink(At("redirect"),outside);
   Expect<IOException>(()=>Journal.OpenEncrypted(Path.Combine(At("redirect"),"journal.sqlite"),network,grants,key),
      "Geschützter Journalpfad folgt keinem umgeleiteten Datenverzeichnis");
   Check(!File.Exists(Path.Combine(outside,"journal.sqlite")),"Pfadprüfung erfolgt vor dem Schreiben");
  }
  CheckRecovery();
  CheckOfflineWindow();
  if(OperatingSystem.IsWindows())CheckWindows();
}finally{CryptographicOperations.ZeroMemory(key);Directory.Delete(root,true);}

void CheckRecovery(){
    using var it=ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var security=ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var ia=it.ExportSubjectPublicKeyInfo();var sa=security.ExportSubjectPublicKeyInfo();
    var now=DateTimeOffset.UtcNow;
    const string sidA="S-1-5-21-99-88-77-11",sidB="S-1-5-21-99-88-77-22";
    string devA=Protocol.Identity(identity),devB=Protocol.Identity(relay);
    SignedPeerRole Sign<T>(T doc){
        byte[] raw=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(doc);
        return new(raw,it.SignData(raw,HashAlgorithmName.SHA256),security.SignData(raw,HashAlgorithmName.SHA256));
    }
    PeerRoleSession Role(string sid,string device)=>PeerRoleSession.Verify(Sign(new PeerRoleDocument(
        PeerRoleSession.SyntheticDomain,network,device,sid,1,now.AddMinutes(-2),now.AddHours(1),
        [new("tasks",PeerPermission.Read|PeerPermission.Create|PeerPermission.Update)],0)),ia,sa,network,device,sid,1);
    var oldDoc=new PeerSecurityDocument(PeerSecurityPolicy.Domain,network,1,[],now.AddMinutes(-3),now.AddHours(2));
    var policy=PeerSecurityPolicy.Verify(Sign(oldDoc),ia,sa,network);
    byte[] kA=RandomNumberGenerator.GetBytes(32),kB=RandomNumberGenerator.GetBytes(32),rec=RandomNumberGenerator.GetBytes(32),
        escrow=RandomNumberGenerator.GetBytes(32),escrow2=RandomNumberGenerator.GetBytes(32);
    try {
        var old=new Store(At("recovery-seed.sqlite"),"DEMO");
        old.Initialize();old.Seed();
        var plan=LegacyMigration.Inspect(At("recovery-seed.sqlite"),network,Guid.NewGuid());
        LegacyMigration.SaveIndependentArchive(At("recovery-seed.sqlite"),plan,At("recovery-seed.aes"),escrow);
        string archiveA=At("archive-A.neosbackup"),archiveB=At("archive-B.neosbackup"),recovered=At("combined.sqlite");
        var rsA=Role(sidA,devA);var rsB=Role(sidB,devB);
        Guid first,retired,bOnly;
        string firstEvent;
        using(var a=Journal.OpenEncrypted(At("recovery-a.sqlite"),network,grants,kA,securityPolicy:policy))
        using(var b=Journal.OpenEncrypted(At("recovery-b.sqlite"),network,grants,kB,securityPolicy:policy)){
            LegacyMigration.ApplyApprovedArchive(a,identity,plan,At("recovery-seed.aes"),escrow);
            foreach(var item in a.Offer(0,64))b.Receive(item.Change);
            var viewA=new AuthorizedPeerData(a,identity,rsA);var viewB=new AuthorizedPeerData(b,relay,rsB);
            viewA.Save("tasks",null,0,TaskFields("DEMO_RECOVERY_NEOS_FIRST"));
            var entry=a.Offer(0,64).Last().Change;
            first=RecordOf(entry);firstEvent=Convert.ToHexString(SHA256.HashData(entry.Body));
            // Pin a read transaction to force an uncheckpointed first-replica update.
            using var observer=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=At("recovery-a.sqlite"),Password="x'"+Convert.ToHexString(kA)+"'",Pooling=false}.ToString());
            observer.Open();using var pin=observer.BeginTransaction(deferred:true);using var q=observer.CreateCommand();
            q.Transaction=pin;q.CommandText="SELECT count(*) FROM ops;";_=q.ExecuteScalar();
            viewA.Save("tasks",null,0,TaskFields("DEMO_RECOVERY_NEOS_REVOKED"));
            retired=RecordOf(a.Offer(0,64).Last().Change);
            viewB.Save("tasks",null,0,TaskFields("DEMO_RECOVERY_NEOS_PEER_B"));
            bOnly=RecordOf(b.Offer(0,64).Last().Change);
            Check(File.Exists(At("recovery-a.sqlite-wal")),"Wiederherstellungsfixture enthält bestätigte Änderungen in aktivem WAL");
            a.CreatePeerBackup(archiveA,escrow);
            b.CreatePeerBackup(archiveB,escrow2);
            Expect<IOException>(()=>a.CreatePeerBackup(archiveA,escrow),"Bestehende Peer-Sicherung wird nicht überschrieben");
        }
        Check(!Contains(File.ReadAllBytes(archiveA),"DEMO_RECOVERY_NEOS")&&!Contains(File.ReadAllBytes(archiveB),"DEMO_RECOVERY_NEOS"),
            "Peer-Backups enthalten keine synthetischen Inhalte im Klartext");
        var latest=PeerSecurityPolicy.Verify(Sign(oldDoc with {Epoch=2,Revocations=[new(sidA,devA,1,[firstEvent])]}),ia,sa,network);
        var summary=Journal.RestorePeerBackups([new(archiveA,escrow),new(archiveB,escrow2)],recovered,network,grants,rec,latest);
        Check(summary.Sources==2&&summary.Quarantined==1&&summary.Pending==0,
            "Zwei Quelldateien werden zusammengeführt; widerrufener Vorgang bleibt in Quarantäne");
        string newerArchive=At("archive-current.neosbackup");
        using(var combined=Journal.OpenEncrypted(recovered,network,grants,rec,requireExisting:true,securityPolicy:latest)){
            Check(combined.Inspect(first).Heads.Single().Operation==firstEvent&&combined.Inspect(bOnly).Heads.Length==1&&
                combined.Inspect(retired).Heads.Length==0,"Restore erhält bestätigten Altstand und exklusive Gegenstellenänderung, aber keinen widerrufenen Fachstand");
            combined.CreatePeerBackup(newerArchive,escrow);
        }
        string secondRestore=At("recovered-once-more.sqlite");
        var restoredTwice=Journal.RestorePeerBackups([new(newerArchive,escrow)],secondRestore,network,grants,rec,latest);
        Check(restoredTwice.Operations==summary.Operations&&restoredTwice.Quarantined==summary.Quarantined,
            "Ein erneutes Backup protokolliert die Quarantäne vollständig, auch ohne Export in den Fachstand");
        Expect<UnauthorizedAccessException>(()=>Journal.RestorePeerBackups([new(newerArchive,escrow)],
            At("no-undo.sqlite"),network,grants,rec,policy),"Archiv mit neuerer Widerrufsregel kann nicht unter älterer Regel restauriert werden");
        Check(!File.Exists(At("no-undo.sqlite")),"Nicht autorisierter Richtlinienrücksprung veröffentlicht keine Replik");
        var rejoin=At("rejoin.sqlite");
        var recoveredOld=Journal.RestorePeerBackups([new(archiveA,escrow),new(archiveB,escrow2)],rejoin,network,grants,rec,policy);
        Check(recoveredOld.Pending==0&&recoveredOld.Quarantined==0,"Geprüfte unumstrittene Testreplik kann wieder anknüpfen");
        using(var offline=Journal.OpenEncrypted(rejoin,network,grants,rec,requireExisting:true,securityPolicy:policy))
        using(var remaining=Journal.OpenEncrypted(At("recovery-b.sqlite"),network,grants,kB,requireExisting:true,securityPolicy:policy)){
            new AuthorizedPeerData(remaining,relay,rsB).Save("tasks",null,0,TaskFields("DEMO_RECOVERY_NACH_SICHERUNG"));
            var afterBackup=remaining.Offer(0,64).Last().Change;
            var id=RecordOf(afterBackup);
            Check(offline.Inspect(id).Heads.Length==0&&offline.Receive(afterBackup).State==Receipt.Applied&&
                offline.Receive(afterBackup).AlreadyPresent&&offline.Inspect(id).Heads.Length==1,
                "Weitere Änderung eines verbliebenen Peers wird nach Restore genau einmal übernommen");
        }
        Expect<UnauthorizedAccessException>(()=>Journal.OpenEncrypted(recovered,network,grants,rec,requireExisting:true,securityPolicy:policy),
            "Das wiederhergestellte Journal startet nicht unter der älteren Richtlinie");
        var pristine=Digest(recovered);
        Expect<IOException>(()=>Journal.RestorePeerBackups([new(archiveA,escrow)],recovered,network,grants,rec,latest),
            "Restore überschreibt keine vorhandene Replik");
        Check(pristine==Digest(recovered),"Vorhandene Zielreplik bleibt unverändert");
        string failed=At("not-published.sqlite");
        Expect<CryptographicException>(()=>Journal.RestorePeerBackups([new(archiveA,escrow2)],failed,network,grants,rec,latest),
            "Falscher Wiederherstellungsschlüssel öffnet keine Sicherung");
        byte[] truncated=File.ReadAllBytes(archiveB);File.WriteAllBytes(At("truncated.neosbackup"),truncated[..^10]);
        Expect<IOException>(()=>Journal.RestorePeerBackups([new(archiveA,escrow),new(At("truncated.neosbackup"),escrow2)],failed,network,grants,rec,latest),
            "Eine abgeschnittene zweite Sicherung verhindert die Veröffentlichung der gesamten Wiederherstellung");
        Check(!File.Exists(failed)&&!Directory.GetFiles(root,".neos-recover-*").Any(),
            "Abgebrochene Wiederherstellung hinterlässt keine neue Replik oder temporären Dateien");
    }finally{
        foreach(var value in new[]{kA,kB,rec,escrow,escrow2})CryptographicOperations.ZeroMemory(value);
    }
}
static Dictionary<string,string?> TaskFields(string title)=>new(){
    ["title"]=title,["day"]="2030-01-08",["status"]="Offen",["priority"]="Normal"
};
static Guid RecordOf(SignedChange change){
    var body=System.Text.Json.JsonSerializer.Deserialize<ChangeSet>(change.Body)!;
    foreach(var edit in body.Edits){
        if(edit.Value is null)continue;
        using var row=System.Text.Json.JsonDocument.Parse(edit.Value);
        if(row.RootElement.GetProperty("Table").GetString()=="tasks")return edit.RecordId;
    }
    throw new InvalidOperationException("Aufgabenänderung fehlt.");
}

void CheckOfflineWindow(){
    var clock=new FixtureClock(new DateTimeOffset(2030,1,1,8,0,0,TimeSpan.Zero));
    PeerFreshnessReceipt? persisted=null;
    var policy=new string('A',64);var device=Protocol.Identity(identity);
    PeerOfflineGuard Make(string tag,FixtureClock time,PeerFreshnessReceipt? previous)
      =>new(network,device,tag,time,previous,x=>persisted=x);
    var gate=Make(policy,clock,null);
    Expect<UnauthorizedAccessException>(gate.Demand,"Erststart ohne bestätigten Peer-Abgleich erlaubt keinen Fachzugriff");
    LocalPeerRuntime.Round Round(LocalPeerRuntime.Contact contact,DateTimeOffset? at=null,int quarantine=0)=>
      new(at??clock.GetUtcNow(),new(0,quarantine),[new(new string('F',64),contact,4)]);
    gate.Observe(Round(LocalPeerRuntime.Contact.Rejected));
    gate.Observe(Round(LocalPeerRuntime.Contact.HorizonReached,quarantine:1));
    Expect<UnauthorizedAccessException>(gate.Demand,"Abgewiesener oder quarantänisierter Peer bestätigt keine Frische");
    var receipt=Round(LocalPeerRuntime.Contact.HorizonReached);
    gate.Observe(receipt);gate.Demand();
    Check(persisted is not null,"Nur ein überprüfter und konsistenter Peer-Abgleich startet die Frist");
    clock.Advance(TimeSpan.FromHours(71));
    gate.Observe(receipt);gate.Checkpoint();gate.Demand();
    gate=Make(policy,clock,persisted);
    gate.Demand();
    clock.Advance(TimeSpan.FromHours(1));
    Expect<UnauthorizedAccessException>(gate.Demand,"Neustart und wiederholtes Lesen alter Bestätigung verlängern 72 Stunden nicht");
    gate.Observe(Round(LocalPeerRuntime.Contact.HorizonReached));gate.Demand();
    Check(persisted!.VerifiedUtc==clock.GetUtcNow(),"Ein neuer verifizierter Peer-Abgleich erneuert die 72-Stunden-Frist");
    Expect<UnauthorizedAccessException>(Make(new string('B',64),clock,persisted).Demand,"Andere Richtlinie übernimmt keine alte Peer-Bestätigung");
    clock.MoveWall(TimeSpan.FromHours(-2));
    Expect<UnauthorizedAccessException>(gate.Demand,"Laufende Sitzung sperrt rückwärts gestellte Uhr");
    Expect<UnauthorizedAccessException>(Make(policy,clock,persisted).Demand,"Geschützter Hochwasserstand sperrt Uhr-Rücksprung nach Start");
}
[SupportedOSPlatform("windows")]
void CheckWindows(){
    if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
    string wrap=At("dpapi.key");
    WindowsPeerKey.Generate(wrap,network);
    byte[] protectedKey=WindowsPeerKey.Read(wrap,network);
    try{
       Check(protectedKey.Length==32&&!Contains(File.ReadAllBytes(wrap),Convert.ToHexString(protectedKey)),
           "Windows-Schlüssel ist an das Benutzerprofil gebunden und nicht als Hex-Klartext abgelegt");
       Check(File.ReadAllBytes(wrap).AsSpan().IndexOf(protectedKey)<0,
           "Windows-Schlüssel liegt auch nicht als rohe Bytes in der Datei");
       Expect<CryptographicException>(()=>{if(OperatingSystem.IsWindows())WindowsPeerKey.Read(wrap,Guid.NewGuid());},
           "DPAPI-Umschlag wird in einem anderen Peer-Netz verweigert");
       string peer=At("dpapi.sqlite");
       using(var n=Journal.OpenEncrypted(peer,network,grants,protectedKey))
          n.Publish(identity,new RecordEdit(Guid.NewGuid(),[],"DEMO DPAPI"));
       byte[] renewed=WindowsPeerKey.Read(wrap,network);
       try{
           using var next=Journal.OpenEncrypted(peer,network,grants,renewed);
           Check(next.Offer(0).Count==1,"Windows-Umschlag öffnet dasselbe verschlüsselte Journal erneut");
       }finally{CryptographicOperations.ZeroMemory(renewed);}
       Expect<IOException>(()=>{if(OperatingSystem.IsWindows())WindowsPeerKey.Generate(wrap,network);},"Schlüsselbereitstellung überschreibt keine bestehende Identität");
       var damaged=File.ReadAllBytes(wrap);damaged[^1]^=1;File.WriteAllBytes(At("wrong-dpapi.key"),damaged);
       Expect<CryptographicException>(()=>{if(OperatingSystem.IsWindows())WindowsPeerKey.Read(At("wrong-dpapi.key"),network);},
           "Manipulierter Windows-Schlüsselumschlag bleibt gesperrt");
    }finally{CryptographicOperations.ZeroMemory(protectedKey);}
}
static bool Contains(byte[] data,string text)=>data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text))>=0;
static string Digest(string path){using var s=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(s));}
static void Check(bool good,string label){if(!good)throw new InvalidOperationException(label);Console.WriteLine("OK "+label);}
static void Expect<T>(Action action,string label) where T:Exception{
    try{action();}catch(T){Console.WriteLine("OK "+label);return;}
    throw new InvalidOperationException(label);
}

sealed class FixtureClock(DateTimeOffset utc):TimeProvider{
    private DateTimeOffset time=utc;
    private long ticks;
    public override DateTimeOffset GetUtcNow()=>time;
    public override long GetTimestamp()=>ticks;
    public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
    public void Advance(TimeSpan span){time+=span;ticks+=span.Ticks;}
    public void MoveWall(TimeSpan span)=>time+=span;
}
