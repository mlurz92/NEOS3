using Microsoft.Data.Sqlite;
using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Neos;
public enum Kind { Text, Number, Age, Date, Time, Link, Choice }
public sealed record Field(string Key,string Label,Kind Kind=Kind.Text,bool Optional=false,string Extra="");
public sealed record Sheet(string Label,string Table,Field[] Fields,string Sort);
public sealed record Mutation(Guid Key,string Hash);
public sealed class Conflict():Exception("Der Eintrag wurde inzwischen geändert. Neu laden und Änderung erneut prüfen.");
public static class Model {
 static Field T(string k,string l,bool optional=false)=>new(k,l,Kind.Text,optional);
 static Field N(string k,string l)=>new(k,l,Kind.Number);
 static Field D(string k,string l,bool optional=false)=>new(k,l,Kind.Date,optional);
 static Field U(string k,string l)=>new(k,l,Kind.Time);
 static Field L(string k,string l,string t,bool optional=false)=>new(k,l,Kind.Link,optional,t);
 static Field C(string k,string l,string opts)=>new(k,l,Kind.Choice,false,opts);
 static Sheet S(string label,string table,string sort,params Field[] f)=>new(label,table,f,sort);
 public static readonly Sheet[] Sheets=[
 S("Patienten","patients","name",T("code","Kürzel"),T("name","Name"),D("dob","Geburtsdatum"),C("sex","Geschlecht","w|m|divers|unbekannt")),
 S("Behandlungsfälle","cases","number",T("number","Fallnummer"),L("patient_id","Patient","patients"),L("ward_id","Station","wards",true)),
 S("Termine","appointments","day,start",D("day","Datum"),U("start","Beginn"),N("minutes","Min."),L("case_id","Fall","cases"),L("area_id","Arbeitsbereich","areas"),L("staff_id","Personal","staff",true),L("type_id","Untersuchung","types",true),C("status","Status","Geplant|Bestätigt|Laufend|Abgeschlossen|Abgesagt"),T("notes","Hinweis",true)),
 S("Aufklärungen","consents","day",D("day","Datum"),L("case_id","Fall","cases"),L("appointment_id","Termin","appointments",true),C("status","Status","Offen|Geplant|Aufgeklärt|Nicht möglich"),T("notes","Hinweis",true)),
 S("Interventionen","interventions","day DESC",D("day","Datum"),L("case_id","Fall","cases"),L("appointment_id","Termin","appointments",true),T("indication","Indikation"),C("anesthesia","Anästhesie","Nicht dokumentiert|Lokal|Sedierung|Allgemeinanästhesie"),T("outcome","Ergebnis",true)),
 S("Interventionsarten","intervention_types","intervention_id",L("intervention_id","Intervention","interventions"),L("type_id","Art","types")),
 S("Beteiligte","participation","intervention_id",L("intervention_id","Intervention","interventions"),L("staff_id","Personal","staff"),L("role_id","Rolle","roles")),
 S("Verwendete Materialien","materials","intervention_id",L("intervention_id","Intervention","interventions"),L("device_id","Produkt","devices"),T("size","Größe",true),T("lot","Charge",true),T("udi","UDI",true),N("quantity","Anzahl"),C("status","Status","Geplant|Verwendet|Implantiert")),
 S("Wochenplan","week_rows","position",D("monday","Woche"),N("position","Pos."),T("title","Tätigkeit"),T("mo","Montag",true),T("tu","Dienstag",true),T("we","Mittwoch",true),T("th","Donnerstag",true),T("fr","Freitag",true),T("sa","Samstag",true),T("su","Sonntag",true)),
 S("Wochenvorlagen","templates","name,position",T("name","Vorlage"),N("position","Pos."),T("title","Tätigkeit"),T("mo","Montag",true),T("tu","Dienstag",true),T("we","Mittwoch",true),T("th","Donnerstag",true),T("fr","Freitag",true),T("sa","Samstag",true),T("su","Sonntag",true)),
 S("Dienstplanung","shifts","day,start",D("day","Datum"),L("staff_id","Personal","staff"),C("type","Dienst","Tagdienst|Bereitschaft|Hintergrund|Abwesenheit"),U("start","Beginn"),U("end","Ende")),
 S("Aufgaben","tasks","day,priority",T("title","Aufgabe"),D("day","Fällig"),L("staff_id","Personal","staff",true),C("status","Status","Offen|In Arbeit|Erledigt"),C("priority","Priorität","Normal|Hoch|Niedrig"),T("notes","Hinweis",true)),
 S("Gespeicherte Abfragen","queries","name",T("name","Name"),D("after_day","Von",true),D("before_day","Bis",true),T("word","Suchwort",true),T("include_device","Device einschließen",true),T("exclude_device","Device ausschließen",true),
 new("age_min","Mindestalter",Kind.Age,true),new("age_max","Höchstalter",Kind.Age,true),
 L("study_type","Interventionsart","types",true),L("study_staff","Beteiligte Person","staff",true),L("study_role","Beteiligungsrolle","roles",true)),
 S("Arbeitsbereiche","areas","name",T("name","Bezeichnung")), S("Stationen","wards","name",T("name","Bezeichnung")),
 S("Personal","staff","name",T("name","Name")),S("Untersuchungsarten","types","name",T("name","Art")),S("Beteiligungsrollen","roles","name",T("name","Rolle")),
 S("Hersteller","makers","name",T("name","Hersteller")),S("Device-Kategorien","device_categories","name",T("name","Kategorie")),
 S("Device-Produkte","devices","name",T("name","Produktname"),L("maker_id","Hersteller","makers",true),L("category_id","Kategorie","device_categories",true),T("coating","Beschichtung",true),C("active","Aktiv","Ja|Nein"))];
 public static Sheet Get(string table)=>Sheets.Single(s=>s.Table==table);
}
public sealed class Store: IData {
 readonly string path, actor;
 readonly string? memoryConnection;
 public Store(string path,string actor) {this.path=Path.GetFullPath(path);this.actor=actor;}
 private Store(string source,string actor,bool memory) {
   path=source;this.actor=actor;
   memoryConnection=new SqliteConnectionStringBuilder{DataSource=source,Mode=SqliteOpenMode.Memory,
      Cache=SqliteCacheMode.Shared,ForeignKeys=true,Pooling=false,DefaultTimeout=5}.ToString();
 }
 public sealed class ProjectionWorkspace:IDisposable {
   readonly SqliteConnection anchor;
   public Store Data {get;}
   internal ProjectionWorkspace(Store data){
     Data=data;anchor=Data.Open();
     try{Data.Initialize();}catch{anchor.Dispose();throw;}
   }
   public SqliteConnection OpenConnection()=>Data.Open();
   public void Dispose()=>anchor.Dispose();
 }
 public static ProjectionWorkspace CreateProjection(string actor)=>new(new Store("neos-projection-"+Guid.NewGuid().ToString("N"),actor,true));
 SqliteConnection Open(string? other=null) {
   var c=new SqliteConnection(other is null&&memoryConnection is not null?memoryConnection:
      new SqliteConnectionStringBuilder{DataSource=other??path,ForeignKeys=true,Pooling=false,DefaultTimeout=5}.ToString());
   c.Open();return c;
 }
 static SqliteCommand Cmd(SqliteConnection c,string sql,SqliteTransaction? tx=null,params (string Name,object? Value)[] p) {
   var m=c.CreateCommand();m.Transaction=tx;m.CommandText=sql;
   foreach(var (n,v) in p)m.Parameters.AddWithValue(n,v??DBNull.Value);
   return m;
 }
 public void Initialize() {
   if(memoryConnection is null)Directory.CreateDirectory(Path.GetDirectoryName(path)!);
   using var c=Open();
   using(var wal=Cmd(c,"PRAGMA journal_mode=WAL;"))wal.ExecuteScalar();
   using var tx=c.BeginTransaction();
   using var pragma=Cmd(c,"PRAGMA user_version;",tx);
   var version=Convert.ToInt32(pragma.ExecuteScalar());
   if(version>3)throw new InvalidOperationException("Die Datenbank stammt aus einer neueren NEOS-Version.");
   void Apply(string file){
    var a=typeof(Store).Assembly;
    using var stream=a.GetManifestResourceStream(a.GetManifestResourceNames().Single(x=>x.EndsWith("."+file)))!;
    using var r=new StreamReader(stream);
    using var m=Cmd(c,r.ReadToEnd(),tx);m.ExecuteNonQuery();
   }
   if(version==0)Apply("Schema.sql");
   if(version<2)Apply("V2.sql");
   if(version<3)Apply("V3.sql");
   tx.Commit();
 }
 int? Previous(SqliteConnection c,SqliteTransaction tx,Mutation? m) {
   if(m is null)return null;
   using var command=Cmd(c,"SELECT request_hash,outcome FROM applied_operations WHERE actor=$a AND operation_id=$i",tx,("$a",actor),("$i",m.Key.ToString("D")));
   using var rr=command.ExecuteReader();
   if(!rr.Read())return null;
   if(rr.GetString(0)!=m.Hash)throw new Conflict();
   return rr.GetInt32(1);
 }
 void Done(SqliteConnection c,SqliteTransaction tx,Mutation? m,int outcome){
   if(m is null)return;
   using var command=Cmd(c,"INSERT INTO applied_operations VALUES ($a,$i,$h,$o,$t)",tx,("$a",actor),("$i",m.Key.ToString("D")),("$h",m.Hash),("$o",outcome),("$t",DateTimeOffset.UtcNow.ToString("O")));
   command.ExecuteNonQuery();
 }
 static string Day(DateOnly d)=>d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
 public void Save(string table,long? id,long expected,IReadOnlyDictionary<string,string?> fields)=>Save(table,id,expected,fields,null);
 public void Save(string table,long? id,long expected,IReadOnlyDictionary<string,string?> fields,Mutation? mutation) {
   using var c=Open();using var tx=c.BeginTransaction();
   if(Previous(c,tx,mutation) is not null)return;
   Change(c,tx,Model.Get(table),id,expected,fields);
   Done(c,tx,mutation,1);tx.Commit();
 }
 public int SaveBatch(string table,IReadOnlyList<BatchRow> rows)=>SaveBatch(table,rows,null);
 public int SaveBatch(string table,IReadOnlyList<BatchRow> rows,Mutation? mutation) {
   var sheet=Model.Get(table);
   if(rows.Count is <1 or >TableBatch.Limit||rows.Select(r=>r.Id).Distinct().Count()!=rows.Count)
    throw new ArgumentException("Ungültige Blockgröße oder doppelte Zeile.");
   var allowed=sheet.Fields.Where(TableBatch.PasterField).Select(f=>f.Key).ToHashSet(StringComparer.Ordinal);
   using var c=Open();using var tx=c.BeginTransaction();
   if(Previous(c,tx,mutation) is int prior)return prior;
   foreach(var row in rows) {
    if(row.Id<=0||row.Revision<=0||row.Values is null||row.Values.Count==0||row.Values.Keys.Any(k=>!allowed.Contains(k)))
     throw new ArgumentException("Ungültige oder nicht zugelassene Blockänderung.");
    string priorRow=Snapshot(c,tx,sheet,row.Id)??throw new Conflict();
    using var state=JsonDocument.Parse(priorRow);
    var root=state.RootElement;if(root.GetProperty("rev").GetInt64()!=row.Revision)throw new Conflict();
    var next=sheet.Fields.ToDictionary(f=>f.Key,f=>root.GetProperty(f.Key).ValueKind==JsonValueKind.Null?null:root.GetProperty(f.Key).ToString());
    foreach(var item in row.Values)next[item.Key]=item.Value;
    Change(c,tx,sheet,row.Id,row.Revision,next);
   }
   Done(c,tx,mutation,rows.Count);tx.Commit();return rows.Count;
 }
 static Dictionary<string,object?> ValidateRow(Sheet s,IReadOnlyDictionary<string,string?> fields) {
   var table=s.Table;var v=s.Fields.ToDictionary(x=>x.Key,x=>Validate(x,fields.GetValueOrDefault(x.Key)));
   if(table=="queries"&&v["age_min"] is long lo&&v["age_max"] is long hi&&lo>hi)
    throw new ArgumentException("Das Mindestalter liegt über dem Höchstalter.");
   if(table=="week_rows"&&DateOnly.ParseExact((string)v["monday"]!,"yyyy-MM-dd").DayOfWeek!=DayOfWeek.Monday)
     throw new ArgumentException("Eine Kalenderwoche muss an einem Montag beginnen.");
   if(table=="appointments"&&TimeOnly.ParseExact((string)v["start"]!,"HH:mm").ToTimeSpan().TotalMinutes+(long)v["minutes"]!>1440)
     throw new ArgumentException("Der Termin endet nach Mitternacht.");
   return v;
 }
 void Change(SqliteConnection c,SqliteTransaction tx,Sheet s,long? id,long expected,IReadOnlyDictionary<string,string?> fields) {
   var table=s.Table;var v=ValidateRow(s,fields);
   string? before=null;
   if(id is not null) {
     before=Snapshot(c,tx,s,id.Value);
     if(before is null)throw new Conflict();
     // Foreign keys whose labels are historical snapshots must not be re-pointed.
     var pins=table switch {"materials"=>new[]{"device_id","intervention_id"},"participation"=>new[]{"staff_id","role_id","intervention_id"},"intervention_types"=>new[]{"type_id","intervention_id"},_=>Array.Empty<string>()};
     using var old=JsonDocument.Parse(before);
     foreach(var key in pins)if(old.RootElement.GetProperty(key).GetInt64()!=(long)v[key]!)throw new InvalidOperationException("Historische Zuordnung ändern: Position löschen und neu erfassen.");
   }
   if((table=="interventions"||table=="consents")&&v["appointment_id"] is long aId){
     using var ap=Cmd(c,"SELECT case_id FROM appointments WHERE id=$id",tx,("$id",aId));
     if(ap.ExecuteScalar() is not long cid||cid!=(long)v["case_id"]!)throw new ArgumentException("Der Termin gehört zu einem anderen Fall.");
   }
   if(table=="appointments"&&id is not null&&before is not null) {
     using var old=JsonDocument.Parse(before);
     if(old.RootElement.GetProperty("case_id").GetInt64()!=(long)v["case_id"]!)throw new ArgumentException("Bei einem bestehenden Termin darf der zugehörige Fall nicht gewechselt werden.");
   }
   var p=v.Select(x=>("$"+x.Key,x.Value)).ToList();
   if(id is null){
     using var m=Cmd(c,$"INSERT INTO {s.Table} ({string.Join(',',v.Keys)}) VALUES ({string.Join(',',v.Keys.Select(k=>"$"+k))}) RETURNING id",tx,p.ToArray());
     id=(long)m.ExecuteScalar()!;
   }else{
     p.Add(("$id",id));p.Add(("$rev",expected));
     using var m=Cmd(c,$"UPDATE {s.Table} SET {string.Join(',',v.Keys.Select(k=>k+"=$"+k))},rev=rev+1 WHERE id=$id AND rev=$rev",tx,p.ToArray());
     if(m.ExecuteNonQuery()!=1)throw new Conflict();
   }
   Log(c,tx,before is null?"Angelegt":"Bearbeitet",table,id.Value,before,Snapshot(c,tx,s,id.Value));
 }
 static object? Validate(Field f,string? input) {
   string value=input?.Trim()??"";
   if(value==""){if(f.Optional)return null;throw new ArgumentException(f.Label+" fehlt.");}
   if(value.Length>4000)throw new ArgumentException(f.Label+" ist zu lang.");
   switch(f.Kind) {
    case Kind.Age:if(long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out long age)&&age is >=0 and <=130)return age;break;
    case Kind.Number:case Kind.Link:
     if(long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out long n)&&n>0)return n;break;
    case Kind.Date:
     if(DateOnly.TryParseExact(value,["yyyy-MM-dd","dd.MM.yyyy"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var d))
      return Day(d);break;
    case Kind.Time:
     if(TimeOnly.TryParseExact(value,["HH:mm","H:mm"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var t))
      return t.ToString("HH:mm",CultureInfo.InvariantCulture);break;
    case Kind.Choice:if(f.Extra.Split('|').Contains(value))return value;break;
    default:return value;
   }
   throw new ArgumentException(f.Label+" hat ein ungültiges Format.");
 }
 static string? Snapshot(SqliteConnection c,SqliteTransaction tx,Sheet s,long id) {
   using var command=Cmd(c,$"SELECT * FROM {s.Table} WHERE id=$id",tx,("$id",id));using var r=command.ExecuteReader();
   if(!r.Read())return null;
   var d=new Dictionary<string,object?>();for(int i=0;i<r.FieldCount;i++)d[r.GetName(i)]=r.IsDBNull(i)?null:r.GetValue(i);
   return JsonSerializer.Serialize(d);
 }
 void Log(SqliteConnection c,SqliteTransaction tx,string kind,string table,long id,string? old,string? now){
   using var m=Cmd(c,"INSERT INTO audit (at,actor,kind,entity,target,old_json,new_json) VALUES ($time,$actor,$kind,$table,$id,$old,$new)",tx,
    ("$time",DateTimeOffset.UtcNow.ToString("O")),("$actor",actor),("$kind",kind),("$table",table),("$id",id),("$old",old),("$new",now));m.ExecuteNonQuery();
 }
 public void Delete(string table,long id,long expected)=>Delete(table,id,expected,null);
 public void Delete(string table,long id,long expected,Mutation? mutation) {
   var s=Model.Get(table);using var c=Open();using var tx=c.BeginTransaction();
   if(Previous(c,tx,mutation) is not null)return;
   var before=Snapshot(c,tx,s,id);using var m=Cmd(c,$"DELETE FROM {s.Table} WHERE id=$i AND rev=$r",tx,("$i",id),("$r",expected));
   if(m.ExecuteNonQuery()!=1)throw new Conflict();Log(c,tx,"Gelöscht",table,id,before,null);Done(c,tx,mutation,1);tx.Commit();
 }
 static (string Sql,(string Name,object? Value)[] Args) ReadQuery(ReadKey key,bool minimal) {
   var s=Model.Get(key.Table);
   string? day=s.Fields.SingleOrDefault(f=>f.Key=="day"||f.Key=="monday")?.Key;
   string projection=minimal ? key.Table switch{
     "patients"=>"id,rev,code,name",
     "appointments"=>"id,rev,day,start,minutes,case_id,area_id,staff_id,type_id,status",
     "consents"=>"id,rev,case_id,appointment_id,day,status",
     _=>"*"
   } : "*";
   List<string> conditions=[];
   if(day is not null&&key.From.HasValue)conditions.Add(day+">=$from");
   if(day is not null&&key.To.HasValue)conditions.Add(day+"<=$to");
   var filter=conditions.Count>0?" WHERE "+string.Join(" AND ",conditions):"";
   return ($"SELECT {projection} FROM {s.Table}{filter} ORDER BY {s.Sort},id",[("$from",key.From.HasValue?Day(key.From.Value):null),("$to",key.To.HasValue?Day(key.To.Value):null)]);
 }
 public DataTable Read(string table,DateOnly? from=null,DateOnly? to=null)=>ReadSingle(new(table,from,to),false);
 public DataTable PlanningRead(string table,DateOnly? from=null,DateOnly? to=null)=>ReadSingle(new(table,from,to),true);
 DataTable ReadSingle(ReadKey key,bool minimal){
   var (sql,args)=ReadQuery(key,minimal);return Select(sql,args);
 }
 public ReadView[] Views(IEnumerable<ReadKey> keys,Func<string,bool> allow,bool minimal,Func<string,bool>? write=null) {
   using var c=Open();using var tx=c.BeginTransaction(deferred:true);
   List<ReadView> snap=[];
   foreach(var key in keys.Distinct()){
    if(!allow(key.Table)){snap.Add(new(key,null));continue;}
    var (sql,args)=ReadQuery(key,minimal);
    using var m=Cmd(c,sql,tx,args);using var rdr=m.ExecuteReader();
    var t=new DataTable();t.Load(rdr);snap.Add(new(key,GridWire.Pack(t),write?.Invoke(key.Table)==true));
   }
   tx.Commit();return snap.ToArray();
 }
 public static string Describe(string table,DataRow r)=>table switch {
   "cases"=>Convert.ToString(r["number"])!, "appointments"=>r["day"]+" "+r["start"],
   "interventions"=>r["day"]+" · "+r["indication"], "patients"=>r["code"]+" · "+r["name"], _=>Convert.ToString(r["name"])!};
 DataTable Select(string sql,params (string Name,object? Value)[] p) {using var c=Open();using var m=Cmd(c,sql,null,p);using var r=m.ExecuteReader();var t=new DataTable();t.Load(r);return t;}
 public DataTable Aggregate()=>Select("""
 SELECT substr(i.day,1,4) as 'Zeitraum',COUNT(*) as 'Interventionen',
 SUM(COALESCE((SELECT SUM(quantity) FROM materials m WHERE m.intervention_id=i.id AND m.status IN ('Verwendet','Implantiert')),0)) as 'Materialeinheiten'
 FROM interventions i GROUP BY substr(i.day,1,4) HAVING COUNT(*)>=5 ORDER BY 1
 """);
 public DataTable ExportAggregate(){
   using var c=Open();using var tx=c.BeginTransaction();
   var t=Aggregate();
   Log(c,tx,"Export erzeugt","Jahresaggregate",0,null,JsonSerializer.Serialize(new{rows=t.Rows.Count}));
   tx.Commit();return t;
 }
 public DataTable Audit()=>Select("SELECT at, actor, kind, entity, target FROM audit ORDER BY at DESC,id DESC LIMIT 300");
 public long Version(){using var c=Open();using var m=Cmd(c,"SELECT COALESCE(MAX(id),0) FROM audit WHERE kind<>'Export erzeugt'");return (long)m.ExecuteScalar()!;}
 public DataTable Overlaps(DateOnly date)=>Select("""
 SELECT a.id, b.id AS other, a.start, b.start AS other_start, a.area_id=b.area_id AS room,
 a.staff_id IS NOT NULL AND a.staff_id=b.staff_id AS person
 FROM appointments a JOIN appointments b ON b.day=a.day AND b.id>a.id
 WHERE a.day=$d AND a.status<>'Abgesagt' AND b.status<>'Abgesagt'
 AND (a.area_id=b.area_id OR (a.staff_id IS NOT NULL AND a.staff_id=b.staff_id))
 AND (unixepoch(a.day||'T'||a.start||':00')<unixepoch(b.day||'T'||b.start||':00')+b.minutes*60)
 AND (unixepoch(b.day||'T'||b.start||':00')<unixepoch(a.day||'T'||a.start||':00')+a.minutes*60)
 """,("$d",Day(date)));
 public DataTable Research(DateOnly? from,DateOnly? to,string word,string include,string exclude,StudyFilter? filter=null){
 filter??=new();
 if(from>to||filter.MinAge is <0 or >130||filter.MaxAge is <0 or >130||filter.MinAge>filter.MaxAge||filter.Type is <=0||filter.Staff is <=0||filter.Role is <=0)
  throw new ArgumentException("Ungültige Auswertungsgrenzen.");
 return Select("""
 WITH base AS (

 SELECT i.id AS 'Intervention',i.day AS 'Datum',
 CAST(strftime('%Y',i.day) AS INTEGER)-CAST(strftime('%Y',p.dob) AS INTEGER)
 -(strftime('%m-%d',i.day)<strftime('%m-%d',p.dob)) AS 'Alter',
 i.indication AS 'Indikation',i.anesthesia AS 'Anästhesie',
 COALESCE((SELECT SUM(m.quantity) FROM materials m WHERE m.intervention_id=i.id AND m.status IN ('Verwendet','Implantiert')),0) AS 'Devices'
 FROM interventions i JOIN cases c ON c.id=i.case_id JOIN patients p ON p.id=c.patient_id
 WHERE ($from IS NULL OR i.day >= $from) AND ($to IS NULL OR i.day <= $to)
 AND ($ty IS NULL OR EXISTS (SELECT 1 FROM intervention_types t WHERE t.intervention_id=i.id AND t.type_id=$ty))
 AND (($pe IS NULL AND $ro IS NULL) OR EXISTS (
  SELECT 1 FROM participation part WHERE part.intervention_id=i.id AND ($pe IS NULL OR part.staff_id=$pe) AND ($ro IS NULL OR part.role_id=$ro)))

 AND ($word='' OR instr(lower(i.indication),lower($word))>0 OR EXISTS (SELECT 1 FROM intervention_types t WHERE t.intervention_id=i.id AND instr(lower(t.type_label),lower($word))>0) OR EXISTS (SELECT 1 FROM materials m WHERE m.intervention_id=i.id AND instr(lower(m.device_label||' '||m.maker_label||' '||m.coating_label),lower($word))>0))
 AND ($inc='' OR EXISTS (SELECT 1 FROM materials m WHERE m.intervention_id=i.id AND m.status IN ('Verwendet','Implantiert') AND instr(lower(m.device_label),lower($inc))>0))
 AND ($exc='' OR NOT EXISTS (SELECT 1 FROM materials m WHERE m.intervention_id=i.id AND m.status IN ('Verwendet','Implantiert') AND instr(lower(m.device_label),lower($exc))>0))
 )
 SELECT * FROM base WHERE ($min IS NULL OR "Alter" >= $min) AND ($max IS NULL OR "Alter" <= $max)
 ORDER BY Datum DESC,Intervention
 """,("$from",from.HasValue?Day(from.Value):null),("$to",to.HasValue?Day(to.Value):null),("$word",word.Trim()),("$inc",include.Trim()),("$exc",exclude.Trim()),
 ("$min",filter.MinAge),("$max",filter.MaxAge),("$ty",filter.Type),("$pe",filter.Staff),("$ro",filter.Role));
 }

 public int CopyWeek(DateOnly date,string template)=>CopyWeek(date,template,null);
 public int CopyWeek(DateOnly date,string template,Mutation? mutation){
   if(date.DayOfWeek!=DayOfWeek.Monday)throw new ArgumentException("Montag wählen.");
   using var c=Open();using var tx=c.BeginTransaction();
   if(Previous(c,tx,mutation) is int prior)return prior;
   using var check=Cmd(c,"SELECT COUNT(*) FROM week_rows WHERE monday=$d",tx,("$d",Day(date)));
   if((long)check.ExecuteScalar()!>0)throw new InvalidOperationException("Für diese Woche sind bereits Einträge vorhanden. Nichts wurde überschrieben.");
   using var m=Cmd(c,"INSERT INTO week_rows (monday,position,title,mo,tu,we,th,fr,sa,su) SELECT $d,position,title,mo,tu,we,th,fr,sa,su FROM templates WHERE name=$n",tx,("$d",Day(date)),("$n",template));
   var count=m.ExecuteNonQuery();if(count==0)throw new ArgumentException("Vorlage nicht gefunden.");
   Log(c,tx,"Vorlage kopiert","week_rows",0,null,JsonSerializer.Serialize(new{date,template,count}));Done(c,tx,mutation,count);tx.Commit();return count;
 }
 public void Backup(string destination){
   destination=Path.GetFullPath(destination);
   using(var f=new FileStream(destination,FileMode.CreateNew,FileAccess.Write)){}
   try{using var source=Open();using var target=Open(destination);source.BackupDatabase(target);using var m=Cmd(target,"PRAGMA integrity_check");if(!Equals("ok",m.ExecuteScalar()))throw new IOException("Sicherung beschädigt.");}catch{File.Delete(destination);throw;}
 }
 public void Seed() {
   using var c=Open();using var tx=c.BeginTransaction();
   using var test=Cmd(c,"SELECT COUNT(*) FROM areas",tx);if((long)test.ExecuteScalar()!>0)return;
   string d=Day(DateOnly.FromDateTime(DateTime.Today));
   using var m=Cmd(c,"""
   INSERT INTO areas(name) VALUES ('DSA biplan'),('CT'),('MRT');
   INSERT INTO wards(name) VALUES ('DEMO A'),('DEMO B');
   INSERT INTO types(name) VALUES ('Diagnostische DSA'),('CT-Intervention'),('MRT');
   INSERT INTO staff(name) VALUES ('Testperson A'),('Testperson B');
   INSERT INTO roles(name) VALUES ('Erstoperateur'),('Assistenz');
   INSERT INTO patients(code,name,dob,sex) VALUES ('DEMO-001','Fiktiver Fall A','1980-02-20','unbekannt'),('DEMO-002','Fiktiver Fall B','1966-06-22','unbekannt');
   INSERT INTO cases(patient_id,number,ward_id) VALUES (1,'DEMO-FALL-A',1),(2,'DEMO-FALL-B',2);
   INSERT INTO appointments(day,start,minutes,case_id,area_id,staff_id,type_id,status,notes) VALUES ($d,'08:30',45,1,1,1,1,'Bestätigt','Synthetischer Termin'),($d,'10:00',60,2,2,2,2,'Geplant','Synthetischer Termin');
   INSERT INTO consents(case_id,appointment_id,day,status) VALUES (1,1,$d,'Aufgeklärt'),(2,2,$d,'Offen');
   INSERT INTO interventions(case_id,appointment_id,day,indication,anesthesia) VALUES (1,1,$d,'Synthetischer Datensatz','Lokal');
   INSERT INTO intervention_types(intervention_id,type_id) VALUES (1,1);
   INSERT INTO participation(intervention_id,staff_id,role_id) VALUES (1,1,1);
   INSERT INTO makers(name) VALUES ('DEMO Hersteller');
   INSERT INTO device_categories(name) VALUES ('DEMO Katheter');
   INSERT INTO devices(name,maker_id,category_id,coating) VALUES ('Musterkatheter',1,1,'DEMO');
   INSERT INTO materials(intervention_id,device_id,size,quantity,status) VALUES (1,1,'6 F',1,'Verwendet');
   INSERT INTO tasks(title,day,staff_id,status,priority) VALUES ('Fiktive Testliste prüfen',$d,1,'Offen','Normal');
   INSERT INTO templates(name,position,title,mo,tu,we,th,fr) VALUES ('Beispielwoche',1,'Frühbesprechung','08:00','08:00','08:00','08:00','08:00'),('Beispielwoche',2,'DSA biplan','08:30','08:30','08:30','08:30','08:30');
   """,tx,("$d",d));m.ExecuteNonQuery();Log(c,tx,"Fiktive Ausgangsdaten","demo",0,null,null);tx.Commit();
 }
 public static string Csv(DataTable data) {
   // Keep spreadsheet programs from interpreting exported text as formulas.
   static string Q(string? x){x??="";if(x.TrimStart().StartsWith('=')||x.TrimStart().StartsWith('+')||x.TrimStart().StartsWith('-')||x.TrimStart().StartsWith('@')||x.StartsWith('\t')||x.StartsWith('\r'))x="'"+x;return "\""+x.Replace("\"","\"\"")+"\"";}
   return string.Join("\r\n",new[]{string.Join(';',data.Columns.Cast<DataColumn>().Select(c=>Q(c.ColumnName)))}
    .Concat(data.Rows.Cast<DataRow>().Select(r=>string.Join(';',r.ItemArray.Select(o=>Q(Convert.ToString(o,CultureInfo.InvariantCulture)))))))+"\r\n";
 }
}
