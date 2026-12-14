using System.Text.Json;
using Neos;
using Row=Neos.PeerJournal.LegacyMigration.LegacyRow;

namespace Neos.PeerJournal;

internal static class PeerEventAuthorization {
    internal static string Table(RecordEdit edit)=>ReadRow(edit).Table;

    private static Row ReadRow(RecordEdit edit){
        if(edit.Value is null)throw PeerRoleSession.Denied();
        try {
            var row=JsonSerializer.Deserialize<Row>(edit.Value,PeerRoleSession.Strict)??throw PeerRoleSession.Denied();
            if(row.Id!=edit.RecordId||string.IsNullOrEmpty(row.Table)||row.Cells is not {Length:>0 and <=64}||
               row.Cells.Any(c=>c is null||string.IsNullOrEmpty(c.Name))||
               row.Cells.Select(c=>c.Name).Distinct(StringComparer.Ordinal).Count()!=row.Cells.Length)
                throw PeerRoleSession.Denied();
            return row;
        }catch(JsonException){throw PeerRoleSession.Denied();}
    }

    internal static void Verify(ChangeSet body,PeerRoleSession role){
        Dictionary<Guid,(string Table,string Action)> targets=[];
        Dictionary<Guid,(string Table,string Action)> audit=[];
        foreach(var edit in body.Edits){
            if(edit.IsResolution||edit.Value is null)throw PeerRoleSession.Denied();
            var row=ReadRow(edit);
            if(row.Table=="audit"){
                var who=row.Cells.SingleOrDefault(x=>x.Name=="actor");
                var entity=row.Cells.SingleOrDefault(x=>x.Name=="entity");
                var action=row.Cells.SingleOrDefault(x=>x.Name=="kind");
                var target=row.Cells.SingleOrDefault(x=>x.Name=="target");
                if(edit.Parents.Length!=0||who?.Text!=role.Sid||entity?.Text is not string table||
                   action?.Text is not ("Angelegt" or "Bearbeitet")||
                   target?.Reference is not Guid record||target.ParentTable!=table||
                   !audit.TryAdd(record,(table,action.Text)))throw PeerRoleSession.Denied();
                continue;
            }
            var isNew=edit.Parents.Length==0;
            if(AuthorizedPeerData.Restricted.Contains(row.Table)||
              !role.Had(row.Table,PeerPermission.Read|(isNew?PeerPermission.Create:PeerPermission.Update)))
                throw PeerRoleSession.Denied();
            var sheet=Model.Get(row.Table);
            foreach(var field in sheet.Fields){
                var value=row.Cells.SingleOrDefault(x=>x.Name==field.Key)??throw PeerRoleSession.Denied();
                if(field.Kind==Kind.Link&&value.Reference.HasValue&&!role.Had(field.Extra,PeerPermission.Read))
                    throw PeerRoleSession.Denied();
            }
            if(row.Table=="consents"&&row.Cells.Any(x=>x.Name=="status"&&x.Text=="Aufgeklärt"))
                throw PeerRoleSession.Denied();
            targets.Add(edit.RecordId,(row.Table,isNew?"Angelegt":"Bearbeitet"));
        }
        if(targets.Count==0||targets.Count!=audit.Count||
           targets.Any(t=>!audit.TryGetValue(t.Key,out var a)||a!=t.Value))throw PeerRoleSession.Denied();
    }
}
