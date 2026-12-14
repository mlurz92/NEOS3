using Neos;
using System.Data;
using System.Globalization;
static void Must(bool result,string what){if(!result)throw new Exception(what);Console.WriteLine("OK "+what);}
static void Reject<T>(Action action,string what) where T:Exception{try{action();}catch(T){Must(true,what);return;}throw new Exception(what+" wurde nicht abgelehnt");}
static Dictionary<string,string?> Values(Sheet s,DataRow r)=>s.Fields.ToDictionary(f=>f.Key,f=>r.IsNull(f.Key)?null:Convert.ToString(r[f.Key],CultureInfo.InvariantCulture));
var folder=Path.Combine(Path.GetTempPath(),"neos-check-"+Guid.NewGuid());
Directory.CreateDirectory(folder);
try{
 var a=new Store(Path.Combine(folder,"test.sqlite"),"DEMO-A");var b=new Store(Path.Combine(folder,"test.sqlite"),"DEMO-B");a.Initialize();a.Seed();b.Initialize();b.Seed();
 var now=DateOnly.FromDateTime(DateTime.Today);var mon=now.AddDays(-((int)now.DayOfWeek+6)%7);
 Must(a.Read("patients").Rows.Count==2,"Fiktive Stammdaten genau einmal");
 Must(b.Read("appointments",now,now).Rows.Count==2,"Zwei Termine für heute");
 var ap=a.Read("appointments").Rows[0];var model=Model.Get("appointments");
 var orig=Values(model,ap);var id=(long)ap["id"];var rev=(long)ap["rev"];
 var newer=new Dictionary<string,string?>(orig){{"unused","ignored"}};
 newer["status"]="Laufend";a.Save("appointments",id,rev,newer);
 Reject<Conflict>(()=>b.Save("appointments",id,rev,orig),"Gleichzeitige Änderung überschreibt nichts");
 Must(b.Read("appointments").Rows[0]["status"].ToString()=="Laufend","Revision nach Neustart sichtbar");
 orig["case_id"]="99999";Reject<ArgumentException>(()=>a.Save("appointments",id,rev+1,orig),"Kein nachträglicher Fallwechsel");
 var duplicate=Values(model,ap);duplicate["start"]="08:40";a.Save("appointments",null,0,duplicate);
 Must(a.Overlaps(now).Rows.Count==1,"Arbeitsbereichs- und Personalkonflikt nur einmal");
 Reject<Microsoft.Data.Sqlite.SqliteException>(()=>a.Delete("patients",1,1),"Fremdschlüssel schützen referenzierte Patienten");
 Reject<ArgumentException>(()=>a.Save("consents",null,0,new Dictionary<string,string?>{{"case_id","2"},{"appointment_id","1"},{"day",now.ToString("yyyy-MM-dd")},{"status","Offen"}}),"Aufklärungsfall muss zum Termin passen");
 Must(a.CopyWeek(mon,"Beispielwoche")==2,"Wochenplan je Montag kopiert");
 Reject<InvalidOperationException>(()=>b.CopyWeek(mon,"Beispielwoche"),"Vorhandene Woche bleibt unverändert");
 Must(b.Read("week_rows",mon,mon).Rows.Count==2,"Zweiter Benutzer liest gespeicherte Woche");
 var x=new Dictionary<string,string?>{{"intervention_id","1"},{"device_id","1"},{"quantity","2"},{"status","Implantiert"}};
 a.Save("materials",null,0,x);
 var report=a.Research(now,now,"","Muster","");Must(report.Rows.Count==1&&Convert.ToInt64(report.Rows[0]["Devices"])==3,"Device-Menge ohne Interventions-Doppelzählung");
 var device=a.Read("devices").Rows[0];var dv=Values(Model.Get("devices"),device);dv["name"]="Umbenannter Katheter";a.Save("devices",1,(long)device["rev"],dv);
 Must(a.Research(now,now,"","Muster","").Rows.Count==1,"Historische Device-Namen bleiben erhalten");
 Must(a.Research(now,now,"","","Muster").Rows.Count==0,"Ausschlussfilter");
 var age=now.Year-1980-(now<new DateOnly(now.Year,2,20)?1:0);
 Must(Convert.ToInt32(report.Rows[0]["Alter"])==age,"Alter zum Interventionsdatum");
 var csv=new DataTable();csv.Columns.Add("X");csv.Rows.Add(" =HYPERLINK()");Must(Store.Csv(csv).Contains("' =HYPERLINK()"),"CSV-Formelinjektion neutralisiert");
 var backup=Path.Combine(folder,"backup.sqlite");a.Backup(backup);var recovered=new Store(backup,"DEMO");recovered.Initialize();Must(recovered.Read("week_rows").Rows.Count==2,"Sicherung lesbar und vollständig");
 Reject<IOException>(()=>a.Backup(backup),"Vorhandene Sicherung nicht überschrieben");
 Must(a.Audit().Rows.Count>=5,"Änderung und Sicherungsstand nachvollziehbar");
 var keys=System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
 var encrypted=Path.Combine(folder,"encrypted.neosbak");var decoded=Path.Combine(folder,"recovery.sqlite");
 EncryptedBackup.Create(a,folder,encrypted,keys);
 EncryptedBackup.RestoreForVerification(encrypted,decoded,keys);
 Must(new Store(decoded,"DEMO-CHECK").Read("patients").Rows.Count==2,"Verschlüsselte Sicherung: erfolgreiche Testwiederherstellung");
 var buffer=File.ReadAllBytes(encrypted);buffer[^1]^=1;var bad=Path.Combine(folder,"manipuliert.neosbak");File.WriteAllBytes(bad,buffer);
 var rejected=Path.Combine(folder,"rejected.sqlite");
 Reject<System.Security.Cryptography.CryptographicException>(()=>EncryptedBackup.RestoreForVerification(bad,rejected,keys),"Manipulierte Sicherung abgewiesen");
 Must(!File.Exists(rejected),"Fehlgeschlagener Restore veröffentlicht keine Datei");
 Reject<System.Security.Cryptography.CryptographicException>(()=>EncryptedBackup.RestoreForVerification(encrypted,rejected,new byte[32]),"Separater richtiger Wiederherstellungsschlüssel ist erforderlich");
 Reject<IOException>(()=>EncryptedBackup.RestoreForVerification(encrypted,decoded,keys),"Vorhandene Datenbank wird nicht überschrieben");
 var aggregate=a.Aggregate();Must(aggregate.Columns.Count==3&&aggregate.Rows.Count==0,"Kleine Fallzahl nicht offengelegt");
 var snapshot=a.Views([new("patients"),new("interventions")],t=>t=="patients",true);
 Must(snapshot[0].Payload?.Columns.Contains("dob")==false&&snapshot[1].Payload is null,"Geburtsdaten und Interventionen nicht im schmalen Lesesnapshot");
 var migrate=Path.Combine(folder,"legacy.sqlite");
 using(var c=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+migrate+";Pooling=False")){
  c.Open();using var command=c.CreateCommand();
  var assembly=typeof(Store).Assembly;using var stream=assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(n=>n.EndsWith(".Schema.sql")))!;
  using var read=new StreamReader(stream);command.CommandText=read.ReadToEnd()+" INSERT INTO patients(code,name,dob,sex) VALUES ('DEMO-MIG','Fiktive Migration','1980-01-01','unbekannt');";command.ExecuteNonQuery();
 }
 var upgraded=new Store(migrate,"DEMO-Migration");upgraded.Initialize();upgraded.Initialize();
 Must(upgraded.Read("patients").Rows[0]["code"].ToString()=="DEMO-MIG","Migration Version 1 zu 2 erhält bestehende Demo-Datensätze");
 var prior=b.Read("appointments").Rows[0];var next=Values(Model.Get("appointments"),prior);next["notes"]="NEUE ÄNDERUNG";
 var consistent=a.Views([new("patients"),new("appointments")],t=>{
  if(t=="appointments")b.Save("appointments",(long)prior["id"],(long)prior["rev"],next);
  return true;
 },false);
 Must(consistent[1].Payload!.Rows.All(r=>!r.Contains("NEUE ÄNDERUNG"))&&b.Read("appointments").Rows[0]["notes"].ToString()=="NEUE ÄNDERUNG","Lesesnapshot bleibt über parallelen Schreibzugriff konsistent");
}finally{Directory.Delete(folder,true);}
