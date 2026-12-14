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
}finally{Directory.Delete(folder,true);}
