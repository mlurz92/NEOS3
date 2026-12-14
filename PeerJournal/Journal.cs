using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Neos.PeerJournal;

// Separate synthetic journal; never points at NEOS's clinical or legacy database.
public sealed partial class Journal : IDisposable {
    private const int AppId = 1313882704;
    private readonly string connection;
    private readonly object keyGate=new();
    private byte[]? atRestKey;
    private readonly bool protectedStorage;
    private bool disposed;
    private readonly Guid network;
    internal Guid Network => network;
    internal string StoragePath {get;}
    private readonly Dictionary<string, DeviceGrant> trust;

    public Journal(string path, Guid network, IEnumerable<DeviceGrant> enrolled,PeerSecurityPolicy? securityPolicy=null)
        :this(path,network,enrolled,default,false,false,securityPolicy) {}

    public static Journal OpenEncrypted(string path,Guid network,IEnumerable<DeviceGrant> enrolled,ReadOnlySpan<byte> key,bool requireExisting=false,PeerSecurityPolicy? securityPolicy=null) {
        if(key.Length!=32)throw new ArgumentException("Ein 256-Bit-Journalschlüssel ist erforderlich.");
        RequireCipherEngine();
        return new Journal(ProtectedLocalPath.FileAt(path),network,enrolled,key,true,requireExisting,securityPolicy);
    }

    private static void RequireCipherEngine(){
        using var probe=new SqliteConnection("Data Source=:memory:;Pooling=False");
        probe.Open();
        RequireCipher(probe);
    }
    private static void RequireCipher(SqliteConnection connection){
        using var probe=Cmd(connection,null,"PRAGMA cipher_version;");
        if(probe.ExecuteScalar() is not string { Length:>0 })
            throw new PlatformNotSupportedException("Der Build enthält keine nachweislich aktive SQLCipher-Engine.");
    }

    private Journal(string path,Guid network,IEnumerable<DeviceGrant> enrolled,ReadOnlySpan<byte> key,bool encrypted,bool requireExisting,PeerSecurityPolicy? securityPolicy) {
        if (network == Guid.Empty) throw new ArgumentException("Netzkennung fehlt.");
        this.network = network;
        if(securityPolicy is not null&&securityPolicy.Network!=network)throw PeerRoleSession.Denied();
        this.securityPolicy=securityPolicy;
        trust = new(StringComparer.Ordinal);
        foreach (var grant in enrolled) {
            using var k = ECDsa.Create();
            k.ImportSubjectPublicKeyInfo(grant.PublicKey, out var used);
            if (used != grant.PublicKey.Length || k.KeySize != 256) throw new ArgumentException("Ungültiger Geräteschlüssel.");
            trust.Add(Protocol.Identity(k), grant with { PublicKey = grant.PublicKey.ToArray() });
        }
        if (trust.Count < 1) throw new ArgumentException("Geräteliste ist leer.");
        StoragePath=Path.GetFullPath(path);
        connection = new SqliteConnectionStringBuilder {
            DataSource = StoragePath, ForeignKeys = true, Pooling = false, DefaultTimeout = 5,
            Mode=requireExisting?SqliteOpenMode.ReadWrite:SqliteOpenMode.ReadWriteCreate
        }.ToString();
        protectedStorage=encrypted;
        atRestKey=encrypted?key.ToArray():null;
        try{
        using var c = Open();
        using (var tx = c.BeginTransaction()) {
            using var app = Cmd(c, tx, "PRAGMA application_id;");
            long existing = (long)app.ExecuteScalar()!;
            if (existing == 0) {
                if(requireExisting)throw new InvalidDataException("Vorhandener Peer-Datenbestand ist nicht initialisiert.");
                using var inspect = Cmd(c, tx, "SELECT count(*) FROM sqlite_schema WHERE substr(name,1,7) <> 'sqlite_';");
                if ((long)inspect.ExecuteScalar()! != 0) throw new InvalidDataException("Fremde Datenbank wird nicht übernommen.");
                using var create = Cmd(c, tx, """
                    PRAGMA application_id=1313882704;
                    PRAGMA user_version=1;
                    CREATE TABLE meta(network TEXT NOT NULL);
                    CREATE TABLE ops(seq INTEGER PRIMARY KEY AUTOINCREMENT, id TEXT NOT NULL UNIQUE,
                        body BLOB NOT NULL, signature BLOB NOT NULL, state INTEGER NOT NULL CHECK(state BETWEEN 0 AND 2));
                    CREATE INDEX pending_ops ON ops(state,id);
                    CREATE TABLE heads(record TEXT NOT NULL, op TEXT NOT NULL REFERENCES ops(id), device TEXT NOT NULL,
                        value TEXT, PRIMARY KEY(record,op));
                    INSERT INTO meta VALUES($network);
                    """, ("$network", Protocol.CanonicalGuid(network)));
                create.ExecuteNonQuery();
            } else if (existing != AppId) throw new InvalidDataException("Fremde Datenbank wird nicht übernommen.");
            using var version = Cmd(c, tx, "PRAGMA user_version;");
            long schema=(long)version.ExecuteScalar()!;
            if(schema is not (1 or 2))throw new InvalidDataException("Unbekanntes Journalformat.");
            using var verify = Cmd(c, tx, "SELECT network FROM meta;");
            if (!Equals(verify.ExecuteScalar(), Protocol.CanonicalGuid(network))) throw new InvalidDataException("Journal gehört zu einem anderen Netz.");
            CommitSecurityProfile(c,tx,schema);
            tx.Commit();
        }
        using var journal = Cmd(c, null, "PRAGMA journal_mode=WAL;");
        if (!Equals(journal.ExecuteScalar(), "wal")) throw new IOException("Dauerhaftes lokales WAL konnte nicht aktiviert werden.");
        }catch{Dispose();throw;}
    }

    public void Dispose(){
        lock(keyGate){
            if(disposed)return;
            disposed=true;
            if(atRestKey is not null)CryptographicOperations.ZeroMemory(atRestKey);
            atRestKey=null;
        }
    }

    internal long CurrentSequence(){
        using var c=Open();
        using var tx=c.BeginTransaction(deferred:true);
        DemandPersistedSecurity(c,tx);
        using var read=Cmd(c,tx,"SELECT COALESCE(MAX(seq),0) FROM ops;");
        return (long)read.ExecuteScalar()!;
    }

    internal sealed record Snapshot(long Sequence,Unsettled Unsettled,RecordState[] Records,ChangeSet[] Genesis);
    internal Snapshot ReadSnapshot() {
        using var c=Open();
        using var tx=c.BeginTransaction(deferred:true);
        DemandPersistedSecurity(c,tx);
        using var maximum=Cmd(c,tx,"SELECT COALESCE(MAX(seq),0) FROM ops;");
        long sequence=(long)maximum.ExecuteScalar()!;
        using var flags=Cmd(c,tx,"SELECT COUNT(CASE WHEN state=0 THEN 1 END),COUNT(CASE WHEN state=2 THEN 1 END) FROM ops;");
        Unsettled unsettled;
        using(var reader=flags.ExecuteReader()){
            reader.Read();unsettled=new(reader.GetInt32(0),reader.GetInt32(1));
        }
        var records=new Dictionary<Guid,List<RecordHead>>();
        using(var read=Cmd(c,tx,"SELECT record,op,device,value FROM heads ORDER BY record,op;"))
        using(var r=read.ExecuteReader()){
            while(r.Read()){
                var id=Guid.ParseExact(r.GetString(0),"N");
                if(!records.TryGetValue(id,out var group))records[id]=group=[];
                group.Add(new(r.GetString(1),r.GetString(2),r.IsDBNull(3)?null:r.GetString(3)));
            }
        }
        var genesis=new List<ChangeSet>();
        using(var read=Cmd(c,tx,"SELECT body FROM ops WHERE state=1 ORDER BY id;"))
        using(var r=read.ExecuteReader()){
            while(r.Read()){
                var change=JsonSerializer.Deserialize<ChangeSet>((byte[])r[0])!;
                if(change.Purpose==ChangePurpose.LegacyBootstrap)genesis.Add(change);
            }
        }
        tx.Commit();
        return new(sequence,unsettled,records.Select(x=>new RecordState(x.Key,x.Value.ToArray())).ToArray(),genesis.ToArray());
    }
    public ImportResult Publish(ECDsa key, params RecordEdit[] edits)=>PublishAt(key,null,null,null,edits);
    internal ImportResult PublishAt(ECDsa key,long? sequence,Action? authorizeCommit,PeerUserProof? proof,params RecordEdit[] edits) {
        var signed = Protocol.Sign(network,key,edits,ChangePurpose.Edit,proof);
        var body = Protocol.Verify(signed, network, trust);
        ValidateEnvelope(body);
        if(securityPolicy is not null&&securityPolicy.IsRevoked(securityPolicy.ReadRole(body)))
            throw PeerRoleSession.Denied();
        using var c = Open();
        using var tx = c.BeginTransaction();
        DemandPersistedSecurity(c,tx);
        if(sequence.HasValue){
            using var check=Cmd(c,tx,"SELECT COALESCE(MAX(seq),0) FROM ops;");
            if((long)check.ExecuteScalar()!!=sequence.Value)throw new JournalConflict();
        }
        foreach (var edit in body.Edits) {
            var current = Heads(c, tx, edit.RecordId).Select(h => h.Operation).ToArray();
            // Very wide conflicts may exceed the signed-packet parent limit. Resolve
            // an explicit subset, preserving every other head. Ordinary edits still
            // require the exact head set observed locally.
            bool boundedPartialResolution = edit.IsResolution && current.Length > Protocol.MaxParents &&
                edit.Parents.Length == Protocol.MaxParents &&
                edit.Parents.All(p => Array.BinarySearch(current, p, StringComparer.Ordinal) >= 0);
            if (!current.SequenceEqual(edit.Parents) && !boundedPartialResolution) throw new JournalConflict();
        }
        var result = Insert(c, tx, signed, body);
        if (result.State != Receipt.Applied) throw new InvalidDataException("Lokale Änderung konnte nicht vollständig angewandt werden.");
        authorizeCommit?.Invoke();
        tx.Commit();
        return result;
    }

    public ImportResult Receive(SignedChange item)=>ReceivePage([item])[0];

    // Verify the whole bounded wire page before acquiring the writer lock.
    // A single durable commit acknowledges the page; failed or interrupted pages can be replayed.
    public IReadOnlyList<ImportResult> ReceivePage(IReadOnlyList<SignedChange> page,CancellationToken cancel=default) {
        ArgumentNullException.ThrowIfNull(page);
        if(page.Count>Protocol.ReceivePageSize)throw new InvalidDataException("Zu viele Vorgänge in der Peer-Seite.");
        if(page.Count==0)return [];
        var verified=new (SignedChange Wire,ChangeSet Body)[page.Count];
        for(int i=0;i<verified.Length;i++){
            cancel.ThrowIfCancellationRequested();
            var item=page[i];
            if(item?.Body is not {Length:>0 and <=Protocol.MaxBody}||item.Signature is not {Length:64})
                throw new InvalidDataException("Ungültige Größe der Peer-Änderung.");
            var wire=new SignedChange(item.Body.ToArray(),item.Signature.ToArray());
            var body=Protocol.Verify(wire,network,trust);
            ValidateEnvelope(body);
            verified[i]=(wire,body);
        }
        using var c=Open();
        using var tx=c.BeginTransaction();
        DemandPersistedSecurity(c,tx);
        var results=new ImportResult[verified.Length];
        for(int i=0;i<verified.Length;i++){
            cancel.ThrowIfCancellationRequested();
            var (wire,body)=verified[i];
            results[i]=Insert(c,tx,wire,body,drain:false);
        }
        Drain(c,tx);
        // Later occurrences/parents in this page may have changed a previous pending receipt.
        for(int i=0;i<results.Length;i++) {
            using var state=Cmd(c,tx,"SELECT state FROM ops WHERE id=$id;",("$id",results[i].Operation));
            results[i]=results[i] with {State=(Receipt)(long)state.ExecuteScalar()!};
        }
        cancel.ThrowIfCancellationRequested();
        tx.Commit();
        return Array.AsReadOnly(results);
    }

    internal bool ImportGenesis(ECDsa key, Guid manifestId, string manifest, IReadOnlyList<RecordEdit> records) {
        if(records.Count==0||records.Count>4096||records.Any(r=>r.RecordId==manifestId))
            throw new InvalidDataException("Ungültige Initialübernahme.");
        var marker=Protocol.Sign(network,key,[new(manifestId,[],manifest)],ChangePurpose.LegacyBootstrap);
        var parsedMarker=Protocol.Verify(marker,network,trust);
        using var c=Open();
        using var tx=c.BeginTransaction();
        var stamp=Heads(c,tx,manifestId);
        if(stamp is [{ Value: not null }] && string.Equals(stamp[0].Value,manifest,StringComparison.Ordinal)) {
            // A marker can arrive before all other pages. It is not by itself a complete import.
            if(!ContainsGenesisValues(c,tx,records))
                throw new InvalidDataException("Initialübernahme ist trotz Manifest nicht vollständig nachweisbar.");
            tx.Commit();
            return false;
        }
        using(var check=Cmd(c,tx,"SELECT EXISTS(SELECT 1 FROM ops);")){
            if((long)check.ExecuteScalar()!!=0)
                throw new InvalidOperationException("Initialübernahme ist nur in ein leeres Journal zulässig.");
        }
        foreach(var record in records) {
            var signed=Protocol.Sign(network,key,[record],ChangePurpose.LegacyBootstrap);
            var parsed=Protocol.Verify(signed,network,trust);
            if(Insert(c,tx,signed,parsed).State!=Receipt.Applied)
                throw new InvalidDataException("Initialübernahme konnte nicht vollständig angewandt werden.");
        }
        if(Insert(c,tx,marker,parsedMarker).State!=Receipt.Applied)
            throw new InvalidDataException("Manifest konnte nicht geschrieben werden.");
        tx.Commit();
        return true;
    }

    private static bool ContainsGenesisValues(SqliteConnection c,SqliteTransaction tx,IReadOnlyList<RecordEdit> records) {
        var missing=records.ToDictionary(record=>record.RecordId,record=>record.Value);
        using var m=Cmd(c,tx,"SELECT body FROM ops WHERE state=1;");
        using var r=m.ExecuteReader();
        while(missing.Count>0&&r.Read()){
            var existing=JsonSerializer.Deserialize<ChangeSet>((byte[])r[0])!;
            if(existing.Purpose!=ChangePurpose.LegacyBootstrap)continue;
            foreach(var edit in existing.Edits)
                if(missing.TryGetValue(edit.RecordId,out var value)&&string.Equals(edit.Value,value,StringComparison.Ordinal))
                    missing.Remove(edit.RecordId);
        }
        return missing.Count==0;
    }

    public RecordState Inspect(Guid record) {
        using var c = Open();
        using var tx=c.BeginTransaction(deferred:true);
        DemandPersistedSecurity(c,tx);
        return new(record, Heads(c,tx,record));
    }

    // Local transfer cursor, not a global revision. Pending entries are included so that
    // transitions to applied never cause an entry to disappear behind the cursor.
    public IReadOnlyList<JournalPageItem> Offer(long after, int limit = 32) {
        if (after < 0 || limit is < 1 or > 64) throw new ArgumentOutOfRangeException();
        using var c = Open();
        using var tx=c.BeginTransaction(deferred:true);
        DemandPersistedSecurity(c,tx);
        using var m = Cmd(c,tx,"SELECT seq,body,signature FROM ops WHERE seq>$seq AND state<>2 ORDER BY seq LIMIT $limit;",
            ("$seq", after), ("$limit", limit));
        using var r = m.ExecuteReader();
        var page = new List<JournalPageItem>();
        while (r.Read()) page.Add(new(r.GetInt64(0), new((byte[])r[1], (byte[])r[2])));
        return page;
    }

    public sealed record Unsettled(int Pending,int Quarantined);
    public Unsettled CountUnsettled() {
        using var c = Open();
        using var tx=c.BeginTransaction(deferred:true);
        DemandPersistedSecurity(c,tx);
        using var cmd = Cmd(c,tx,"""
            SELECT COUNT(CASE WHEN state=0 THEN 1 END),COUNT(CASE WHEN state=2 THEN 1 END)
            FROM ops WHERE state IN (0,2);
            """);
        using var r=cmd.ExecuteReader();
        if(!r.Read()) throw new InvalidDataException("Journalstatus fehlt.");
        return new(r.GetInt32(0),r.GetInt32(1));
    }

    internal sealed record OfferWindow(long Horizon, bool Restart, bool Complete, string? Prefix, JournalPageItem[] Items);

    internal OfferWindow Window(long after, string? anchor, string? prefix, long? fence, int limit) {
        using var c = Open();
        using var tx = c.BeginTransaction(deferred:true);
        DemandPersistedSecurity(c,tx);
        using var high = Cmd(c, tx, "SELECT COALESCE(MAX(seq),0) FROM ops;");
        long max = (long)high.ExecuteScalar()!;
        bool restart = fence > max;
        if (after > 0) {
            using var find = Cmd(c, tx, "SELECT id FROM ops WHERE seq=$seq AND state<>2;", ("$seq",after));
            restart |= !string.Equals(find.ExecuteScalar() as string, anchor, StringComparison.Ordinal) ||
                !string.Equals(Prefix(c,tx,after),prefix,StringComparison.Ordinal);
        }
        long ceiling = restart ? max : fence ?? max;
        var page = new List<JournalPageItem>(limit+1);
        using (var m = Cmd(c, tx, """
            SELECT seq,body,signature FROM ops
            WHERE seq>$seq AND seq<=$max AND state<>2 ORDER BY seq LIMIT $limit;
            """, ("$seq", restart ? 0 : after), ("$max", ceiling), ("$limit",limit+1)))
        using (var r = m.ExecuteReader()) {
            while (r.Read()) page.Add(new(r.GetInt64(0),new((byte[])r[1],(byte[])r[2])));
        }
        var items=page.Take(limit).ToArray();
        long cursor=items.Length>0?items[^1].Sequence:restart?0:after;
        string? receipt=Prefix(c,tx,cursor);
        tx.Commit();
        return new(ceiling,restart,page.Count<=limit,receipt,items);
    }

    // Test implementation: digest of sequence/operation IDs through the cursor.
    // Includes quarantined IDs; no journal entry is marked valid by this digest.
    private static string? Prefix(SqliteConnection c,SqliteTransaction tx,long sequence) {
        if(sequence==0)return null;
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var select=Cmd(c,tx,"SELECT seq,id FROM ops WHERE seq<=$n ORDER BY seq;",("$n",sequence));
        using var r=select.ExecuteReader();
        Span<byte> offset=stackalloc byte[8];
        while(r.Read()){
            BinaryPrimitives.WriteInt64BigEndian(offset,r.GetInt64(0));
            digest.AppendData(offset);digest.AppendData(Convert.FromHexString(r.GetString(1)));
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }

    private ImportResult Insert(SqliteConnection c, SqliteTransaction tx, SignedChange signed, ChangeSet parsed,bool drain=true) {
        string id = Protocol.Hash(signed.Body);
        using var m = Cmd(c, tx, "INSERT INTO ops(id,body,signature,state) VALUES($id,$body,$signature,0) ON CONFLICT(id) DO NOTHING;",
            ("$id", id), ("$body", signed.Body), ("$signature", signed.Signature));
        bool duplicate = m.ExecuteNonQuery() == 0;
        if (!duplicate) {
            Advance(c, tx, id, parsed);
            if(drain)Drain(c, tx);
        }
        using var read = Cmd(c, tx, "SELECT state FROM ops WHERE id=$id;", ("$id", id));
        return new(id, (Receipt)(long)read.ExecuteScalar()!, duplicate);
    }

    private void Drain(SqliteConnection c, SqliteTransaction tx) {
        bool progressed;
        do {
            progressed = false;
            var pending = new List<(string, byte[])>();
            using (var m = Cmd(c, tx, "SELECT id,body FROM ops WHERE state=0 ORDER BY id;"))
            using (var r = m.ExecuteReader()) {
                while (r.Read()) pending.Add((r.GetString(0), (byte[])r[1]));
            }
            foreach (var (id, body) in pending)
                progressed |= Advance(c, tx, id, JsonSerializer.Deserialize<ChangeSet>(body)!);
        } while (progressed);
    }

    private bool Advance(SqliteConnection c, SqliteTransaction tx, string id, ChangeSet body) {
        if(securityPolicy is not null&&body.Purpose==ChangePurpose.Edit&&
           securityPolicy.IsRevoked(securityPolicy.ReadRole(body),id)){
            SetState(c,tx,id,Receipt.Quarantined);return true;
        }
        bool missing = false;
        foreach (var edit in body.Edits) foreach (var parent in edit.Parents) {
            using var m = Cmd(c, tx, "SELECT body,state FROM ops WHERE id=$id;", ("$id", parent));
            using var r = m.ExecuteReader();
            if (!r.Read()) { missing = true; continue; }
            var prev = JsonSerializer.Deserialize<ChangeSet>((byte[])r[0])!;
            if (r.GetInt32(1) == (int)Receipt.Quarantined || !prev.Edits.Any(e => e.RecordId == edit.RecordId)) {
                r.Close();
                SetState(c, tx, id, Receipt.Quarantined);
                return true;
            }
            if(securityPolicy is not null&&body.Purpose==ChangePurpose.Edit){
                try{
                    if(PeerEventAuthorization.Table(edit)!=PeerEventAuthorization.Table(prev.Edits.Single(e=>e.RecordId==edit.RecordId)))
                        throw PeerRoleSession.Denied();
                }catch(UnauthorizedAccessException){
                    r.Close();SetState(c,tx,id,Receipt.Quarantined);return true;
                }
            }
            if (r.GetInt32(1) == (int)Receipt.Pending) missing = true;
        }
        if (missing) return false;

        foreach (var edit in body.Edits) {
            var record = Protocol.CanonicalGuid(edit.RecordId);
            foreach (var parent in edit.Parents) {
                using var remove = Cmd(c, tx, "DELETE FROM heads WHERE record=$record AND op=$op;", ("$record", record), ("$op", parent));
                remove.ExecuteNonQuery();
            }
            using var add = Cmd(c, tx, "INSERT INTO heads VALUES($record,$op,$device,$value);",
                ("$record", record), ("$op", id), ("$device", body.Device), ("$value", edit.Value));
            add.ExecuteNonQuery();
        }
        SetState(c, tx, id, Receipt.Applied);
        return true;
    }

    private static void SetState(SqliteConnection c, SqliteTransaction tx, string id, Receipt state) {
        using var cmd = Cmd(c, tx, "UPDATE ops SET state=$state WHERE id=$id;", ("$id", id), ("$state", (int)state));
        cmd.ExecuteNonQuery();
    }

    private static RecordHead[] Heads(SqliteConnection c, SqliteTransaction? tx, Guid id) {
        using var m = Cmd(c, tx, "SELECT op,device,value FROM heads WHERE record=$record ORDER BY op;", ("$record", Protocol.CanonicalGuid(id)));
        using var r = m.ExecuteReader();
        var heads = new List<RecordHead>();
        while (r.Read()) heads.Add(new(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
        return heads.ToArray();
    }

    private SqliteConnection Open() {
        SqliteConnection c;
        lock(keyGate){
            ObjectDisposedException.ThrowIf(disposed,this);
            if(protectedStorage){
                ProtectedLocalPath.FileAt(StoragePath);
                ProtectedLocalPath.CheckFile(StoragePath+"-wal");
                ProtectedLocalPath.CheckFile(StoragePath+"-shm");
                var options=new SqliteConnectionStringBuilder(connection){
                    // SQLCipher interprets this hex form as a raw 256-bit key, not a passphrase.
                    Password="x'"+Convert.ToHexString(atRestKey!)+"'"
                };
                c=new SqliteConnection(options.ToString());
            }else c=new SqliteConnection(connection);
        }
        try {
            c.Open();
            if(protectedStorage){
                RequireCipher(c);
                using var verify=Cmd(c,null,"SELECT count(*) FROM sqlite_schema;");
                _=verify.ExecuteScalar(); // Prove key/database readability before any write or DDL.
            }
            using var m = Cmd(c, null, "PRAGMA synchronous=FULL; PRAGMA trusted_schema=OFF; PRAGMA temp_store=MEMORY;");
            m.ExecuteNonQuery();
            return c;
        } catch { c.Dispose(); throw; }
    }

    private static SqliteCommand Cmd(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object?)[] args) {
        var m = c.CreateCommand();
        m.CommandText = sql;
        m.Transaction = tx;
        foreach (var (name, value) in args) m.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return m;
    }
}
