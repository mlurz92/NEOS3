using System.Data;
using System.Security.Cryptography;
using Neos;

namespace Neos.PeerJournal;

// Functional gateway for a verified Windows user. No proof of current peer
// policy synchronization exists yet, so only safe test-mode actions are exposed.
public sealed class AuthorizedPeerData : IData {
    private readonly PeerModuleData data;
    private readonly Journal journal;
    private readonly Action? demandFreshness;
    public PeerRoleSession Session {get;}
    internal static readonly HashSet<string> Restricted=new(StringComparer.Ordinal) {
        "areas","wards","staff","types","roles","makers","device_categories","devices","templates"
    };

    public AuthorizedPeerData(Journal journal,ECDsa device,PeerRoleSession session,Action? demandFreshness=null){
        session.DemandActive();
        if(journal.Network!=session.Network||Protocol.Identity(device)!=session.Device)throw PeerRoleSession.Denied();
        this.journal=journal;this.demandFreshness=demandFreshness;
        journal.DemandRole(session);
        Session=session;
        data=new(journal,device,session.Sid,DemandLive,
            journal.SecurityTag is null?null:session.AuthorizeEvent);
    }
    private void DemandLive(){Session.DemandActive();demandFreshness?.Invoke();}
    private bool IsFresh(){try{DemandLive();return true;}catch(UnauthorizedAccessException){return false;}}
    public bool MayRead(string table)=>IsFresh()&&Session.Has(table,PeerPermission.Read);
    public bool MayCreate(string table)=>MayMutate(table,PeerPermission.Create);
    public bool MayUpdate(string table)=>MayMutate(table,PeerPermission.Update);
    private bool MayMutate(string table,PeerPermission action)=>IsFresh()&&!Restricted.Contains(table)&&Session.Has(table,PeerPermission.Read|action);
    public void ValidateProjection(){Session.DemandActive();data.ValidateProjection();Session.DemandActive();}
    public void SecurityStatus(){DemandLive();journal.CheckSecurityStatus();DemandLive();}
    public long Revision(){DemandLive();return data.Revision();}
    private T WhileActive<T>(Func<T> query){DemandLive();var result=query();DemandLive();return result;}
    public DataTable Read(string table,DateOnly? from=null,DateOnly? to=null){
        Session.Demand(table,PeerPermission.Read);
        return WhileActive(()=>data.Read(table,from,to));
    }
    public DataTable Audit(){Session.Demand(PeerSpecial.Audit);return WhileActive(data.Audit);}
    public DataTable AggregateView(){Session.Demand(PeerSpecial.Aggregate);return WhileActive(data.ReadAggregate);}
    public DataTable Overlaps(DateOnly date){
        Session.Demand("appointments",PeerPermission.Read);
        return WhileActive(()=>data.Overlaps(date));
    }
    public DataTable Research(DateOnly? from,DateOnly? to,string word,string include,string exclude,StudyFilter? filter=null)
        =>throw PeerRoleSession.Denied();
    public DataTable ExportAggregate()=>throw PeerRoleSession.Denied();
    public void Backup(string destination)=>throw PeerRoleSession.Denied();
    public void Delete(string table,long id,long expected)=>throw PeerRoleSession.Denied();

    public void Save(string table,long? id,long expected,IReadOnlyDictionary<string,string?> fields){
        if(!MayMutate(table,id.HasValue?PeerPermission.Update:PeerPermission.Create))throw PeerRoleSession.Denied();
        var copy=new Dictionary<string,string?>(fields,StringComparer.Ordinal);
        CheckAllowedFields(table,copy);
        data.Save(table,id,expected,copy);
    }
    public int SaveBatch(string table,IReadOnlyList<BatchRow> rows){
        if(!MayUpdate(table))throw PeerRoleSession.Denied();
        if(rows.Count>TableBatch.Limit)throw new ArgumentException("Zu viele Zeilen für einen Fachvorgang.");
        var copy=rows.Select(r=>r with {Values=new(r.Values,StringComparer.Ordinal)}).ToArray();
        foreach(var row in copy)CheckAllowedFields(table,row.Values);
        return data.SaveBatch(table,copy);
    }
    public int CopyWeek(DateOnly date,string template){
        // Vorlage übernehmen kann bestehende Zeilen überschreiben; ohne
        // synchronisierten Rollenstand bleibt diese Kombination gesperrt.
        throw PeerRoleSession.Denied();
    }
    private void CheckAllowedFields(string table,IReadOnlyDictionary<string,string?> fields){
        foreach(var field in Model.Get(table).Fields)
            if(field.Kind==Kind.Link&&fields.TryGetValue(field.Key,out string? value)&&
               !string.IsNullOrWhiteSpace(value)&&!MayRead(field.Extra))throw PeerRoleSession.Denied();
        if(table=="consents"&&fields.GetValueOrDefault("status")?.Trim() is "Aufgeklärt")
            throw PeerRoleSession.Denied();
    }
}
