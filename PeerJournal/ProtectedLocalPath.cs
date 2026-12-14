using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Neos.PeerJournal;

// In the protected entry point, do not follow a symlink / reparse point or a UNC share.
// Trusted installation/ACL protection against a local writer racing this check is separate.
public static class ProtectedLocalPath {
    public static string FileAt(string path) {
        string full=Path.GetFullPath(path);
        string root=Path.GetPathRoot(full)??throw new IOException("Kein lokales Laufwerk verfügbar.");
        if(OperatingSystem.IsWindows()&&(root.StartsWith(@"\\",StringComparison.Ordinal)||
           new DriveInfo(root).DriveType!=DriveType.Fixed))
            throw new IOException("Geschützter Peer-Speicher benötigt ein festes lokales Laufwerk.");
        var parent=new DirectoryInfo(Path.GetDirectoryName(full)??throw new IOException("Datenordner fehlt."));
        for(var dir=parent;dir is not null;dir=dir.Parent){
            if(!dir.Exists||dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Datenordner fehlt oder ist umgeleitet.");
        }
        CheckFile(full);
        return full;
    }
    internal static void CheckFile(string full){
        // A broken symlink can report Exists=false; GetAttributes detects reparse points where supported.
        FileAttributes attr;
        try{attr=File.GetAttributes(full);}
        catch(FileNotFoundException){return;}
        if(attr.HasFlag(FileAttributes.ReparsePoint)||attr.HasFlag(FileAttributes.Directory))
            throw new IOException("Unerlaubte Datei- oder Pfadumleitung im Peer-Speicher.");
    }
}

[SupportedOSPlatform("windows")]
public static class WindowsPeerKey {
    private const int KeySize=32;
    private static byte[] Entropy(Guid network) {
        if(network==Guid.Empty)throw new ArgumentException("Netzkennung fehlt.");
        return System.Text.Encoding.UTF8.GetBytes("NEOS3-peer-journal-key-v1:"+network.ToString("N"));
    }
    public static void Generate(string path,Guid network){
        var target=ProtectedLocalPath.FileAt(path);
        var entropy=Entropy(network);
        var key=RandomNumberGenerator.GetBytes(KeySize);
        string stage=Path.Combine(Path.GetDirectoryName(target)!,".neos-key-"+Guid.NewGuid().ToString("N")+".part");
        try{
            var blob=ProtectedData.Protect(key,entropy,DataProtectionScope.CurrentUser);
            using(var file=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                file.Write(blob);
                file.Flush(flushToDisk:true);
            }
            File.Move(stage,target,overwrite:false);
        }finally{
            CryptographicOperations.ZeroMemory(key);
            File.Delete(stage);
        }
    }
    public static byte[] Read(string path,Guid network){
        var target=ProtectedLocalPath.FileAt(path);
        using var file=new FileStream(target,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length is <24 or >4096)throw new IOException("Ungültige lokale Schlüsseldatei.");
        var blob=new byte[(int)file.Length];file.ReadExactly(blob);
        var key=ProtectedData.Unprotect(blob,Entropy(network),DataProtectionScope.CurrentUser);
        if(key.Length==KeySize)return key;
        CryptographicOperations.ZeroMemory(key);
        throw new CryptographicException("Ungültiger lokaler Journalschlüssel.");
    }
}
