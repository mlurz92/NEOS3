using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Neos;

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
 bool CanWrite(string table)=>Is("admin")|| (Is("plan","clinical")&&(table is "appointments" or "patients" or "cases" or "consents" or "week_rows" or "shifts" or "tasks" or "queries"))||
 (Is("clinical")&&(table is "interventions" or "intervention_types" or "participation" or "materials"));
 try{
  return req.Op switch {
   "version"=>Results.Json(store.Version()),
   "read" when !Is("research")=>Results.Json(GridWire.Pack(store.Read(req.Table??"",req.From,req.To))),
   "audit" when Is("admin")=>Results.Json(GridWire.Pack(store.Audit())),
   "overlaps" when !Is("research")&&req.From.HasValue=>Results.Json(GridWire.Pack(store.Overlaps(req.From.Value))),
   "research" when Is("admin","research","clinical")=>Results.Json(GridWire.Pack(store.Research(req.From,req.To,req.Word,req.Include,req.Exclude))),
   "copyweek" when Is("admin","plan","clinical")&&req.From.HasValue=>Results.Json(store.CopyWeek(req.From.Value,req.Template)),
   "save" when req.Table is not null&&req.Fields is not null&&CanWrite(req.Table)=>Saved(),
   "delete" when req.Table is not null&&req.Id.HasValue&&CanWrite(req.Table)=>Deleted(),
   _=>Results.StatusCode(403),
  };
 }catch(Conflict){return Results.Conflict();}
 catch(Exception x)when(x is ArgumentException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException){return Results.BadRequest();}
 IResult Saved(){store.Save(req.Table!,req.Id,req.Rev,req.Fields!);return Results.Json(true);}
 IResult Deleted(){store.Delete(req.Table!,req.Id!.Value,req.Rev);return Results.Json(true);}
});
await app.RunAsync();
return 0;
sealed record Person(string Fingerprint,string Actor,string Role);
sealed record ServerConfig(string Address,int Port,string ServerPfx,string Database,Person[] People);
