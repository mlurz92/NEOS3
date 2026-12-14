using System.Text;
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
 Must(upgraded.Read("patients").Rows[0]["code"].ToString()=="DEMO-MIG","Migration Version 1 zu 3 erhält bestehende Demo-Datensätze");
 var prior=b.Read("appointments").Rows[0];var next=Values(Model.Get("appointments"),prior);next["notes"]="NEUE ÄNDERUNG";
 var consistent=a.Views([new("patients"),new("appointments")],t=>{
  if(t=="appointments")b.Save("appointments",(long)prior["id"],(long)prior["rev"],next);
  return true;
 },false);
 Must(consistent[1].Payload!.Rows.All(r=>!r.Contains("NEUE ÄNDERUNG"))&&b.Read("appointments").Rows[0]["notes"].ToString()=="NEUE ÄNDERUNG","Lesesnapshot bleibt über parallelen Schreibzugriff konsistent");
 var apSheet=Model.Get("appointments");
 var existing= a.Read("appointments").Rows[0];
 var before=existing["status"].ToString();
 Must(GridDraft.Capture(apSheet,existing,"status",before)==null,"Unveränderte Zelle löst kein erneutes Speichern aus");
 var change=GridDraft.Capture(apSheet,existing,"status",before=="Laufend"?"Geplant":"Laufend")!;
 Must(change.Id is >0&&change.Revision==Convert.ToInt64(existing["rev"])&&existing["status"].ToString()==before,"Zelländerung bewahrt bestätigte Anzeige und ursprüngliche Revision");
 var editable=new DataTable();foreach(var f in apSheet.Fields)editable.Columns.Add(f.Key,typeof(object));
 editable.Columns.Add("id",typeof(long));editable.Columns.Add("rev",typeof(long));
 var blank=editable.NewRow();blank["id"]=0L;blank["rev"]=0L;editable.Rows.Add(blank);
 Must(GridDraft.Capture(apSheet,blank,"start","09:55")==null,"Unvollständige Einfügezeile sendet keinen Schreibauftrag");
 foreach(var (f,v) in GridDraft.Values(apSheet,existing))if(v is not null)blank[f]=v;
 Must(GridDraft.Capture(apSheet,blank,"start","09:55") is { Id:null },"Vollständige Einfügezeile erzeugt nur Anlageauftrag");
 Must(PlanningCalendar.Move(new(2026,12,30),"Woche",1)==new DateOnly(2027,1,6),"Wochennavigation springt sieben Tage über Jahreswechsel");
 Must(PlanningCalendar.Move(new(2027,1,31),"Monat",1)==new DateOnly(2027,2,28),"Monatsnavigation behandelt unterschiedliche Monatslängen");
 Must(PlanningCalendar.HolidayLeipzig(new(2027,3,26))=="Karfreitag"&&PlanningCalendar.HolidayLeipzig(new(2027,11,17))=="Buß- und Bettag"&&PlanningCalendar.HolidayLeipzig(new(2027,3,28)) is null,"Ostertermine und Leipziger Feiertage");
 var fives=PlanningCalendar.Filter(a.Read("appointments"),a.Read("cases"),a.Read("patients"),new("FIKTIVER FALL A",1,"",1,1,1));
 Must(fives.Rows.Count>=1&&fives.Rows.Cast<DataRow>().All(row=>Convert.ToInt64(row["case_id"])==1),"Suchbegriffe und fünf Planungsfilter kombinierbar");
 Must(PlanningCalendar.Filter(a.Read("appointments"),a.Read("cases"),a.Read("patients"),new("Fiktiver",2,"",1,1,1)).Rows.Count==0,"Nicht passende Klinikfilter werden nicht ignoriert");
 var clinical=a.Research(now,now,"","Muster","",new StudyFilter(age,age,1,1,1));
 Must(clinical.Rows.Count==1,"Alters-, Device-, Typ- und Beteiligungsfilter bestehen im selben Ergebnis");
 Must(a.Research(now,now,"","","",new StudyFilter(age+1,null)).Rows.Count==0,"Altersgrenze filtert am Interventionsdatum");
 a.Save("participation",null,0,new Dictionary<string,string?>{{"intervention_id","1"},{"staff_id","2"},{"role_id","2"}});
 Must(a.Research(now,now,"","","",new StudyFilter(null,null,1,1,2)).Rows.Count==0,"Person und Rolle müssen zur gleichen Beteiligung gehören");
 Must(a.Research(now,now,"","","",new StudyFilter(null,null,1,2,2)).Rows.Count==1,"Passende Rolle der zweiten Person gefunden");
 Reject<ArgumentException>(()=>a.Research(now,now,"","","",new StudyFilter(75,63)),"Widersprüchliche Altersgrenzen abgewiesen");
 a.Save("queries",null,0,new Dictionary<string,string?>{{"name","DEMO Fachfilter"},{"age_min","0"},{"age_max","100"},{"study_type","1"},{"study_staff","2"},{"study_role","2"}});
 Must(Convert.ToInt64(a.Read("queries").Rows[0]["age_min"])==0&&Convert.ToInt64(a.Read("queries").Rows[0]["study_role"])==2,"Fachfilter einschließlich Alter null Jahre werden dauerhaft gespeichert");
 var demoExport=new DataTable();
 demoExport.Columns.Add("Zeitraum",typeof(string));demoExport.Columns.Add("Interventionen",typeof(long));demoExport.Columns.Add("Materialeinheiten",typeof(long));
 for(int y=2000;y<2036;y++)demoExport.Rows.Add(y.ToString(CultureInfo.InvariantCulture),5L,14L);
 var sample=Environment.GetEnvironmentVariable("NEOS_CHECK_EXPORT_DIR");
 foreach(var (fmt,ext,sig) in new[]{(ExportFormat.Excel,"xlsx","PK"),(ExportFormat.Pdf,"pdf","%PDF"),(ExportFormat.Csv,"csv","")}) {
  using var m=new MemoryStream();TabularExports.Write(m,demoExport,fmt);
  Must(Encoding.Latin1.GetString(m.ToArray()).StartsWith(sig),$"{fmt} Dateisignatur");
  if(fmt==ExportFormat.Excel){
   m.Position=0;using var z=new System.IO.Compression.ZipArchive(m);
   using var input=z.GetEntry("xl/worksheets/sheet1.xml")!.Open();
   var xml=System.Xml.Linq.XDocument.Load(input);var ns=xml.Root!.Name.Namespace;
   Must(xml.Descendants(ns+"row").Count()==37&&!xml.Descendants(ns+"f").Any(),"XLSX hat numerische Daten, keine Formeln und enthält alle Zeilen");
  }
  if(fmt==ExportFormat.Pdf)Must(Encoding.Latin1.GetString(m.ToArray()).Contains("/Count 2"),"PDF paginiert 36 Datenzeilen ohne Abschneiden");
  if(sample is not null){Directory.CreateDirectory(sample);TabularExports.WriteNew(Path.Combine(sample,"NEOS-Test-Jahresaggregate."+ext),demoExport,fmt);}
 }
 var invalid=demoExport.Clone();invalid.Rows.Add("2027",4L,9L);
 Reject<InvalidDataException>(()=>TabularExports.Write(Stream.Null,invalid,ExportFormat.Excel),"Export verweigert Kleingruppen auch im Dateiformat");
 var raw=demoExport.Copy();raw.Columns.Add("Indikation");Reject<InvalidDataException>(()=>TabularExports.Write(Stream.Null,raw,ExportFormat.Pdf),"Export verweigert Tabellen mit nicht autorisierten Zusatzspalten");
 var used=Path.Combine(folder,"protected.csv");File.WriteAllText(used,"Original");
 Reject<IOException>(()=>TabularExports.WriteNew(used,demoExport,ExportFormat.Csv),"Export überschreibt keine vorhandene Datei");
 var tab=Model.Get("appointments");
 var planned=a.Read("appointments").Rows.Cast<DataRow>().Take(2).ToArray();
 char qt=(char)34;var clip=TableBatch.Parse($"{qt}Notiz a\tb{qt}\t5\r\n{qt}Zeile 1\nZeile 2{qt}\t8\r\n");
 Must(clip.Count==2&&clip[0][0]=="Notiz a\tb"&&clip[1][0].Contains('\n'),"TSV-Import erhält zitierte Tabs und Zeilenumbrüche");
 Reject<ArgumentException>(()=>TableBatch.Parse("A\tB\nC"),"Nicht rechteckiger Einfügeblock abgewiesen");
 var paste=TableBatch.Plan(tab,planned,[tab.Fields.Single(f=>f.Key=="notes")],"DEMO Block A\nDEMO Block B");
 Must(a.SaveBatch("appointments",paste.Apply)==2,"Mehrzellen-Block transaktional gespeichert");
 Must(a.SaveBatch("appointments",paste.Undo)==2,"Bestätigter Block revisionsgebunden rückgängig");
 Must(EqualNotes(planned,a.Read("appointments")),"Rücknahme stellt frühere bestätigte Werte wieder her");
 bool EqualNotes(DataRow[] memory,DataTable current)=>memory.All(r=>Equals(r["notes"],current.Rows.Cast<DataRow>().Single(x=>Equals(r["id"],x["id"]))["notes"]));
 var beforeBatch=a.Read("appointments").Rows.Cast<DataRow>().Take(2).ToArray();
 var pendingBatch=TableBatch.Plan(tab,beforeBatch,[tab.Fields.Single(f=>f.Key=="notes")],"DEMO X\nDEMO Y");
 var invalidBatch=new[]{pendingBatch.Apply[0],pendingBatch.Apply[1] with {Revision=pendingBatch.Apply[1].Revision-1}};
 Reject<Conflict>(()=>a.SaveBatch("appointments",invalidBatch),"Veraltete Zeile weist gesamten Block ab");
 Must(EqualNotes(beforeBatch,a.Read("appointments")),"Konflikt lässt auch vorhergehende Zeile unverändert");
 Reject<ArgumentException>(()=>TableBatch.Plan(tab,beforeBatch,[tab.Fields.Single(f=>f.Key=="case_id")],"23"),"Block kann keinen Patientenfall umhängen");
 MemoryStream Package(string file=""){
  var stream=new MemoryStream();
  using(var zip=new System.IO.Compression.ZipArchive(stream,System.IO.Compression.ZipArchiveMode.Create,leaveOpen:true)){
   foreach(string item in new[]{"NEOS.exe","NEOS.runtimeconfig.json",file}.Where(x=>x!="")){
    using var w=new StreamWriter(zip.CreateEntry(item).Open());w.Write("DEMO "+item);
   }
  }
  stream.Position=0;return stream;
 }
 string Digest(MemoryStream stream)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream.ToArray()));
 var appRoot=Path.Combine(folder,"Programs","NEOS3");var appState=Path.Combine(folder,"NEOS3","State");Directory.CreateDirectory(appState);
 File.WriteAllText(Path.Combine(appState,"sentinel.txt"),"Testdaten bleiben");
 using var pack=Package();string oldApp=UserInstall.Apply(appRoot,"0.3.0",pack,Digest(pack));
 string newApp=UserInstall.Apply(appRoot,"0.4.0",pack,Digest(pack));
 Must(File.Exists(oldApp)&&File.Exists(newApp)&&File.ReadAllText(Path.Combine(appRoot,"current.txt")).Trim()=="0.4.0","Installierter Vorgänger bleibt erhalten und neue Version wird aktiviert");
 Must(File.ReadAllText(Path.Combine(appState,"sentinel.txt"))=="Testdaten bleiben","Update berührt das getrennte Testdatenverzeichnis nicht");
 Must(UserInstall.IsInstalled(Path.GetDirectoryName(newApp)!,appRoot),"Installierte App erkennt getrennten Installationspfad");
 Reject<InvalidOperationException>(()=>UserInstall.Apply(appRoot,"0.3.0",pack,Digest(pack)),"Unbeabsichtigtes Downgrade verhindert");
 using var malformed=Package("../leak.txt");
 Reject<InvalidDataException>(()=>UserInstall.Apply(appRoot,"0.5.0",malformed,Digest(malformed)),"Ungültiger ZIP-Pfad abgewiesen");
 Must(File.ReadAllText(Path.Combine(appRoot,"current.txt")).Trim()=="0.4.0","Fehlerhafte Installation lässt bisherige Version aktiv");
 Reject<InvalidDataException>(()=>UserInstall.Apply(appRoot,"0.5.0",pack,new string('0',64)),"Manipuliertes Setup-Paket abgewiesen");
}finally{Directory.Delete(folder,true);}
