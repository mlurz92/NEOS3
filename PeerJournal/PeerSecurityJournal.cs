using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Neos.PeerJournal;

public sealed partial class Journal {
    private readonly PeerSecurityPolicy? securityPolicy;
    internal string? SecurityTag=>securityPolicy?.Tag;

    internal SignedPeerRole ExportPolicy(){
        CheckSecurityStatus();
        return securityPolicy?.Export()??throw PeerRoleSession.Denied();
    }
    internal PeerSecurityUpdate AcceptPolicyNotice(SignedPeerRole signed,string tag){
        var baseline=securityPolicy??throw PeerRoleSession.Denied();
        var proposal=baseline.Propose(signed,tag);
        return new(proposal.Export(),proposal.Epoch,!proposal.CanReplace(baseline));
    }
    internal void DemandRole(PeerRoleSession role){
        if(securityPolicy is not null&&!securityPolicy.AllowsSession(role))throw PeerRoleSession.Denied();
    }

    internal void CheckSecurityStatus(){
        using var c=Open();
        using var tx=c.BeginTransaction(deferred:true);
        DemandPersistedSecurity(c,tx);
    }
    private void DemandPersistedSecurity(SqliteConnection c,SqliteTransaction tx){
        if(securityPolicy is null){
            using var version=Cmd(c,tx,"PRAGMA user_version;");
            if((long)version.ExecuteScalar()! != 1)throw PeerRoleSession.Denied();
            return;
        }
        if(!securityPolicy.IsCurrent)throw PeerRoleSession.Denied();
        using var tag=Cmd(c,tx,"SELECT tag FROM peer_security WHERE id=1;");
        if(!string.Equals(tag.ExecuteScalar() as string,securityPolicy.Tag,StringComparison.Ordinal))
            throw PeerRoleSession.Denied();
    }

    private void ValidateEnvelope(ChangeSet body){
        if(securityPolicy is null){
            if(body.UserProof is not null)throw PeerRoleSession.Denied();
            return;
        }
        if(body.Purpose==ChangePurpose.LegacyBootstrap)return;
        var role=securityPolicy.ReadRole(body);
        PeerEventAuthorization.Verify(body,role);
    }

    private void CommitSecurityProfile(SqliteConnection c,SqliteTransaction tx,long schema){
        using var exists=Cmd(c,tx,"SELECT EXISTS(SELECT 1 FROM sqlite_schema WHERE name='peer_security' AND type='table');");
        bool configured=(long)exists.ExecuteScalar()!!=0;
        if(configured!=(schema==2))throw new InvalidDataException("Journalformat und Sicherheitszustand widersprechen sich.");
        if(securityPolicy is null){
            if(configured)throw PeerRoleSession.Denied();
            return;
        }
        if(!securityPolicy.IsCurrent)throw PeerRoleSession.Denied();
        if(configured){
            using var select=Cmd(c,tx,"SELECT manifest FROM peer_security WHERE id=1;");
            if(select.ExecuteScalar() is not byte[] old)throw PeerRoleSession.Denied();
            var prior=securityPolicy.ReadPrevious(old);
            if(!securityPolicy.CanReplace(prior))throw PeerRoleSession.Denied();
            if(securityPolicy.Tag==prior.Tag)return;
        }else{
            using var init=Cmd(c,tx,"CREATE TABLE peer_security(id INTEGER PRIMARY KEY CHECK(id=1),manifest BLOB NOT NULL,tag TEXT NOT NULL); PRAGMA user_version=2;");
            init.ExecuteNonQuery();
        }

        // Recompute effects under the new deny set atomically. Keep signed originals
        // and original sequence numbers, but never let disallowed history drive a head.
        using(var reset=Cmd(c,tx,"DELETE FROM heads; UPDATE ops SET state=0;"))reset.ExecuteNonQuery();
        var invalid=new List<string>();
        using(var scan=Cmd(c,tx,"SELECT id,body,signature FROM ops ORDER BY seq;"))
        using(var rows=scan.ExecuteReader()){
            while(rows.Read()){
                var id=rows.GetString(0);var wire=new SignedChange((byte[])rows[1],(byte[])rows[2]);
                try{
                    if(Protocol.Hash(wire.Body)!=id)throw new CryptographicException("Journal-Hash stimmt nicht.");
                    var body=Protocol.Verify(wire,network,trust);ValidateEnvelope(body);
                }catch(UnauthorizedAccessException){invalid.Add(id);}
            }
        }
        foreach(string id in invalid)SetState(c,tx,id,Receipt.Quarantined);
        Drain(c,tx);
        using var persist=Cmd(c,tx,"INSERT INTO peer_security VALUES(1,$manifest,$tag) ON CONFLICT(id) DO UPDATE SET manifest=excluded.manifest,tag=excluded.tag;",
            ("$manifest",securityPolicy.Save()),("$tag",securityPolicy.Tag));
        persist.ExecuteNonQuery();
    }
}
