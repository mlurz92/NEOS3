using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Neos.PeerJournal;

// Isolated, bounded SQLite migration proof. No integration with live NEOS or an automatic import path.
public static class LegacyMigration {
    const int MaxRows=4096,MaxImage=16*1024*1024,MaxRow=8192,Tag=16,Nonce=12;
    static ReadOnlySpan<byte> Magic=>"NEOS-MIG01"u8;
    public sealed record TableInventory(string Table,int Rows,int Links);
    public sealed record Preview(Guid Network,Guid Source,int Schema,string Digest,TableInventory[] Tables);
    internal sealed record Cell(string Name,long? Number,string? Text,Guid? Reference,string? ParentTable);
    internal sealed record LegacyRow(Guid Id,string Table,Cell[] Cells);
    internal sealed record Image(Guid Network,Guid Source,int Schema,TableInventory[] Tables,LegacyRow[] Rows);
    internal sealed record Column(string Name,string Type,bool NotNull,int Key);
    internal sealed record Shape(Column[] Columns,Dictionary<string,string> Links);
    internal sealed record Manifest(string Type,Guid Network,Guid Source,int Schema,int Rows,string Digest);

    public static Preview Inspect(string source,Guid network,Guid sourceNamespace) {
        var image=ReadSource(source,network,sourceNamespace);
        var raw=Encode(image);
        try{return PreviewFor(image,raw);}finally{CryptographicOperations.ZeroMemory(raw);}
    }

    public static void SaveIndependentArchive(string source,Preview approved,string archive,ReadOnlySpan<byte> key) {
        Key(key);
        string target=Path.GetFullPath(archive), origin=Path.GetFullPath(source);
        if(string.Equals(target,origin,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal)||
           File.Exists(target))throw new IOException("Ziel oder Quelle existiert bereits; nichts wird überschrieben.");
        var image=ReadSource(source,approved.Network,approved.Source);
        var plaintext=Encode(image);
        string stage=Path.Combine(Path.GetDirectoryName(target)!,".neos-migration-"+Guid.NewGuid().ToString("N")+".part");
        try {
            CheckApproved(approved,image,plaintext);
            var nonce=RandomNumberGenerator.GetBytes(Nonce);
            byte[] encrypted=new byte[plaintext.Length], tag=new byte[Tag];
            using(var gcm=new AesGcm(key,Tag))gcm.Encrypt(nonce,plaintext,encrypted,tag,Magic);
            FileStreamOptions options=new(){Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None};
            if(!OperatingSystem.IsWindows())options.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
            using(var file=new FileStream(stage,options)){
                file.Write(Magic);file.Write(nonce);file.Write(tag);file.Write(encrypted);file.Flush(flushToDisk:true);
            }
            File.Move(stage,target,overwrite:false);
        }finally{
            CryptographicOperations.ZeroMemory(plaintext);File.Delete(stage);
        }
    }

    public static bool ApplyApprovedArchive(Journal target,ECDsa device,Preview approved,string archive,ReadOnlySpan<byte> key) {
        if(target.Network!=approved.Network)throw new InvalidDataException("Übernahme gehört zu einem anderen Netz.");
        byte[] raw=OpenArchive(archive,key);
        try{
            var image=JsonSerializer.Deserialize<Image>(raw)??throw new InvalidDataException("Migrationsbild fehlt.");
            CheckApproved(approved,image,raw);
            if(image.Rows is not {Length:>0 and <=MaxRows}||image.Rows.Select(r=>r.Id).Distinct().Count()!=image.Rows.Length)
                throw new InvalidDataException("Ungültiger Migrationsbestand.");
            var records=image.Rows.Select(r=>new RecordEdit(r.Id,[],JsonSerializer.Serialize(r))).ToArray();
            string marker=JsonSerializer.Serialize(new Manifest("legacy-bootstrap-v1",image.Network,image.Source,image.Schema,records.Length,approved.Digest));
            return target.ImportGenesis(device,ReferenceId(image.Source,"$import","manifest"),marker,records);
        }finally{CryptographicOperations.ZeroMemory(raw);}
    }

    // Namespaced deterministic database identifiers, explicitly not an authentication token.
    public static Guid ReferenceId(Guid sourceNamespace,string table,string key) {
        if(sourceNamespace==Guid.Empty)throw new ArgumentException("Quellnamensraum fehlt.");
        var id=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[]{sourceNamespace.ToString("N"),table,key}));
        id[6]=(byte)((id[6]&15)|0x80);
        id[8]=(byte)((id[8]&63)|0x80);
        return new Guid(id.AsSpan(0,16),bigEndian:true);
    }

    private static Image ReadSource(string source,Guid network,Guid sourceNamespace) {
        if(network==Guid.Empty||sourceNamespace==Guid.Empty)throw new ArgumentException("Netz- oder Quellnamensraum fehlt.");
        string path=Path.GetFullPath(source);
        if(!File.Exists(path))throw new FileNotFoundException("Quellbestand fehlt.");
        using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,
            ForeignKeys=true,Pooling=false,DefaultTimeout=5}.ToString());
        c.Open();
        using(var safe=Command(c,null,"PRAGMA query_only=ON; PRAGMA trusted_schema=OFF;"))safe.ExecuteNonQuery();
        using var tx=c.BeginTransaction(deferred:true);
        using var version=Command(c,tx,"PRAGMA user_version;");
        var schema=checked((int)(long)version.ExecuteScalar()!);
        if(schema is <1 or >3)throw new InvalidDataException("Unbekannte NEOS-Quellversion.");
        using var expected=Expected(schema);
        var names=Tables(c,tx);var expectedNames=Tables(expected,null);
        if(!names.SequenceEqual(expectedNames,StringComparer.Ordinal))throw new InvalidDataException("Tabellen fehlen oder sind in dieser Quellversion nicht vorgesehen.");
        using(var integrity=Command(c,tx,"PRAGMA quick_check;")){
            using var r=integrity.ExecuteReader();
            if(!r.Read()||r.GetString(0)!="ok"||r.Read())throw new InvalidDataException("Die Quellintegrität ist nicht bestätigt.");
        }
        var rows=new List<LegacyRow>();var inventory=new List<TableInventory>();
        var mapped=new Dictionary<(string Table,long OldId),Guid>();
        var refs=new List<(string Table,long OldId)>();
        foreach(string table in expectedNames){
            var known=Describe(expected,null,table);var actual=Describe(c,tx,table);
            if(!known.Columns.SequenceEqual(actual.Columns)||!known.Links.OrderBy(x=>x.Key,StringComparer.Ordinal)
                .SequenceEqual(actual.Links.OrderBy(x=>x.Key,StringComparer.Ordinal)))
                throw new InvalidDataException("Unerwartete Spalten oder Beziehungen: "+table);
            var keys=known.Columns.Where(x=>x.Key>0).OrderBy(x=>x.Key).ToArray();
            if(keys.Length==0)throw new InvalidDataException("Quelltabelle ohne Schlüssel: "+table);
            var columns=string.Join(",",known.Columns.Select(x=>Quote(x.Name)));
            var order=string.Join(",",keys.Select(x=>Quote(x.Name)+" COLLATE BINARY"));
            using var read=Command(c,tx,$"SELECT {columns} FROM {Quote(table)} ORDER BY {order};");
            using var r=read.ExecuteReader();
            int count=0,links=0;
            while(r.Read()){
                if(rows.Count>=MaxRows)throw new InvalidDataException("Fiktiver Migrationslauf unterstützt maximal 4096 Zeilen.");
                int RowIndex(string col)=>Array.FindIndex(known.Columns,col0=>col0.Name==col);
                string stableKey=keys is [{Name:"id"}] ? r.GetInt64(RowIndex("id")).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : JsonSerializer.Serialize(keys.Select(k=>r.GetString(RowIndex(k.Name))).ToArray());
                var id=ReferenceId(sourceNamespace,table,stableKey);
                if(keys is [{Name:"id"}])mapped.Add((table,r.GetInt64(RowIndex("id"))),id);
                var cells=new Cell[known.Columns.Length];
                for(int i=0;i<cells.Length;i++){
                    var col=known.Columns[i];
                    object value=r.GetValue(i);
                    if(value==DBNull.Value){
                        if(col.NotNull||col.Key>0)throw new InvalidDataException("Pflichtwert fehlt: "+table+"."+col.Name);
                        cells[i]=new(col.Name,null,null,null,known.Links.GetValueOrDefault(col.Name));
                    }else if(col.Type=="INTEGER"&&value is long number) {
                        var parent=known.Links.GetValueOrDefault(col.Name);
                        Guid? reference=null;
                        if(parent is not null){
                            reference=ReferenceId(sourceNamespace,parent,number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            refs.Add((parent,number));links++;
                        }
                        cells[i]=new(col.Name,number,null,reference,parent);
                    }else if(col.Type=="TEXT"&&value is string text)cells[i]=new(col.Name,null,text,null,null);
                    else throw new InvalidDataException("Datentyp in Quelltabelle nicht vorgesehen: "+table+"."+col.Name);
                }
                var item=new LegacyRow(id,table,cells);
                if(JsonSerializer.SerializeToUtf8Bytes(item).Length>MaxRow)throw new InvalidDataException("Zeile zu groß für abgeschirmten Testpfad: "+table);
                rows.Add(item);count++;
            }
            inventory.Add(new(table,count,links));
        }
        if(refs.Any(r=>!mapped.ContainsKey(r)))throw new InvalidDataException("Quellverweis ohne vorhandenes Ziel.");
        if(rows.Count==0)throw new InvalidDataException("Leerer Altbestand wird nicht initialisiert.");
        tx.Commit();
        return new(network,sourceNamespace,schema,inventory.ToArray(),rows.ToArray());
    }

    internal static SqliteConnection Expected(int version) {
        var c=new SqliteConnection("Data Source=:memory:");c.Open();
        try{
            var assembly=typeof(Neos.Store).Assembly;
            foreach(var name in new[]{"Schema.sql","V2.sql","V3.sql"}.Take(version)){
                using var stream=assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(x=>x.EndsWith("."+name,StringComparison.Ordinal)))!;
                using var read=new StreamReader(stream);
                using var command=Command(c,null,read.ReadToEnd());command.ExecuteNonQuery();
            }
            return c;
        }catch{c.Dispose();throw;}
    }

    internal static string[] Tables(SqliteConnection c,SqliteTransaction? tx){
        using var query=Command(c,tx,"SELECT name,sql FROM sqlite_schema WHERE type IN ('table','view') AND substr(name,1,7) <> 'sqlite_' ORDER BY name COLLATE BINARY;");
        using var r=query.ExecuteReader();
        var tables=new List<string>();
        while(r.Read()){
            if(r.IsDBNull(1)||!r.GetString(1).StartsWith("CREATE TABLE ",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Nicht unterstütztes Quellobjekt.");
            tables.Add(r.GetString(0));
        }
        return tables.ToArray();
    }
    internal static Shape Describe(SqliteConnection c,SqliteTransaction? tx,string table) {
        var cols=new List<Column>();
        using(var cmd=Command(c,tx,"SELECT name,type,[notnull],pk,hidden FROM pragma_table_xinfo($table) ORDER BY cid;",table))
        using(var r=cmd.ExecuteReader()){
            while(r.Read()){
                if(r.GetInt64(4)!=0)throw new InvalidDataException("Verdeckte Quellspalten werden nicht übernommen.");
                cols.Add(new(r.GetString(0),r.GetString(1).ToUpperInvariant(),r.GetInt64(2)!=0,r.GetInt32(3)));
            }
        }
        var links=new Dictionary<string,string>(StringComparer.Ordinal);
        using(var cmd=Command(c,tx,"SELECT [from],[table],[to],seq FROM pragma_foreign_key_list($table);",table))
        using(var r=cmd.ExecuteReader()){
            while(r.Read()){
                if(r.GetInt64(3)!=0||!r.IsDBNull(2)&&r.GetString(2)!="id")throw new InvalidDataException("Nicht unterstützter Quellverweis.");
                links.Add(r.GetString(0),r.GetString(1));
            }
        }
        return new(cols.ToArray(),links);
    }

    private static SqliteCommand Command(SqliteConnection c,SqliteTransaction? tx,string sql,string? table=null) {
        var m=c.CreateCommand();m.Transaction=tx;m.CommandText=sql;
        if(table is not null)m.Parameters.AddWithValue("$table",table);
        return m;
    }
    internal static string Quote(string id)=>"\""+id.Replace("\"","\"\"")+"\"";
    private static byte[] Encode(Image image){
        var bytes=JsonSerializer.SerializeToUtf8Bytes(image);
        if(bytes.Length<=MaxImage)return bytes;
        CryptographicOperations.ZeroMemory(bytes);throw new InvalidDataException("Testmigrationsbild ist zu groß.");
    }
    private static Preview PreviewFor(Image image,byte[] raw)=>new(image.Network,image.Source,image.Schema,Protocol.Hash(raw),image.Tables.ToArray());
    private static void CheckApproved(Preview approved,Image image,byte[] bytes){
        var actual=PreviewFor(image,bytes);
        if(actual.Network!=approved.Network||actual.Source!=approved.Source||actual.Schema!=approved.Schema||
           !string.Equals(actual.Digest,approved.Digest,StringComparison.Ordinal)||!actual.Tables.SequenceEqual(approved.Tables))
            throw new InvalidDataException("Bestand oder Archiv weicht von freigegebener Vorschau ab.");
    }
    private static void Key(ReadOnlySpan<byte> key){
        if(key.Length!=32)throw new ArgumentException("Getrennter AES-Schlüssel mit 32 Bytes erforderlich.");
    }
    private static byte[] OpenArchive(string path,ReadOnlySpan<byte> key){
        Key(key);
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        long content=input.Length-Magic.Length-Nonce-Tag;
        if(content is <1 or >MaxImage)throw new InvalidDataException("Ungültige Archivgröße.");
        var magic=new byte[Magic.Length];input.ReadExactly(magic);
        if(!magic.AsSpan().SequenceEqual(Magic))throw new InvalidDataException("Unbekanntes Migrationsarchiv.");
        var nonce=new byte[Nonce];var tag=new byte[Tag];var encrypted=new byte[(int)content];var data=new byte[(int)content];
        input.ReadExactly(nonce);input.ReadExactly(tag);input.ReadExactly(encrypted);
        try{using var cipher=new AesGcm(key,Tag);cipher.Decrypt(nonce,encrypted,tag,data,Magic);return data;}
        catch{CryptographicOperations.ZeroMemory(data);throw;}
    }
}
