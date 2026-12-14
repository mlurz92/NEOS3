using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Neos;
public interface IData {
 void Save(string table,long? id,long expected,IReadOnlyDictionary<string,string?> fields);
 int SaveBatch(string table,IReadOnlyList<BatchRow> rows);
 void Delete(string table,long id,long expected);
 DataTable Read(string table, DateOnly? from=null, DateOnly? to=null);
 DataTable Audit();
 DataTable Overlaps(DateOnly date);
 DataTable Research(DateOnly? from,DateOnly? to,string word,string include,string exclude,StudyFilter? filter=null);
 DataTable ExportAggregate();
 int CopyWeek(DateOnly date,string template);
 void Backup(string destination);
}
public sealed record StudyFilter(int? MinAge=null,int? MaxAge=null,long? Type=null,long? Staff=null,long? Role=null);
public sealed record Request(string Op, string? Table=null,long? Id=null,long Rev=0,Dictionary<string,string?>? Fields=null,DateOnly? From=null,DateOnly? To=null,string Word="",string Include="",string Exclude="",string Template="",Guid? OperationId=null,ReadKey[]? Views=null,StudyFilter? Study=null,BatchRow[]? Batch=null);
public sealed record ReadKey(string Table,DateOnly? From=null,DateOnly? To=null);
public sealed record ReadView(ReadKey Key,GridWire? Payload,bool MayWrite=false);
public sealed record GridWire(string[] Columns, object?[][] Rows) {
 public static GridWire Pack(DataTable t)=>new(t.Columns.Cast<DataColumn>().Select(c=>c.ColumnName).ToArray(),
  t.Rows.Cast<DataRow>().Select(r=>r.ItemArray.Select(o=>o==DBNull.Value?null:o).ToArray()).ToArray());
 public DataTable Unpack(){
  var t=new DataTable();foreach(var c in Columns)t.Columns.Add(c,typeof(object));
  foreach(var row in Rows)t.Rows.Add(row.Select(Value).ToArray());
  return t;
 }
 static object? Value(object? o)=>o is JsonElement q?q.ValueKind switch {JsonValueKind.Number when q.TryGetInt64(out long v)=>v,JsonValueKind.Number=>q.GetDouble(),JsonValueKind.String=>q.GetString(),JsonValueKind.True=>true,JsonValueKind.False=>false,JsonValueKind.Null=>null,_=>throw new InvalidDataException("Ungültiges Tabellenfeld")}:o;
}
public static class NetworkBoundary {
 public static bool Private(IPAddress ip){
  if(ip.IsIPv4MappedToIPv6)ip=ip.MapToIPv4();
  if(IPAddress.IsLoopback(ip))return true;
  if(ip.AddressFamily==AddressFamily.InterNetwork){var b=ip.GetAddressBytes();return b[0]==10||b[0]==172&&b[1] is >=16 and <=31||b[0]==192&&b[1]==168;}
  var a=ip.GetAddressBytes();return (a[0]&254)==252;
 }
 public static string Fingerprint(X509Certificate2 c)=>c.GetCertHashString(HashAlgorithmName.SHA256);
 public static bool ValidNow(X509Certificate2 c)=>c.NotBefore.ToUniversalTime()<=DateTime.UtcNow&&DateTime.UtcNow<=c.NotAfter.ToUniversalTime();
}
public sealed record LanConfig(string Endpoint,string ClientSha256);
public sealed class LanStore: IData,IDisposable {
 readonly HttpClient http;readonly X509Certificate2 cert;
 public LanStore(LanConfig cfg,X509Certificate2 certificate){
  cert=certificate;
  if(!Uri.TryCreate(cfg.Endpoint,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.UserInfo!=""||uri.Query!=""||uri.Fragment!=""||uri.AbsolutePath!="/")
   throw new ArgumentException("Klinikserver muss eine HTTPS-Basisadresse ohne Pfad oder Zugangsdaten sein.");
  var h=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,PooledConnectionLifetime=TimeSpan.FromMinutes(3),ConnectTimeout=TimeSpan.FromSeconds(4)};
  h.SslOptions.ClientCertificates=new X509CertificateCollection{cert};
  h.ConnectCallback=async (ctx,ct)=>{
   var ips=await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host,ct);
   if(ips.Length==0||ips.Any(ip=>!NetworkBoundary.Private(ip)))throw new InvalidOperationException("NEOS akzeptiert nur intranet-interne IP-Adressen.");
   Exception? last=null;
   foreach(var ip in ips){var s=new Socket(ip.AddressFamily,SocketType.Stream,ProtocolType.Tcp);try{await s.ConnectAsync(new IPEndPoint(ip,ctx.DnsEndPoint.Port),ct);return new NetworkStream(s,ownsSocket:true);}catch(Exception e){s.Dispose();last=e;}}
   throw new IOException("Klinikserver nicht erreichbar.",last);
  };
  http=new HttpClient(h){BaseAddress=uri,Timeout=TimeSpan.FromSeconds(6),MaxResponseContentBufferSize=24*1024*1024};
 }
 public static LanStore Windows(LanConfig cfg){
  if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
  using var bag=new X509Store(StoreName.My,StoreLocation.CurrentUser);bag.Open(OpenFlags.ReadOnly);
  var c=bag.Certificates.Cast<X509Certificate2>().FirstOrDefault(c=>c.HasPrivateKey&&NetworkBoundary.ValidNow(c)&&string.Equals(NetworkBoundary.Fingerprint(c),cfg.ClientSha256,StringComparison.OrdinalIgnoreCase));
  return new(cfg,c??throw new InvalidOperationException("Das zugewiesene NEOS-Clientzertifikat fehlt im Windows-Benutzerkonto."));
 }
 T Call<T>(Request req) {
  // Retrying a mutation is safe only with the exact same operation identifier and body.
  if(req.Op is "save" or "delete" or "copyweek" or "batch")req=req with{OperationId=Guid.NewGuid()};
  int attempts=req.OperationId.HasValue?2:1;
  for(int i=0;;i++){
   try {
    using var r=http.PostAsJsonAsync("neos/demo",req).GetAwaiter().GetResult();
    if(r.StatusCode==HttpStatusCode.Conflict)throw new Conflict();
    if(r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)throw new UnauthorizedAccessException("Für diese NEOS-Aktion fehlt die Berechtigung.");
    if(r.StatusCode==HttpStatusCode.BadRequest)throw new ArgumentException("Der Server hat die Änderung abgelehnt. Eingaben und Verknüpfungen prüfen.");
    if(!r.IsSuccessStatusCode)throw new IOException("Der Klinikserver hat den Vorgang nicht bestätigt.");
    return r.Content.ReadFromJsonAsync<T>().GetAwaiter().GetResult()??throw new IOException("Antwort des Klinikservers war leer.");
   }catch(Exception e)when(e is HttpRequestException or TaskCanceledException or JsonException){
    if(i+1==attempts)throw new IOException("Der Klinikserver ist nicht erreichbar oder bestätigt den Vorgang nicht. Vor erneutem Speichern den aktuellen Stand prüfen.",e);
   }
  }
 }
 public long Version()=>Call<long>(new("version"));
 public void Save(string table,long? id,long expected,IReadOnlyDictionary<string,string?> fields)=>Call<bool>(new("save",table,id,expected,new(fields)));
 public int SaveBatch(string table,IReadOnlyList<BatchRow> rows)=>Call<int>(new("batch",table,Batch:rows.ToArray()));
 public void Delete(string table,long id,long expected)=>Call<bool>(new("delete",table,id,expected));
 public DataTable Read(string table,DateOnly? from=null,DateOnly? to=null)=>Call<GridWire>(new("read",table,From:from,To:to)).Unpack();
 public DataTable Audit()=>Call<GridWire>(new("audit")).Unpack();
 public DataTable Overlaps(DateOnly date)=>Call<GridWire>(new("overlaps",From:date)).Unpack();
 public DataTable Research(DateOnly? from,DateOnly? to,string word,string include,string exclude,StudyFilter? filter=null)=>Call<GridWire>(new("research",From:from,To:to,Word:word,Include:include,Exclude:exclude,Study:filter)).Unpack();
 public DataTable ExportAggregate()=>Call<GridWire>(new("export")).Unpack();
 public ReadView[] FetchViews(ReadKey[] keys)=>Call<ReadView[]>(new("views",Views:keys));
 public int CopyWeek(DateOnly date,string template)=>Call<int>(new("copyweek",From:date,Template:template));
 public void Backup(string destination)=>throw new InvalidOperationException("Sicherung im zentralen Betrieb wird auf dem Server durch die IT verwaltet.");
 public void Dispose(){http.Dispose();cert.Dispose();}
}
