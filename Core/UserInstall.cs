using System.IO.Compression;
using System.Security.Cryptography;

namespace Neos;

/// <summary>Installs binaries side by side; never edits a database or replaces a live executable.</summary>
public static class UserInstall {
 public const string Marker = ".neos3-user-install";
 public static string WindowsInstallRoot()=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","NEOS3");
 public static string WindowsStateRoot()=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NEOS3","State");
 public static bool IsInstalled(string binary,string root){
  var full=Path.GetFullPath(binary).TrimEnd(Path.DirectorySeparatorChar);
  var versions=Path.Combine(Path.GetFullPath(root),"versions");
  var dir=Path.GetDirectoryName(full);
  return string.Equals(dir,versions,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal)
      &&File.Exists(Path.Combine(full,Marker));
 }
 static string FixedVersion(string version)=>
   Version.TryParse(version,out var v)&&v.Build>=0&&v.Revision<0&&v.ToString(3)==version?version:throw new InvalidDataException("Ungültige Versionskennung.");
 static bool SafeComponent(string value){
   if(value.Length is <1 or >180||value is "." or ".."||value.EndsWith(' ')||value.EndsWith('.')||value.Any(c=>c<32||"<>:\"|?*".Contains(c)))return false;
   string stem=value.Split('.')[0].ToUpperInvariant();
   return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")&&
          !(stem.Length==4&&(stem.StartsWith("COM")||stem.StartsWith("LPT"))&&"0123456789¹²³".Contains(stem[^1]));
 }
 static void RefuseReparse(string path){if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Umgeleitete Installationsverzeichnisse werden nicht verwendet.");}
 public static string Apply(string root,string version,Stream payload,string expectedSha){
   version=FixedVersion(version);root=Path.GetFullPath(root);
   if(!payload.CanSeek)throw new ArgumentException("Paketstrom muss die Integritätsprüfung unterstützen.");
   payload.Position=0;string actual=Convert.ToHexString(SHA256.HashData(payload));payload.Position=0;
   if(!string.Equals(actual,expectedSha,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Paketintegrität fehlgeschlagen.");
   Directory.CreateDirectory(root);RefuseReparse(root);
   string versions=Path.Combine(root,"versions");Directory.CreateDirectory(versions);RefuseReparse(versions);
   string active=Path.Combine(root,"current.txt");
   using var mutex=new FileStream(Path.Combine(root,"install.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
   if(File.Exists(active)){
    RefuseReparse(active);string old=FixedVersion(File.ReadAllText(active).Trim());
    if(Version.Parse(old)>Version.Parse(version))throw new InvalidOperationException("Eine neuere Version ist installiert. Ein Downgrade wird nicht durchgeführt.");
   }
   string final=Path.Combine(versions,version), stage=Path.Combine(versions,".stage-"+Guid.NewGuid().ToString("N"));
   string pointer=Path.Combine(root,".current-"+Guid.NewGuid().ToString("N"));
   try{
    if(Directory.Exists(final)){
     RefuseReparse(final);
     if(!File.Exists(Path.Combine(final,"NEOS.exe"))||!File.Exists(Path.Combine(final,Marker))||
        !string.Equals(File.ReadAllText(Path.Combine(final,Marker)).Trim(),actual,StringComparison.Ordinal))
      throw new IOException("Dieser Versionsordner existiert mit anderem oder unvollständigem Inhalt.");
     // Verify installed binaries against the package before reactivating a previously installed version.
     using var zipCheck=new ZipArchive(payload,ZipArchiveMode.Read,leaveOpen:true);
     var entries=Inspect(zipCheck,final);
     foreach(var (e,path) in entries){
      if(!File.Exists(path))throw new IOException("Eine bestehende Installationsdatei fehlt.");
      RefuseReparse(path);using var e1=e.Open();using var e2=File.OpenRead(path);
      if(!SHA256.HashData(e1).SequenceEqual(SHA256.HashData(e2)))throw new IOException("Die installierte Datei stimmt nicht mit dem Paket überein.");
     }
    }else{
     Directory.CreateDirectory(stage);
     using var zip=new ZipArchive(payload,ZipArchiveMode.Read,leaveOpen:true);
     var entries=Inspect(zip,stage);
     foreach(var (e,path) in entries){
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      using var input=e.Open();using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);input.CopyTo(output);
      if(output.Length!=e.Length)throw new InvalidDataException("Ein Dateieintrag ist unvollständig.");
     }
     if(!File.Exists(Path.Combine(stage,"NEOS.exe"))||!File.Exists(Path.Combine(stage,"NEOS.runtimeconfig.json")))
      throw new InvalidDataException("Die NEOS-Executable oder die Laufzeitkonfiguration fehlt.");
     File.WriteAllText(Path.Combine(stage,Marker),actual);
     Directory.Move(stage,final);
    }
    File.WriteAllText(pointer,version+"\n");
    File.Move(pointer,active,overwrite:true);
    return Path.Combine(final,"NEOS.exe");
   }finally{
    if(File.Exists(pointer))File.Delete(pointer);
    if(Directory.Exists(stage))Directory.Delete(stage,recursive:true);
   }
 }
 static List<(ZipArchiveEntry, string)> Inspect(ZipArchive zip,string folder){
   HashSet<string> seen=new(StringComparer.OrdinalIgnoreCase);List<(ZipArchiveEntry,string)> files=[];long length=0;
   if(zip.Entries.Count is <2 or >2000)throw new InvalidDataException("Unzulässige Paketgröße.");
   foreach(var f in zip.Entries){
    var name=f.FullName.Replace('\\','/');
    if(name.EndsWith('/'))continue;
    var parts=name.Split('/');
    if(!parts.All(SafeComponent)||parts.Contains("Testdaten",StringComparer.OrdinalIgnoreCase)||
       parts.Last().Equals("clinic-demo.json",StringComparison.OrdinalIgnoreCase)||parts.Last().Equals(Marker,StringComparison.OrdinalIgnoreCase)||
       parts.Last().EndsWith(".sqlite",StringComparison.OrdinalIgnoreCase)||parts.Last().EndsWith(".db",StringComparison.OrdinalIgnoreCase))
     throw new InvalidDataException("Nicht zugelassener Paketeintrag.");
    if(!seen.Add(name))throw new InvalidDataException("Doppelter Pfad im Paket.");
    length=checked(length+f.Length);if(length>420_000_000)throw new InvalidDataException("Paket überschreitet die Entpackgrenze.");
    files.Add((f,Path.Combine([folder,..parts])));
   }
   return files;
 }
}
