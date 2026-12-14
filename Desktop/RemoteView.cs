using System.Data;
using Neos;

namespace Neos.Desktop;

// Prepared away from the dispatcher. Painting a LAN view never blocks on a socket.
internal sealed class RemoteView(LanStore transport):IData {
 internal sealed record Snapshot(Dictionary<ReadKey,DataTable?> Tables,HashSet<string> Writable,DataTable? Overlaps,DataTable? Research);
 Snapshot state=new(new(),new(),null,null);
 public static Snapshot Load(LanStore peer,ReadKey[] keys,DateOnly? day,bool research){
  var read=keys.Length==0?Array.Empty<ReadView>():peer.FetchViews(keys);
  var table=read.ToDictionary(v=>v.Key,v=>v.Payload?.Unpack());
  return new Snapshot(table,read.Where(v=>v.MayWrite).Select(v=>v.Key.Table).ToHashSet(),day.HasValue?peer.Overlaps(day.Value):null,research?peer.Research(null,null,"","",""):null);
 }
 public void Set(Snapshot snap)=>state=snap;
 public bool MayWrite(string table)=>state.Writable.Contains(table);
 public bool Denied(string table,DateOnly? from=null,DateOnly? to=null)=>state.Tables.TryGetValue(new(table,from,to),out var t)&&t is null;
 public DataTable Read(string table,DateOnly? from=null,DateOnly? to=null) {
  if(!state.Tables.TryGetValue(new(table,from,to),out var t))throw new InvalidOperationException("Ansicht wurde noch nicht vom Testserver geladen.");
  if(t is null){
   var empty=new DataTable();empty.Columns.Add("id",typeof(long));empty.Columns.Add("rev",typeof(long));
   foreach(var f in Model.Get(table).Fields)empty.Columns.Add(f.Key,typeof(object));
   return empty;
  }
  return t.Copy();
 }
 public DataTable Overlaps(DateOnly date)=>state.Overlaps?.Copy()??new DataTable();
 public DataTable Research(DateOnly? from,DateOnly? to,string word,string include,string exclude,StudyFilter? filter=null)=>state.Research?.Copy()??throw new InvalidOperationException("Es ist keine Auswertung geladen.");
 public void Save(string table,long? id,long expected,IReadOnlyDictionary<string,string?> fields)=>transport.Save(table,id,expected,fields);
 public int SaveBatch(string table,IReadOnlyList<BatchRow> rows)=>transport.SaveBatch(table,rows);
 public void Delete(string table,long id,long expected)=>transport.Delete(table,id,expected);
 public DataTable Audit()=>transport.Audit();
 public DataTable ExportAggregate()=>transport.ExportAggregate();
 public int CopyWeek(DateOnly date,string template)=>transport.CopyWeek(date,template);
 public void Backup(string destination)=>transport.Backup(destination);
}
