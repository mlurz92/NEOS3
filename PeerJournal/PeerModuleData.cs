using System.Buffers.Binary;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Neos;
using Row=Neos.PeerJournal.LegacyMigration.LegacyRow;
using Cell=Neos.PeerJournal.LegacyMigration.Cell;
using Shape=Neos.PeerJournal.LegacyMigration.Shape;
using Manifest=Neos.PeerJournal.LegacyMigration.Manifest;

namespace Neos.PeerJournal;

/// <summary>Synthetic relational peer adapter. Holds only a disposable in-memory SQL projection;
/// authoritative mutations are signed and published once to the peer journal.</summary>
public sealed class PeerModuleData(Journal journal,ECDsa device,string actor,Action? beforeCommit=null,Func<PeerUserProof>? eventProof=null):IData {
    public long Revision()=>journal.CurrentSequence();
    public DataTable Read(string table,DateOnly? from=null,DateOnly? to=null)=>ReadOnly(s=>s.Read(table,from,to));
    public DataTable Audit()=>ReadOnly(s=>s.Audit());
    public DataTable Overlaps(DateOnly date)=>ReadOnly(s=>s.Overlaps(date));
    public DataTable Research(DateOnly? from,DateOnly? to,string word,string include,string exclude,StudyFilter? filter=null)
        =>ReadOnly(s=>s.Research(from,to,word,include,exclude,filter));
    public void Save(string table,long? id,long expected,IReadOnlyDictionary<string,string?> fields) {
        Model.Get(table);
        Change(table,s=>{s.Save(table,id,expected,fields);return true;});
    }
    public int SaveBatch(string table,IReadOnlyList<BatchRow> rows){
        Model.Get(table);
        return Change(table,s=>s.SaveBatch(table,rows));
    }
    public void Delete(string table,long id,long expected){
        Model.Get(table);
        Change(table,s=>{s.Delete(table,id,expected);return true;});
    }
    public int CopyWeek(DateOnly date,string template)=>Change("week_rows",s=>s.CopyWeek(date,template));
    internal void ValidateProjection(){using var projection=new Projection(journal,actor);}
    internal DataTable ReadAggregate()=>ReadOnly(s=>s.Aggregate());
    public DataTable ExportAggregate()=>Change("audit",s=>s.ExportAggregate());
    public void Backup(string destination)=>throw new InvalidOperationException("Die relationale Sicht ist kein vollständiges Peer-Backup.");

    private T ReadOnly<T>(Func<Store,T> read){
        using var view=new Projection(journal,actor);
        return read(view.Workspace.Data);
    }
    private T Change<T>(string table,Func<Store,T> mutate){
        using var view=new Projection(journal,actor);
        string[] tables=table=="audit"?["audit"]:[table,"audit"];
        var before=tables.ToDictionary(t=>t,view.Capture,StringComparer.Ordinal);
        var outcome=mutate(view.Workspace.Data);
        var afterwards=tables.ToDictionary(t=>t,view.Capture,StringComparer.Ordinal);
        // Allocate all new stable IDs before encoding a row with outgoing references.
        foreach(var t in tables)foreach(var id in afterwards[t].Keys.Except(before[t].Keys))
            view.ByNumber.Add((t,id),Guid.NewGuid());
        var edits=new List<RecordEdit>();
        foreach(var t in tables){
            foreach(var id in before[t].Keys.Except(afterwards[t].Keys)){
                Guid key=view.ByNumber[(t,id)];
                edits.Add(new(key,[view.HeadIds[key]],null));
            }
            foreach(var (id,values) in afterwards[t]){
                if(before[t].TryGetValue(id,out var previous)&&previous.SequenceEqual(values))continue;
                Guid key=view.ByNumber[(t,id)];
                var row=view.Extract(t,key,values);
                edits.Add(new(key,view.HeadIds.TryGetValue(key,out var head)?[head]:[],JsonSerializer.Serialize(row)));
            }
        }
        // The entire delta, including audit, enters one SQLite transaction in the journal,
        // never as several silently committed subsets.
        if(edits.Count>0)journal.PublishAt(device,view.Sequence,beforeCommit,eventProof?.Invoke(),edits.ToArray());
        return outcome;
    }

    private sealed class Projection:IDisposable {
        public readonly Store.ProjectionWorkspace Workspace;
        public readonly Dictionary<(string Table,long Id),Guid> ByNumber=new();
        public readonly Dictionary<Guid,string> HeadIds=new();
        private readonly Dictionary<Guid,(string Table,long Id)> byGuid=new();
        private readonly Dictionary<string,Shape> shapes=new(StringComparer.Ordinal);
        public long Sequence {get;}

        public Projection(Journal journal,string actor){
            var snapshot=journal.ReadSnapshot();
            Sequence=snapshot.Sequence;
            if(snapshot.Unsettled.Pending!=0||snapshot.Unsettled.Quarantined!=0)
                throw new InvalidDataException("Peer-Datenstand enthält wartende oder quarantänisierte Vorgänge.");
            var bootstrap=Bootstrap(journal.Network,snapshot.Genesis);
            var active=new List<Row>();
            bool markerPresent=false;
            foreach(var record in snapshot.Records){
                if(record.IsConflict)throw new JournalConflict();
                var head=record.Heads.SingleOrDefault();
                if(head?.Value is null)continue;
                if(record.RecordId==bootstrap.MarkerId){
                    if(!string.Equals(head.Value,bootstrap.MarkerJson,StringComparison.Ordinal))
                        throw new InvalidDataException("Initialmanifest stimmt nicht mit dem überprüften Stand überein.");
                    markerPresent=true;
                    continue;
                }
                var item=Parse(rowJson:head.Value,record.RecordId);
                active.Add(item);
                HeadIds.Add(record.RecordId,head.Operation);
            }
            if(!markerPresent)throw new InvalidDataException("Verifiziertes Manifest fehlt im aktuellen Peer-Stand.");

            Workspace=Store.CreateProjection(actor);
            try{
                using var connection=Workspace.OpenConnection();
                foreach(string t in LegacyMigration.Tables(connection,null))shapes.Add(t,LegacyMigration.Describe(connection,null,t));
                foreach(var row in active){
                    if(!shapes.TryGetValue(row.Table,out var shape))throw new InvalidDataException("Unbekannte Fachtabelle im Peer-Stand.");
                    if(UsesNumericId(shape)){
                        long numeric=Numeric(row.Id);
                        if(!ByNumber.TryAdd((row.Table,numeric),row.Id))
                            throw new InvalidDataException("Lokale Projektions-ID kollidiert.");
                        byGuid.Add(row.Id,(row.Table,numeric));
                    }
                }
                using var tx=connection.BeginTransaction();
                Execute(connection,tx,"PRAGMA defer_foreign_keys=ON;");
                // Rebuilding a projection must not replace the historical labels supplied
                // by the journal. Re-enable the trusted schema triggers before local edits.
                var triggers=new List<(string Name,string Sql)>();
                using(var query=connection.CreateCommand()){
                    query.Transaction=tx;
                    query.CommandText="SELECT name,sql FROM sqlite_schema WHERE type='trigger' ORDER BY name;";
                    using var r=query.ExecuteReader();
                    while(r.Read())triggers.Add((r.GetString(0),r.GetString(1)));
                }
                foreach(var trigger in triggers)Execute(connection,tx,"DROP TRIGGER "+LegacyMigration.Quote(trigger.Name)+";");
                foreach(var row in active)Insert(connection,tx,row,bootstrap.Schema);
                foreach(var trigger in triggers)Execute(connection,tx,trigger.Sql);
                tx.Commit();
            }catch{Workspace.Dispose();throw;}
        }

        public Dictionary<long,object[]> Capture(string table){
            var shape=shapes[table];
            if(!UsesNumericId(shape))throw new InvalidDataException("Keine veränderbare lokale Projektionstabelle.");
            using var c=Workspace.OpenConnection();
            using var cmd=c.CreateCommand();
            cmd.CommandText="SELECT "+string.Join(",",shape.Columns.Select(k=>LegacyMigration.Quote(k.Name)))+
                " FROM "+LegacyMigration.Quote(table)+" ORDER BY id;";
            using var r=cmd.ExecuteReader();
            var index=Array.FindIndex(shape.Columns,x=>x.Name=="id");
            var result=new Dictionary<long,object[]>();
            while(r.Read()){
                var values=new object[r.FieldCount];
                r.GetValues(values);
                result.Add(r.GetInt64(index),values);
            }
            return result;
        }

        public Row Extract(string table,Guid record,object[] values){
            var shape=shapes[table];
            var cells=new Cell[values.Length];
            for(int i=0;i<values.Length;i++){
                var column=shape.Columns[i];
                var parent=shape.Links.GetValueOrDefault(column.Name);
                var value=values[i];
                if(value is DBNull)cells[i]=new(column.Name,null,null,null,parent);
                else if(value is long id){
                    Guid? parentId=parent is null?null:ByNumber[(parent,id)];
                    if(table=="audit"&&column.Name=="target"&&
                        values[Array.FindIndex(shape.Columns,c=>c.Name=="entity")] is string entity&&
                        ByNumber.TryGetValue((entity,id),out var affected)){
                        parent=entity;parentId=affected;
                    }
                    cells[i]=new(column.Name,id,null,parentId,parent);
                }else if(value is string text)cells[i]=new(column.Name,null,text,null,null);
                else throw new InvalidDataException("Nicht unterstützter Datentyp in Fachänderung.");
            }
            return new(record,table,cells);
        }

        private void Insert(SqliteConnection connection,SqliteTransaction tx,Row row,int bootstrapVersion) {
            var shape=shapes[row.Table];
            var values=row.Cells.ToDictionary(c=>c.Name,StringComparer.Ordinal);
            if(values.Keys.Any(n=>!shape.Columns.Any(c=>c.Name==n)))
                throw new InvalidDataException("Unbekannte Fachspalte in der Peer-Replik.");
            using var insert=connection.CreateCommand();insert.Transaction=tx;
            insert.CommandText="INSERT INTO "+LegacyMigration.Quote(row.Table)+" ("+
                string.Join(",",shape.Columns.Select(x=>LegacyMigration.Quote(x.Name)))+
                ") VALUES ("+string.Join(",",shape.Columns.Select((_,i)=>"$v"+i))+");";
            for(int i=0;i<shape.Columns.Length;i++){
                var spec=shape.Columns[i];object? value=null;
                if(!values.TryGetValue(spec.Name,out var cell)){
                    if(bootstrapVersion==3||row.Table!="queries"||
                       spec.Name is not ("age_min" or "age_max" or "study_type" or "study_staff" or "study_role"))
                        throw new InvalidDataException("Fachspalte fehlt in der Peer-Replik.");
                }else{
                    var parent=shape.Links.GetValueOrDefault(spec.Name);
                    bool auditReference=row.Table=="audit"&&spec.Name=="target"&&cell.Reference.HasValue;
                    if(auditReference){
                        parent=values.GetValueOrDefault("entity")?.Text;
                        if(parent is null||!shapes.TryGetValue(parent,out var parentShape)||!UsesNumericId(parentShape))
                            throw new InvalidDataException("Historische Audit-Referenz ist ungültig.");
                    }
                    if(!string.Equals(parent,cell.ParentTable,StringComparison.Ordinal)||
                       cell.Text is not null&&(spec.Type!="TEXT"||cell.Number is not null||cell.Reference is not null)||
                       cell.Number.HasValue&&spec.Type!="INTEGER"||
                       cell.Reference.HasValue!=(parent is not null&&cell.Number.HasValue))
                        throw new InvalidDataException("Typ oder Fachbezug in Peer-Replik ist ungültig.");
                    if(spec.Name=="id"&&UsesNumericId(shape)){
                        if(!cell.Number.HasValue)throw new InvalidDataException("Quellzeile ohne Nummer.");
                        value=byGuid[row.Id].Id;
                    }else if(auditReference){
                        value=Numeric(cell.Reference!.Value);
                    }else if(parent is not null&&cell.Reference is Guid target){
                        if(!byGuid.TryGetValue(target,out var linked)||linked.Table!=parent)
                            throw new InvalidDataException("Fachbezug zeigt auf fehlenden, gelöschten oder falschen Datensatz.");
                        value=linked.Id;
                    }else value=cell.Text is not null?(object)cell.Text:cell.Number;
                }
                insert.Parameters.AddWithValue("$v"+i,value??DBNull.Value);
            }
            insert.ExecuteNonQuery();
        }

        private static bool UsesNumericId(Shape shape)=>shape.Columns.Any(x=>x.Key==1&&x.Name=="id"&&x.Type=="INTEGER");
        private static long Numeric(Guid id)=>checked((long)(BinaryPrimitives.ReadUInt64BigEndian(
            SHA256.HashData(id.ToByteArray(bigEndian:true)))&0x3FFF_FFFF_FFFF_FFFFUL)+1);
        private static void Execute(SqliteConnection c,SqliteTransaction tx,string sql){
            using var cmd=c.CreateCommand();cmd.Transaction=tx;cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        public void Dispose()=>Workspace.Dispose();
    }

    private sealed record VerifiedBootstrap(int Schema,Guid MarkerId,string MarkerJson);
    private static VerifiedBootstrap Bootstrap(Guid network,ChangeSet[] genesis){
        Manifest? marker=null;Guid markerId=Guid.Empty;string? markerJson=null;
        var rows=new Dictionary<Guid,Row>();
        foreach(var op in genesis)foreach(var edit in op.Edits){
            if(edit.Value is null)throw new InvalidDataException("Leerer Datensatz in der Initialübernahme.");
            using var item=JsonDocument.Parse(edit.Value);
            if(item.RootElement.TryGetProperty("Type",out var type)&&type.ValueKind==JsonValueKind.String&&
                type.GetString()=="legacy-bootstrap-v1"){
                if(marker is not null)throw new InvalidDataException("Mehrere Initialmanifeste. Kein stiller Vorrang.");
                marker=JsonSerializer.Deserialize<Manifest>(edit.Value);
                markerId=edit.RecordId;markerJson=edit.Value;
            }else if(!rows.TryAdd(edit.RecordId,Parse(edit.Value,edit.RecordId))){
                throw new InvalidDataException("Doppelter Datensatz in der Initialübernahme.");
            }
        }
        if(marker is null||marker.Network!=network||marker.Schema is <1 or >3||marker.Source==Guid.Empty||
           markerId!=LegacyMigration.ReferenceId(marker.Source,"$import","manifest")||marker.Rows!=rows.Count||
           rows.Count==0||markerJson is null)
            throw new InvalidDataException("Initialübernahme unvollständig oder fremdes Netz.");
        using var expected=LegacyMigration.Expected(marker.Schema);
        var inventory=new List<LegacyMigration.TableInventory>();
        var ordered=new List<Row>();
        foreach(string table in LegacyMigration.Tables(expected,null)){
            var shape=LegacyMigration.Describe(expected,null,table);
            var group=rows.Values.Where(x=>x.Table==table).ToList();
            var keys=shape.Columns.Where(c=>c.Key>0).OrderBy(c=>c.Key).ToArray();
            foreach(var row in group){
                if(!row.Cells.Select(c=>c.Name).SequenceEqual(shape.Columns.Select(c=>c.Name)))
                    throw new InvalidDataException("Fachspalten im Initialbestand stimmen nicht mit dem Ursprungsschema überein.");
                var key=keys is [{Name:"id"}]?Number(row,"id").ToString(CultureInfo.InvariantCulture):
                    JsonSerializer.Serialize(keys.Select(c=>Text(row,c.Name)).ToArray());
                if(row.Id!=LegacyMigration.ReferenceId(marker.Source,table,key))
                    throw new InvalidDataException("Quell-ID der Fachzeile ist inkonsistent.");
            }
            group.Sort((x,y)=>{
                foreach(var k in keys){
                    int cmp=k.Type=="INTEGER"?Number(x,k.Name).CompareTo(Number(y,k.Name)):
                        Encoding.UTF8.GetBytes(Text(x,k.Name)).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(Text(y,k.Name)));
                    if(cmp!=0)return cmp;
                }
                return 0;
            });
            inventory.Add(new(table,group.Count,group.Sum(x=>x.Cells.Count(c=>c.Reference.HasValue))));
            ordered.AddRange(group);
        }
        if(ordered.Count!=rows.Count)throw new InvalidDataException("Unbekannte Tabelle im Initialbestand.");
        var image=new LegacyMigration.Image(network,marker.Source,marker.Schema,inventory.ToArray(),ordered.ToArray());
        byte[] raw=JsonSerializer.SerializeToUtf8Bytes(image);
        try{
            if(!string.Equals(Protocol.Hash(raw),marker.Digest,StringComparison.Ordinal))
                throw new InvalidDataException("Prüfsumme des Initialbestands stimmt nicht.");
        }finally{CryptographicOperations.ZeroMemory(raw);}
        return new(marker.Schema,markerId,markerJson);

        static long Number(Row r,string field)=>r.Cells.Single(c=>c.Name==field).Number??throw new InvalidDataException("Quellschlüssel fehlt.");
        static string Text(Row r,string field)=>r.Cells.Single(c=>c.Name==field).Text??throw new InvalidDataException("Quellschlüssel fehlt.");
    }

    private static Row Parse(string rowJson,Guid record) {
        var row=JsonSerializer.Deserialize<Row>(rowJson)??throw new InvalidDataException("Fachzeile fehlt im Peer-Journal.");
        if(row.Id!=record||row.Cells is not {Length:>0}||string.IsNullOrWhiteSpace(row.Table))
            throw new InvalidDataException("Identität oder Inhalt der Fachzeile stimmt nicht.");
        return row;
    }
}
