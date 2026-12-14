#if NEOS_CIPHER
using System.IO;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Neos.PeerJournal;

namespace Neos.Desktop;

// Protected candidate startup. Only provisioned synthetic profiles, no legacy or plaintext fallback.
internal static class ProtectedPeerStart {
 const string TestDomain="neos3-protected-synthetic-v1";
 internal sealed record Profile(string Domain,Guid Network,string TlsCertificate,string AuthorCertificate,int Port,
     LocalPeerRuntime.Peer[] Registered,DeviceGrant[] DeviceGrants,string? BindAddress=null);
 private sealed record Session(Journal Journal,LocalPeerRuntime Runtime,PeerModuleData Data,ECDsa Author,
     X509Certificate2 SigningCertificate,X509Certificate2 TlsCertificate):IAsyncDisposable {
    public async ValueTask DisposeAsync(){
     try{await Runtime.DisposeAsync().ConfigureAwait(false);}
     finally{Journal.Dispose();Author.Dispose();SigningCertificate.Dispose();TlsCertificate.Dispose();}
    }
 }

 public static int Run(Application app){
    var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NEOS3","Peer-Testprofil");
    app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
    using var cancellation=new CancellationTokenSource();
    Task<Session>? opening=null;
    var notice=new TextBlock{Text="Geschütztes Peer-Testprofil wird geprüft …",Margin=new(12),TextWrapping=TextWrapping.Wrap,FontSize=15};
    var proceed=new Button{Content="Mit lokalem fiktivem Stand fortfahren",Visibility=Visibility.Collapsed,Margin=new(12),Padding=new(8)};
    var screen=new StackPanel{Margin=new(14)};
    screen.Children.Add(notice);screen.Children.Add(proceed);
    var splash=new Window{Title="NEOS3 · geschützter Peer-Teststart",Width=570,Height=245,MinWidth=480,Content=screen,
        WindowStartupLocation=WindowStartupLocation.CenterScreen};
    bool handingOver=false;
    splash.Closed+=(_,_)=>{if(!handingOver){ cancellation.Cancel();app.Shutdown(); }};
    splash.ContentRendered+=async (_,_)=>{
     if(opening is not null)return;
     opening=Task.Run(()=>Open(root,FindLocalCertificate),cancellation.Token);
     try{
      var session=await opening;
      var round=await session.Runtime.FirstRound.WaitAsync(cancellation.Token);
      if(cancellation.IsCancellationRequested)return;
      if(round.AllConfiguredHorizonsReached){ShowModuleWindow(session);return;}
      notice.Text="Kein vollständiger Abgleich mit den konfigurierten Test-Peers. Der lokale Stand ist verschlüsselt, aber nur für fiktive Daten.";
      proceed.Visibility=Visibility.Visible;
      proceed.Click+=(_,_)=>ShowModuleWindow(session);
     }catch(OperationCanceledException) when(cancellation.IsCancellationRequested){}
     catch(Exception){
      notice.Text="Geschützter Teststart gesperrt. Profil, Windows-Zertifikate, Schlüssel und Peer-Journal müssen gemeinsam bereitgestellt sein. Es wurde kein Ersatz-Datenbestand geöffnet.";
     }
    };
    void ShowModuleWindow(Session session){
     if(handingOver||cancellation.IsCancellationRequested)return;
     var window=new MainWindow(session.Data,session.Runtime){Title="NEOS3 · Geschützter Peer-Test · Fiktive Daten"};
     window.Closed+=(_,_)=>app.Shutdown();
     handingOver=true;
     app.MainWindow=window;
     window.Show();
     splash.Close();
    }
    try{return app.Run(splash);}
    finally{
     cancellation.Cancel();
     if(opening is not null){
      try{opening.GetAwaiter().GetResult().DisposeAsync().AsTask().GetAwaiter().GetResult();}
      catch(Exception){/* fail-closed startup already displayed the safe message; no key or path logging */}
     }
    }
 }

 internal static int Smoke(string report){
    string root=Path.Combine(Path.GetTempPath(),"neos3-protected-start-"+Guid.NewGuid().ToString("N"));
    var lines=new List<string>();
    Directory.CreateDirectory(root);
    try{
     try{Open(root,_=>throw new InvalidOperationException("Profilprüfung muss vor Zertifikatszugriff liegen."));
         throw new InvalidOperationException("Start mit fehlendem Profil war möglich.");}
     catch(FileNotFoundException){
      if(File.Exists(Path.Combine(root,"peer.sqlite")))throw new InvalidOperationException("Fehlendes Profil erzeugte eine Datenbank.");
      lines.Add("OK Geschützter Start: keine Ersatzdatenbank bei fehlender Bereitstellung");
     }
     Guid network=Guid.NewGuid(), ns=Guid.NewGuid();
     using var author=ECDsa.Create(ECCurve.NamedCurves.nistP256);
     using var tlsRsa=RSA.Create(2048);
     using var signer=TestCertificate(new CertificateRequest("CN=NEOS Protected Test Author",author,HashAlgorithmName.SHA256));
     using var tls=TestCertificate(new CertificateRequest("CN=NEOS Protected Test TLS",tlsRsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
     int port=17000+RandomNumberGenerator.GetInt32(40000);
     DeviceGrant[] grants=[new(author.ExportSubjectPublicKeyInfo(),true,true,true)];
     var profile=new Profile(TestDomain,network,Pin(tls),Pin(signer),port,[],grants,"127.0.0.1");
     var clean=JsonSerializer.SerializeToUtf8Bytes(profile);
     try{File.WriteAllBytes(Path.Combine(root,"activation.dpapi"),
        ProtectedData.Protect(clean,"NEOS3-protected-peer-profile-v1"u8.ToArray(),DataProtectionScope.CurrentUser));}
     finally{CryptographicOperations.ZeroMemory(clean);}
     string keyPath=Path.Combine(root,"peer.key.dpapi");
     WindowsPeerKey.Generate(keyPath,network);
     byte[] dbKey=WindowsPeerKey.Read(keyPath,network);
     byte[] archiveKey=RandomNumberGenerator.GetBytes(32);
     try{
      var source=Path.Combine(root,"demo-source.sqlite");
      var archive=Path.Combine(root,"demo-source.aes");
      var legacy=new Neos.Store(source,"DEMO Schutzprüfung");legacy.Initialize();legacy.Seed();
      var plan=LegacyMigration.Inspect(source,network,ns);
      LegacyMigration.SaveIndependentArchive(source,plan,archive,archiveKey);
      using var seeded=Journal.OpenEncrypted(Path.Combine(root,"peer.sqlite"),network,grants,dbKey);
      LegacyMigration.ApplyApprovedArchive(seeded,author,plan,archive,archiveKey);
     }finally{CryptographicOperations.ZeroMemory(dbKey);CryptographicOperations.ZeroMemory(archiveKey);}
     var session=Open(root,pin=>{
      // The fixture uses an in-memory generated certificate as its source; the
      // resulting CurrentUser key is not made exportable or exported again.
      var bytes=(pin==Pin(signer)?signer:tls).Export(X509ContentType.Pkcs12);
      try{return X509CertificateLoader.LoadPkcs12(bytes,"",X509KeyStorageFlags.UserKeySet);}
      finally{CryptographicOperations.ZeroMemory(bytes);}
     });
     try{
      var first=session.Runtime.FirstRound.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
      if(first.AllConfiguredHorizonsReached||session.Data.Read("patients").Rows.Count<1)
       throw new InvalidOperationException("Geschützter Offline-Start meldet falschen Stand.");
      lines.Add("OK Geschützter Start: gültiger Windows-Umschlag und verschlüsselte Fachreplik geöffnet");
      lines.Add("OK Geschützter Start: fehlende Gegenstellen bleiben als Teilstand erkennbar");
      session.Data.Save("tasks",null,0,new Dictionary<string,string?>{
       ["title"]="DEMO verschlüsselt gespeichert",["day"]="2030-01-07",["status"]="Offen",["priority"]="Normal"});
      if(!session.Data.Read("tasks").Rows.Cast<System.Data.DataRow>().Any(r=>Equals(r["title"],"DEMO verschlüsselt gespeichert")))
       throw new InvalidOperationException("Geschützter Fachschreibpfad ist nicht lesbar.");
      lines.Add("OK Geschützter Start: Fachänderung mit Windows-Geräteschlüssel im Journal gespeichert");
     }finally{session.DisposeAsync().AsTask().GetAwaiter().GetResult();}
     File.WriteAllLines(report,lines);return 0;
    }catch(Exception e){File.WriteAllText(report,"FAILED: "+e);return 2;}
    finally{Directory.Delete(root,true);}
 }
 private static string Pin(X509Certificate2 cert)=>cert.GetCertHashString(HashAlgorithmName.SHA256);
 private static X509Certificate2 TestCertificate(CertificateRequest request)=>
    request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-3),DateTimeOffset.UtcNow.AddHours(2));

 private static Session Open(string root,Func<string,X509Certificate2> certificates){
    string activation=ProtectedLocalPath.FileAt(Path.Combine(root,"activation.dpapi"));
    var profile=ReadProfile(activation);
    if(profile.Domain!=TestDomain||profile.Network==Guid.Empty||profile.Port is <1024 or >65535
       ||profile.Registered is null||profile.DeviceGrants is not {Length:>0 and <=20}
       ||!Finger(profile.TlsCertificate)||!Finger(profile.AuthorCertificate)||
       string.Equals(profile.TlsCertificate,profile.AuthorCertificate,StringComparison.Ordinal))
     throw new AuthenticationException("Ungültiges geschütztes Testprofil.");
    X509Certificate2? signing=null,tls=null;ECDsa? author=null;Journal? journal=null;LocalPeerRuntime? runtime=null;
    try{
     signing=certificates(profile.AuthorCertificate);
     tls=certificates(profile.TlsCertificate);
     if (Pin(signing)!=profile.AuthorCertificate||Pin(tls)!=profile.TlsCertificate)
      throw new AuthenticationException("Zertifikatsfingerabdruck weicht von der lokalen Konfiguration ab.");
     author=signing.GetECDsaPrivateKey()??throw new AuthenticationException("Kein lokaler Signaturschlüssel.");
     if(!profile.DeviceGrants.Any(g=>g.CanWrite&&g.PublicKey is not null&&
        g.PublicKey.AsSpan().SequenceEqual(author.ExportSubjectPublicKeyInfo())))
      throw new AuthenticationException("Lokaler Autor fehlt in der Gerätefreigabe.");
     string database=Path.Combine(root,"peer.sqlite");
     byte[] key=WindowsPeerKey.Read(Path.Combine(root,"peer.key.dpapi"),profile.Network);
     try{journal=Journal.OpenEncrypted(database,profile.Network,profile.DeviceGrants,key,requireExisting:true);}
     finally{CryptographicOperations.ZeroMemory(key);}
     var data=new PeerModuleData(journal,author,"DEMO geschützter Test");
     // Refuse to show an unverified bootstrap, an empty standby, or a projected conflict.
     _=data.Read("patients");
     runtime=new LocalPeerRuntime(profile.Port,journal,tls,profile.Registered,bindAddress:profile.BindAddress);
     return new(journal,runtime,data,author,signing,tls);
    }catch{
     try{runtime?.DisposeAsync().AsTask().GetAwaiter().GetResult();}
     finally{journal?.Dispose();author?.Dispose();signing?.Dispose();tls?.Dispose();}
     throw;
    }
 }
 private static Profile ReadProfile(string path){
    using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
    if(file.Length is <24 or >65536)throw new IOException("Ungültige Testprofillänge.");
    byte[] blob=new byte[(int)file.Length];file.ReadExactly(blob);
    byte[] clean=ProtectedData.Unprotect(blob,"NEOS3-protected-peer-profile-v1"u8.ToArray(),DataProtectionScope.CurrentUser);
    try{return JsonSerializer.Deserialize<Profile>(clean)??throw new IOException("Geschütztes Profil ist leer.");}
    finally{CryptographicOperations.ZeroMemory(clean);}
 }
 private static X509Certificate2 FindLocalCertificate(string pin){
    using var store=new X509Store(StoreName.My,StoreLocation.CurrentUser);
    store.Open(OpenFlags.ReadOnly);
    var now=DateTime.UtcNow;
    X509Certificate2? found=null;
    foreach(var cert in store.Certificates){
     if(found is null&&cert.HasPrivateKey&&cert.NotBefore.ToUniversalTime()<=now&&cert.NotAfter.ToUniversalTime()>=now&&
        string.Equals(cert.GetCertHashString(HashAlgorithmName.SHA256),pin,StringComparison.Ordinal))found=cert;
     else cert.Dispose();
    }
    return found??throw new AuthenticationException("Registriertes Windows-Zertifikat nicht verfügbar.");
 }
 private static bool Finger(string pin)=>pin is { Length:64 }&&pin.All(ch=>ch is >= 'A' and <= 'F' or >= '0' and <= '9');
}
#endif
