using System.Data;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Neos.PeerJournal;

namespace Neos.Desktop;

// Isolated, synthetic end-to-end entry point, not the normal startup or a clinical setting.
internal static class PeerModuleShell {
 internal static int Smoke(Application app,string result){
  string folder=Path.Combine(Path.GetTempPath(),"neos3-module-shell-"+Guid.NewGuid().ToString("N"));
  byte[] key=RandomNumberGenerator.GetBytes(32);
  try{
   Directory.CreateDirectory(folder);
   using var device=ECDsa.Create(ECCurve.NamedCurves.nistP256);
   using var colleague=ECDsa.Create(ECCurve.NamedCurves.nistP256);
   using var certA=PeerTrial.Cert();using var certB=PeerTrial.Cert();
   var ports=PeerTrial.Ports();
   var aAddr=new LocalPeerRuntime.Peer(LoopbackLink.Pin(certA),ports[0]);
   var bAddr=new LocalPeerRuntime.Peer(LoopbackLink.Pin(certB),ports[1]);
   string source=Path.Combine(folder,"fiktiv-alt.sqlite"),archive=Path.Combine(folder,"fiktiv.aes");
   var legacy=new Store(source,"DEMO Modulprüfung");
   legacy.Initialize();legacy.Seed();
   var network=Guid.NewGuid();
   var approved=LegacyMigration.Inspect(source,network,Guid.NewGuid());
   LegacyMigration.SaveIndependentArchive(source,approved,archive,key);
   DeviceGrant[] accepted=[new(device.ExportSubjectPublicKeyInfo(),true,true,true),new(colleague.ExportSubjectPublicKeyInfo(),true,true)];
   var journal=new Journal(Path.Combine(folder,"fiktiv-peer.sqlite"),network,accepted);
   var other=new Journal(Path.Combine(folder,"fiktiv-gegenstelle.sqlite"),network,accepted);
   LegacyMigration.ApplyApprovedArchive(journal,device,approved,archive,key);
   var backed=new PeerModuleData(journal,device,"DEMO Peer-Module");
   var remote=new PeerModuleData(other,colleague,"DEMO Gegenstelle");
   var a=new LocalPeerRuntime(aAddr.Port,journal,certA,[bAddr],TimeSpan.FromMilliseconds(150));
   try{
    var b=new LocalPeerRuntime(bAddr.Port,other,certB,[aAddr],TimeSpan.FromMilliseconds(150));
    try{
     var w=new MainWindow(backed){Title="NEOS3 · Peer-Fachmodule · Fiktiver Test",ShowInTaskbar=false,Left=-1600};
     w.ContentRendered+=async (_,_)=>{
      try{
       using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(24));
       await Task.Run(async ()=>{
        while(true){
         limit.Token.ThrowIfCancellationRequested();
         try { if(remote.Read("tasks").Rows.Count>0)break; }
         catch(InvalidDataException) { }
         await Task.Delay(100,limit.Token);
        }
        remote.Save("tasks",null,0,new Dictionary<string,string?>{
          ["title"]="DEMO Gegenstelle im Fachmodul",["day"]="2030-01-07",["priority"]="Normal",["status"]="Offen"});
        while(!backed.Read("tasks").Rows.Cast<DataRow>().Any(r=>Equals(r["title"],"DEMO Gegenstelle im Fachmodul")))
         await Task.Delay(80,limit.Token);
       },limit.Token);
       var lines=await w.SmokeScreens();
       File.WriteAllLines(result,lines.Prepend("OK Peer-Fachmodule: direkte Gegenstelle schreibt in gemeinsame relationale Sicht"));
       app.Shutdown(0);
      }catch(Exception error){File.WriteAllText(result,"FAILED: "+error);app.Shutdown(2);}
     };
     return app.Run(w);
    }finally{b.DisposeAsync().AsTask().GetAwaiter().GetResult();}
   }finally{a.DisposeAsync().AsTask().GetAwaiter().GetResult();}
  }catch(Exception e){File.WriteAllText(result,"FAILED: "+e);return 3;}
  finally{
   CryptographicOperations.ZeroMemory(key);
   if(Directory.Exists(folder))Directory.Delete(folder,true);
  }
 }
}
