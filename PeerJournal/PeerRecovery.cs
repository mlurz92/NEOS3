using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Neos.PeerJournal;

public sealed record PeerBackupSource(string Path,byte[] RecoveryKey);
public sealed record PeerRecoveryReport(int Sources,long Operations,int Pending,int Quarantined);

public sealed partial class Journal {
    private sealed record ArchiveStart(Guid Network,SignedPeerRole Policy,long MaxSequence,long Count);
    private sealed record ArchiveRow(long Sequence,string Id,SignedChange Change);
    private sealed record ArchiveEnd(long MaxSequence,long Count);
    private const long MaxOperations=2_000_000;

    public void CreatePeerBackup(string output,ReadOnlySpan<byte> recoveryKey,CancellationToken cancel=default) {
        cancel.ThrowIfCancellationRequested();
        lock(keyGate){
            ObjectDisposedException.ThrowIf(disposed,this);
            if(!protectedStorage||securityPolicy is null||recoveryKey.Length!=32||
               CryptographicOperations.FixedTimeEquals(atRestKey!,recoveryKey))throw PeerRoleSession.Denied();
        }
        output=ProtectedLocalPath.FileAt(output);
        if(File.Exists(output))throw new IOException("Vorhandene Peer-Sicherung wird nicht überschrieben.");
        string stage=Stage(output,".neos-archive-");
        try{
            using(var backup=PeerBackupStream.Create(stage,network,recoveryKey))
            using(var c=Open())
            using(var tx=c.BeginTransaction(deferred:true)){
                DemandPersistedSecurity(c,tx);
                long count,max;
                using(var size=Cmd(c,tx,"SELECT COUNT(*),COALESCE(MAX(seq),0) FROM ops;"))
                using(var r=size.ExecuteReader()){
                    r.Read();count=r.GetInt64(0);max=r.GetInt64(1);
                }
                if(count is <1 or >MaxOperations||max<count)
                    throw new InvalidDataException("Journal ist leer oder überschreitet das Sicherungslimit.");
                backup.Write(new ArchiveStart(network,securityPolicy.Export(),max,count));
                using(var rows=Cmd(c,tx,"SELECT seq,id,body,signature FROM ops ORDER BY seq;"))
                using(var r=rows.ExecuteReader()){
                    while(r.Read()){
                        cancel.ThrowIfCancellationRequested();
                        var wire=new SignedChange((byte[])r[2],(byte[])r[3]);
                        if(Protocol.Hash(wire.Body)!=r.GetString(1))
                            throw new CryptographicException("Journal-Hash stimmt nicht; Backup abgebrochen.");
                        backup.Write(new ArchiveRow(r.GetInt64(0),r.GetString(1),wire));
                    }
                }
                backup.Write(new ArchiveEnd(max,count));
                backup.Flush();
                tx.Commit();
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(stage,output,overwrite:false);
        }finally{File.Delete(stage);}
    }

    /// <summary>Restores an isolated encrypted replica, never the active journal.
    /// The caller must supply the independently obtained current trust policy and recovery key(s).</summary>
    public static PeerRecoveryReport RestorePeerBackups(IReadOnlyList<PeerBackupSource> sources,string destination,
        Guid network,IEnumerable<DeviceGrant> enrolled,ReadOnlySpan<byte> newLocalKey,PeerSecurityPolicy currentPolicy){
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(currentPolicy);
        var inputs=sources.Take(21).ToArray();
        if(inputs.Length is <1 or >20||currentPolicy.Network!=network||!currentPolicy.IsCurrent||newLocalKey.Length!=32)
            throw PeerRoleSession.Denied();
        foreach(var source in inputs)
            if(source?.RecoveryKey is not {Length:32}||CryptographicOperations.FixedTimeEquals(source.RecoveryKey,newLocalKey))
                throw PeerRoleSession.Denied();
        destination=ProtectedLocalPath.FileAt(destination);
        RequireNewDestination(destination);
        var stage=Stage(destination,".neos-recover-");
        try{
            PeerRecoveryReport report;
            // Do not publish any file until all source archives have been completely authenticated.
            using(var recovery=OpenEncrypted(stage,network,enrolled,newLocalKey,securityPolicy:currentPolicy)){
                foreach(var source in inputs){
                    using var archive=PeerBackupStream.Open(ProtectedLocalPath.FileAt(source.Path),network,source.RecoveryKey);
                    recovery.ImportVerifiedArchive(archive);
                }
                report=recovery.SealRecoveredDatabase(inputs.Length);
            }
            foreach(string extra in new[]{"-wal","-shm","-journal"})
                if(File.Exists(stage+extra))throw new IOException("Wiederherstellung besitzt noch temporäre Datenbankdateien.");
            RequireNewDestination(destination);
            File.Move(stage,destination,overwrite:false);
            return report;
        }finally{
            foreach(string suffix in new[]{"","-wal","-shm","-journal"})File.Delete(stage+suffix);
        }
    }

    private void ImportVerifiedArchive(PeerBackupStream archive){
        var manifest=archive.Read<ArchiveStart>();
        if(securityPolicy is null||manifest.Network!=network||manifest.Count is <1 or >MaxOperations||
           manifest.MaxSequence<manifest.Count||manifest.Policy is null)
            throw new InvalidDataException("Unpassender Sicherungsanfang.");
        var original=securityPolicy.ReadPrevious(JsonBytes(manifest.Policy));
        if(!securityPolicy.CanReplace(original))throw PeerRoleSession.Denied();

        using var c=Open();
        using var tx=c.BeginTransaction();
        DemandPersistedSecurity(c,tx);
        long prev=0;
        for(long i=0;i<manifest.Count;i++){
            var row=archive.Read<ArchiveRow>();
            if(row.Sequence<=prev||row.Sequence>manifest.MaxSequence||!Protocol.IsHash(row.Id)||
               row.Change?.Body is not {Length:>0 and <=Protocol.MaxBody}||Protocol.Hash(row.Change.Body)!=row.Id)
                throw new InvalidDataException("Ungültige Reihenfolge oder falscher Journal-Hash in der Sicherung.");
            // Require known, signature-verifiable historical identities; never drop
            // unknown history to obtain a superficially healthy recovery.
            var body=Protocol.Verify(row.Change,network,trust);
            var proposed=Receipt.Pending;
            try{ValidateEnvelope(body);}
            catch(UnauthorizedAccessException){proposed=Receipt.Quarantined;}
            using var insert=Cmd(c,tx,"""
                INSERT INTO ops(id,body,signature,state) VALUES($id,$body,$sig,$state) ON CONFLICT(id) DO NOTHING;
                """,("$id",row.Id),("$body",row.Change.Body),("$sig",row.Change.Signature),("$state",(int)proposed));
            insert.ExecuteNonQuery();prev=row.Sequence;
        }
        var end=archive.Read<ArchiveEnd>();
        if(prev!=manifest.MaxSequence||end.MaxSequence!=prev||end.Count!=manifest.Count)
            throw new InvalidDataException("Sicherung hat keinen passenden vollständigen Abschluss.");
        archive.EndOfInput();
        Drain(c,tx);
        tx.Commit();
    }
    private static byte[] JsonBytes(SignedPeerRole m)=>System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(m);
    private PeerRecoveryReport SealRecoveredDatabase(int sources){
        using var c=Open();
        long count;int pending,quarantine;
        using(var tx=c.BeginTransaction(deferred:true)){
            DemandPersistedSecurity(c,tx);
            using(var integrity=Cmd(c,tx,"PRAGMA integrity_check;"))
            using(var result=integrity.ExecuteReader()){
                if(!result.Read()||result.GetString(0)!="ok"||result.Read())throw new InvalidDataException("SQLite-Integritätsprüfung fehlgeschlagen.");
            }
            using(var foreign=Cmd(c,tx,"PRAGMA foreign_key_check;"))
            using(var result=foreign.ExecuteReader()){
                if(result.Read())throw new InvalidDataException("Wiederherstellung enthält ungültige Zuordnungen.");
            }
            using(var size=Cmd(c,tx,"SELECT COUNT(*),COUNT(CASE WHEN state=0 THEN 1 END),COUNT(CASE WHEN state=2 THEN 1 END) FROM ops;"))
            using(var result=size.ExecuteReader()){
                result.Read();count=result.GetInt64(0);pending=result.GetInt32(1);quarantine=result.GetInt32(2);
            }
            tx.Commit();
        }
        using(var checkpoint=Cmd(c,null,"PRAGMA wal_checkpoint(TRUNCATE);"))
        using(var result=checkpoint.ExecuteReader()){
            if(!result.Read()||result.GetInt64(0)!=0)throw new IOException("WAL konnte nicht abgeschlossen werden.");
        }
        using var clean=Cmd(c,null,"PRAGMA journal_mode=DELETE;");
        if(!Equals(clean.ExecuteScalar(),"delete"))throw new IOException("Temporäre Datenbankdateien konnten nicht abgetrennt werden.");
        return new(sources,count,pending,quarantine);
    }
    private static void RequireNewDestination(string path){
        foreach(string suffix in new[]{"","-wal","-shm","-journal"}){
            string candidate=ProtectedLocalPath.FileAt(path+suffix);
            if(File.Exists(candidate))throw new IOException("Wiederherstellung erfordert eine neue lokale Zieldatei.");
        }
    }
    private static string Stage(string path,string prefix)=>
        ProtectedLocalPath.FileAt(Path.Combine(Path.GetDirectoryName(path)!,prefix+Guid.NewGuid().ToString("N")+".part"));
}
