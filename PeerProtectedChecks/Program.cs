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
  if(OperatingSystem.IsWindows())CheckWindows();
}finally{CryptographicOperations.ZeroMemory(key);Directory.Delete(root,true);}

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
