using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Neos;

/// <summary>Authenticated synthetic-database backup. Does not encrypt the live database.</summary>
public static class EncryptedBackup {
 const int Block=64*1024,Tag=16,Header=24;
 static ReadOnlySpan<byte> Magic=>"NEOSBK02"u8;
 static FileStream WriteNew(string path) {
  FileStreamOptions opts=new(){Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None};
  if(!OperatingSystem.IsWindows())opts.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
  return new FileStream(path,opts);
 }
 static void VerifyKey(ReadOnlySpan<byte> key){if(key.Length!=32)throw new ArgumentException("Ein Schlüssel mit genau 32 Bytes ist erforderlich.");}
 static long MaxLength=>32L*1024*1024*1024;
 static void ValidateLength(long len){if(len<=0||len>MaxLength)throw new InvalidDataException("Datenbankgröße außerhalb des unterstützten Bereichs.");}
 static byte[] Frame(byte[] header,uint chunk){
  var frame=new byte[Header+4];header.CopyTo(frame,0);BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(Header),chunk);return frame;
 }
 static string Stage(string path)=>Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, ".neos-"+Guid.NewGuid().ToString("N")+".part");
 static void Publish(string stage,string target)=>File.Move(stage,target,overwrite:false);
 public static void Create(Store store,string protectedScratch,string output,ReadOnlySpan<byte> key){
  VerifyKey(key);
  output=Path.GetFullPath(output);
  if(File.Exists(output))throw new IOException("Vorhandene Sicherung wird nicht überschrieben.");
  string scratch=Path.Combine(Path.GetFullPath(protectedScratch),".neos-backup-"+Guid.NewGuid().ToString("N"));
  if(OperatingSystem.IsWindows())Directory.CreateDirectory(scratch);
  else Directory.CreateDirectory(scratch,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
  string plain=Path.Combine(scratch,"snapshot.sqlite");
  string stage=Stage(output);
  try{
   store.Backup(plain);
   using(var input=new FileStream(plain,FileMode.Open,FileAccess.Read,FileShare.Read))
   using(var target=WriteNew(stage))
   using(var gcm=new AesGcm(key,Tag)){
    long len=input.Length;ValidateLength(len);
    var head=new byte[Header];Magic.CopyTo(head);
    RandomNumberGenerator.Fill(head.AsSpan(8,8));BinaryPrimitives.WriteInt64BigEndian(head.AsSpan(16),len);
    target.Write(head);
    var data=new byte[Block];var ciphertext=new byte[Block];var tag=new byte[Tag];var nonce=new byte[12];head.AsSpan(8,8).CopyTo(nonce);
    try{
     for(uint i=0;len>0;i++){
      int length=(int)Math.Min(Block,len);input.ReadExactly(data.AsSpan(0,length));
      BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8),i);
      gcm.Encrypt(nonce,data.AsSpan(0,length),ciphertext.AsSpan(0,length),tag,Frame(head,i));
      target.Write(ciphertext.AsSpan(0,length));target.Write(tag);len-=length;
     }
     target.Flush(flushToDisk:true);
    }finally{CryptographicOperations.ZeroMemory(data);}
   }
   Publish(stage,output);
  }finally{File.Delete(stage);Directory.Delete(scratch,recursive:true);}
 }
 public static void RestoreForVerification(string inputPath,string newDatabase,ReadOnlySpan<byte> key){
  VerifyKey(key);
  newDatabase=Path.GetFullPath(newDatabase);
  if(File.Exists(newDatabase)||File.Exists(newDatabase+"-wal")||File.Exists(newDatabase+"-shm"))
    throw new IOException("Wiederherstellung ist nur in eine neue Testdatei erlaubt.");
  string stage=Stage(newDatabase);
  try{
   using(var source=new FileStream(inputPath,FileMode.Open,FileAccess.Read,FileShare.Read))
   using(var target=WriteNew(stage))
   using(var gcm=new AesGcm(key,Tag)){
    var head=new byte[Header];source.ReadExactly(head);
    if(!head.AsSpan(0,8).SequenceEqual(Magic))throw new InvalidDataException("Kein NEOS-Backup dieses Formats.");
    long len=BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(16));ValidateLength(len);
    if(source.Length!=Header+len+((len+Block-1)/Block)*Tag)throw new InvalidDataException("Dateigröße stimmt nicht mit Sicherungskopf überein.");
    var data=new byte[Block];var ciphertext=new byte[Block];var tag=new byte[Tag];var nonce=new byte[12];head.AsSpan(8,8).CopyTo(nonce);
    try{
     for(uint i=0;len>0;i++){
      int length=(int)Math.Min(Block,len);source.ReadExactly(ciphertext.AsSpan(0,length));source.ReadExactly(tag);
      BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8),i);
      gcm.Decrypt(nonce,ciphertext.AsSpan(0,length),tag,data.AsSpan(0,length),Frame(head,i));
      target.Write(data.AsSpan(0,length));len-=length;
     }
     target.Flush(flushToDisk:true);
    }finally{CryptographicOperations.ZeroMemory(data);}
   }
   VerifyDatabase(stage);Publish(stage,newDatabase);
  }finally{File.Delete(stage);}
 }
 static void VerifyDatabase(string path){
  using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false,ForeignKeys=true}.ToString());
  db.Open();using var c=db.CreateCommand();
  c.CommandText="PRAGMA integrity_check";
  if(!Equals(c.ExecuteScalar(),"ok"))throw new InvalidDataException("SQLite-Integritätsprüfung fehlgeschlagen.");
  c.CommandText="PRAGMA foreign_key_check";using(var r=c.ExecuteReader())if(r.Read())throw new InvalidDataException("Wiederherstellung enthält ungültige Verknüpfungen.");
  c.CommandText="PRAGMA user_version";
  if(Convert.ToInt32(c.ExecuteScalar()) is <1 or >2)throw new InvalidDataException("Unzulässige NEOS-Datenbankversion.");
  c.CommandText="SELECT count(*) FROM sqlite_schema WHERE type='table' AND name IN ('appointments','patients','interventions','materials','audit')";
  if(Convert.ToInt32(c.ExecuteScalar())!=5)throw new InvalidDataException("NEOS-Datenbankstruktur fehlt.");
 }
}
