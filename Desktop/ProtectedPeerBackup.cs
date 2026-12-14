#if NEOS_CIPHER
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Neos.PeerJournal;

namespace Neos.Desktop;

// Provisioned in a protected *synthetic* profile, not a medical-data export or
// a Windows service. No recovery key, archive path or patient data in the UI.
internal sealed class ProtectedPeerBackup : IAsyncDisposable {
    private sealed record Receipt(Guid Network,DateTimeOffset Completed,string File,long Length);
    private readonly Journal journal;
    private readonly Guid network;
    private readonly string root,destination;
    private readonly TimeSpan interval;
    private readonly CancellationTokenSource stop=new();
    private Task? loop;
    private string status="Sicherung wartet";
    public string Status=>Volatile.Read(ref status);
    internal ProtectedPeerBackup(Journal journal,Guid network,string root,string destination,int hours){
        this.journal=journal;this.network=network;this.root=Path.GetFullPath(root);
        this.destination=Path.GetFullPath(destination);
        if(hours is <1 or >168||IsChildOf(this.root,this.destination)||IsChildOf(this.destination,this.root))
            throw new ArgumentException("Ungültiges oder nicht getrenntes Sicherungsziel.");
        interval=TimeSpan.FromHours(hours);
    }
    private static bool IsChildOf(string parent,string child){
        string relative=Path.GetRelativePath(parent,child);
        return !Path.IsPathRooted(relative)&&relative!=".."&&!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
    }
    private byte[] Entropy()=>Encoding.UTF8.GetBytes("NEOS3-backup-receipt-v1:"+network.ToString("N"));
    internal void Start(){
        if(loop is not null)throw new InvalidOperationException("Sicherungszyklus läuft bereits.");
        loop=Task.Run(Run);
    }
    private async Task Run(){
        try{
            while(!stop.IsCancellationRequested){
                try{RunOnce(stop.Token);}
                catch(OperationCanceledException) when(stop.IsCancellationRequested){break;}
                catch(Exception){Volatile.Write(ref status,"Sicherung nicht bestätigt");}
                await Task.Delay(TimeSpan.FromMinutes(1),stop.Token).ConfigureAwait(false);
            }
        }catch(OperationCanceledException) when(stop.IsCancellationRequested){}
    }
    internal bool RunOnce(CancellationToken token){
        token.ThrowIfCancellationRequested();
        DateTimeOffset now=DateTimeOffset.UtcNow;
        string marker=ProtectedLocalPath.FileAt(Path.Combine(root,"peer-backup-receipt.dpapi"));
        var prior=ReadReceipt(marker);
        if(prior is not null){
            if(prior.Completed>now)throw new InvalidDataException("Uhrzeit widerspricht dem letzten Sicherungsbeleg.");
            string old=ProtectedLocalPath.FileAt(Path.Combine(destination,prior.File));
            var existing=new FileInfo(old);
            if(existing.Exists&&existing.Length==prior.Length&&now-prior.Completed<interval){
                Volatile.Write(ref status,"Sicherung aktuell");return false;
            }
        }
        string name="NEOS3-"+now.ToString("yyyyMMdd'T'HHmmss'Z'",System.Globalization.CultureInfo.InvariantCulture)+
            "-"+Guid.NewGuid().ToString("N")+".neosbackup";
        string path=ProtectedLocalPath.FileAt(Path.Combine(destination,name));
        Volatile.Write(ref status,"Sicherung läuft");
        byte[] key=WindowsPeerKey.Read(Path.Combine(root,"backup.key.dpapi"),network);
        try{journal.CreatePeerBackup(path,key,token);}
        finally{CryptographicOperations.ZeroMemory(key);}
        var info=new FileInfo(path);
        if(!info.Exists||info.Length<=0)throw new IOException("Keine bestätigte Sicherungsdatei.");
        WriteReceipt(marker,new(network,DateTimeOffset.UtcNow,name,info.Length));
        Volatile.Write(ref status,"Sicherung bestätigt");return true;
    }
    private Receipt? ReadReceipt(string file){
        FileStream input;
        try{input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);}
        catch(FileNotFoundException){return null;}
        using(input){
            if(input.Length is <24 or >8192)throw new InvalidDataException("Ungültiger Sicherungsbeleg.");
            byte[] encrypted=new byte[(int)input.Length];input.ReadExactly(encrypted);
            byte[] raw=ProtectedData.Unprotect(encrypted,Entropy(),DataProtectionScope.CurrentUser);
            try{
                var receipt=JsonSerializer.Deserialize<Receipt>(raw)??throw new InvalidDataException("Sicherungsbeleg fehlt.");
                if(receipt.Network!=network||receipt.Length<=0||receipt.File is not {Length:>0 and <=128}||
                   Path.GetFileName(receipt.File)!=receipt.File||!receipt.File.StartsWith("NEOS3-",StringComparison.Ordinal)||
                   !receipt.File.EndsWith(".neosbackup",StringComparison.Ordinal))
                      throw new InvalidDataException("Ungültiger Sicherungsbeleg.");
                return receipt;
            }finally{CryptographicOperations.ZeroMemory(raw);}
        }
    }
    private void WriteReceipt(string target,Receipt receipt){
        byte[] plain=JsonSerializer.SerializeToUtf8Bytes(receipt);
        string temporary=ProtectedLocalPath.FileAt(Path.Combine(root,".backup-receipt-"+Guid.NewGuid().ToString("N")+".part"));
        try{
            byte[] bytes=ProtectedData.Protect(plain,Entropy(),DataProtectionScope.CurrentUser);
            using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                file.Write(bytes);file.Flush(flushToDisk:true);
            }
            File.Move(temporary,target,true);
        }finally{CryptographicOperations.ZeroMemory(plain);File.Delete(temporary);}
    }
    public async ValueTask DisposeAsync(){
        stop.Cancel();
        try{if(loop is not null)await loop.ConfigureAwait(false);}
        finally{stop.Dispose();}
    }
}
#endif
