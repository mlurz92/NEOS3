#if NEOS_CIPHER
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Neos.PeerJournal;

namespace Neos.Desktop;

internal static class ProtectedPeerFreshness {
    internal static PeerOfflineGuard Open(string root,Guid network,string device,string policyTag){
        string path=ProtectedLocalPath.FileAt(Path.Combine(root,"peer-freshness.dpapi"));
        byte[] entropy=Encoding.UTF8.GetBytes("NEOS3-peer-freshness-v1:"+network.ToString("N")+":"+device);
        return new(network,device,policyTag,TimeProvider.System,Read(path,entropy),r=>Save(path,entropy,r));
    }

    private static PeerFreshnessReceipt? Read(string path,byte[] entropy){
        FileStream input;
        try{input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);}
        catch(FileNotFoundException){return null;}
        using(input){
            if(input.Length is <24 or >8192)throw new IOException("Ungültiger lokaler Peer-Frischenachweis.");
            byte[] encrypted=new byte[(int)input.Length];input.ReadExactly(encrypted);
            byte[] clear=ProtectedData.Unprotect(encrypted,entropy,DataProtectionScope.CurrentUser);
            try{return JsonSerializer.Deserialize<PeerFreshnessReceipt>(clear)??throw new IOException("Peer-Frischenachweis fehlt.");}
            finally{CryptographicOperations.ZeroMemory(clear);}
        }
    }
    private static void Save(string path,byte[] entropy,PeerFreshnessReceipt receipt){
        string temp=ProtectedLocalPath.FileAt(Path.Combine(Path.GetDirectoryName(path)!,".peer-fresh-"+Guid.NewGuid().ToString("N")+".part"));
        byte[] plain=JsonSerializer.SerializeToUtf8Bytes(receipt);
        try{
            byte[] encrypted=ProtectedData.Protect(plain,entropy,DataProtectionScope.CurrentUser);
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                output.Write(encrypted);output.Flush(flushToDisk:true);
            }
            File.Move(temp,ProtectedLocalPath.FileAt(path),overwrite:true);
        }finally{CryptographicOperations.ZeroMemory(plain);File.Delete(temp);}
    }
}
#endif
