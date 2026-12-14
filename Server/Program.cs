using System.Net;
using System.Data;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Neos;

if(args is [("--backup" or "--restore-verify"),var original,var destination]){
 byte[]? key=null;
 try{
  key=Convert.FromBase64String(Environment.GetEnvironmentVariable("NEOS_BACKUP_KEY_B64")??"");
  if(args[0]=="--backup"){
   if(Path.GetFileName(original)!="neos-demo.sqlite"||!File.Exists(original))throw new ArgumentException("Erwartet: vorhandene neos-demo.sqlite.");
   var f=Path.GetFullPath(original);
   EncryptedBackup.Create(new Store(f,"DEMO-BACKUP"),Path.GetDirectoryName(f)!,destination,key);
   Console.WriteLine("Verschlüsselte Testdatensicherung vollständig geschrieben.");
  }else{
   if(Path.GetFileName(destination)=="neos-demo.sqlite")throw new ArgumentException("Prüfdatei darf nicht den Namen der aktiven Datenbank tragen.");
   EncryptedBackup.RestoreForVerification(original,destination,key);
   Console.WriteLine("Testwiederherstellung authentifiziert. Datenbank und Fremdschlüssel geprüft.");
  }
  return 0;
 }catch(Exception e){Console.Error.WriteLine("Sicherungsvorgang nicht bestätigt: "+e.Message);return 3;}
 finally{if(key is not null)CryptographicOperations.ZeroMemory(key);}
}
if(args.Length!=1){
 Console.Error.WriteLine("NEOS-Server benötigt den Pfad zur Demo-Konfiguration.");return 2;
}
var config=JsonSerializer.Deserialize<ServerConfig>(File.ReadAllText(args[0]),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})
 ?? throw new InvalidOperationException("Keine Serverkonfiguration.");
if(!IPAddress.TryParse(config.Address,out var addr)||!NetworkBoundary.Private(addr)||config.Port is <1024 or >65535||config.People.Length==0)
 throw new InvalidOperationException("Nur explizite interne Bind-Adresse und zugeordnete Zertifikate zulässig.");
if(Path.GetFileName(config.Database)!="neos-demo.sqlite")throw new InvalidOperationException("Dieser Server akzeptiert nur den vorgesehenen Demo-Datenbanknamen.");
if(config.People.Any(p=>p.Fingerprint.Length!=64||p.Fingerprint.Any(x=>!Uri.IsHexDigit(x))||string.IsNullOrWhiteSpace(p.Actor)|| !new[]{"read","plan","clinical","admin","research"}.Contains(p.Role)))
 throw new InvalidOperationException("Zertifikats- oder Rechtekonfiguration ungültig.");
var identities=config.People.ToDictionary(p=>p.Fingerprint,StringComparer.OrdinalIgnoreCase);
var path=Path.GetFullPath(config.Database);var demo=new Store(path,"DEMO-SERVER");demo.Initialize();demo.Seed();
var tls=X509CertificateLoader.LoadPkcs12FromFile(config.ServerPfx,Environment.GetEnvironmentVariable("NEOS_SERVER_PFX_PASSWORD"),X509KeyStorageFlags.EphemeralKeySet);
if(!tls.HasPrivateKey||!NetworkBoundary.ValidNow(tls))throw new InvalidOperationException("Serverzertifikat ohne Schlüssel oder außerhalb der Gültigkeit.");
var builder=WebApplication.CreateSlimBuilder(Array.Empty<string>());
builder.Logging.ClearProviders();builder.Logging.AddSimpleConsole();
builder.WebHost.ConfigureKestrel(k=>{
 k.Limits.MaxRequestBodySize=64*1024;k.AddServerHeader=false;
 k.Listen(addr,config.Port,listen=>listen.UseHttps(o=>{
  o.ServerCertificate=tls;o.ClientCertificateMode=ClientCertificateMode.RequireCertificate;
  o.ClientCertificateValidation=(cert,_,_)=>NetworkBoundary.ValidNow(cert)&&identities.ContainsKey(NetworkBoundary.Fingerprint(cert));
 }));
});
var app=builder.Build();
app.MapPost("/neos/demo",(HttpContext http,Request req)=>{
 http.Response.Headers.CacheControl="no-store";
 var cert=http.Connection.ClientCertificate;
 if(cert is null||!NetworkBoundary.ValidNow(cert)||!identities.TryGetValue(NetworkBoundary.Fingerprint(cert),out var user))return Results.Unauthorized();
 var store=new Store(path,user.Actor);
 bool Is(params string[] roles)=>roles.Contains(user.Role);
 bool CanRead(string table) => Is("admin","clinical") ||
  (Is("plan","read")&&(table is "appointments" or "patients" or "cases" or "areas" or "wards" or "staff" or "types" or "consents" or "week_rows" or "templates" or "shifts" or "tasks"));
 DataTable ReadFor(ReadKey key)=>Is("read")?store.PlanningRead(key.Table,key.From,key.To):store.Read(key.Table,key.From,key.To);
 Mutation Operation(){
  if(!req.OperationId.HasValue||req.OperationId==Guid.Empty)throw new ArgumentException("Vorgangs-ID fehlt.");
  return new Mutation(req.OperationId.Value,Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(req))));
 }
 bool CanWrite(string table)=>Is("admin")|| (Is("plan","clinical")&&(table is "appointments" or "patients" or "cases" or "consents" or "week_rows" or "shifts" or "tasks"))||
 (Is("clinical")&&(table is "interventions" or "intervention_types" or "participation" or "materials" or "queries"));
 try{
  return req.Op switch {
   "version"=>Results.Json(store.Version()),
   "read" when req.Table is not null&&CanRead(req.Table)=>Results.Json(GridWire.Pack(ReadFor(new(req.Table,req.From,req.To)))),
   "views" when req.Views is {Length:>0 and <=32}=>Results.Json(store.Views(req.Views,CanRead,Is("read"),CanWrite)),
   "audit" when Is("admin")=>Results.Json(GridWire.Pack(store.Audit())),
   "overlaps" when !Is("research")&&req.From.HasValue=>Results.Json(GridWire.Pack(store.Overlaps(req.From.Value))),
   "research" when Is("research")=>Results.Json(GridWire.Pack(store.Aggregate())),
   "research" when Is("admin","clinical")=>Results.Json(GridWire.Pack(store.Research(req.From,req.To,req.Word,req.Include,req.Exclude,req.Study))),
   "export" when user.Export&&Is("admin","research","clinical")=>Results.Json(GridWire.Pack(store.ExportAggregate())),
   "copyweek" when Is("admin","plan","clinical")&&req.From.HasValue=>Results.Json(store.CopyWeek(req.From.Value,req.Template,Operation())),
   "save" when req.Table is not null&&req.Fields is not null&&CanWrite(req.Table)=>Saved(),
   "batch" when req.Table is not null&&req.Batch is not null&&CanWrite(req.Table)=>Results.Json(store.SaveBatch(req.Table,req.Batch,Operation())),
   "delete" when req.Table is not null&&req.Id.HasValue&&CanWrite(req.Table)=>Deleted(),
   _=>Results.StatusCode(403),
  };
 }catch(Conflict){return Results.Conflict();}
 catch(Exception x)when(x is ArgumentException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException){return Results.BadRequest();}
 IResult Saved(){store.Save(req.Table!,req.Id,req.Rev,req.Fields!,Operation());return Results.Json(true);}
 IResult Deleted(){store.Delete(req.Table!,req.Id!.Value,req.Rev,Operation());return Results.Json(true);}
});
await app.RunAsync();
return 0;
sealed record Person(string Fingerprint,string Actor,string Role,bool Export=false);
sealed record ServerConfig(string Address,int Port,string ServerPfx,string Database,Person[] People);
