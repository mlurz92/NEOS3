using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Neos.PeerJournal;

// AEAD-only on disk. A per-file HKDF key and authenticated frame index
// prevent cross-archive splicing and reordering; the end frame is mandatory.
internal sealed class PeerBackupStream : IDisposable {
    private const int HeaderSize=56, TagSize=16, MaxFrame=512*1024;
    private const long MaxArchive=32L*1024*1024*1024;
    private static ReadOnlySpan<byte> Magic=>"NEOSPB03"u8;
    private readonly FileStream file;
    private readonly byte[] header;
    private readonly AesGcm cipher;
    private ulong index;

    private PeerBackupStream(FileStream file,byte[] header,ReadOnlySpan<byte> key){
        this.file=file;this.header=header;
        Span<byte> derived=stackalloc byte[32];
        try{
            HKDF.DeriveKey(HashAlgorithmName.SHA256,key,derived,header.AsSpan(24),"NEOS3 peer backup format 03"u8);
            cipher=new AesGcm(derived,TagSize);
        }finally{CryptographicOperations.ZeroMemory(derived);}
    }
    private static FileStream OpenWrite(string path) {
        FileStreamOptions options=new(){Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None};
        if(!OperatingSystem.IsWindows())options.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
        return new FileStream(path,options);
    }
    internal static PeerBackupStream Create(string path,Guid network,ReadOnlySpan<byte> key){
        if(key.Length!=32)throw new ArgumentException("Separater 256-Bit-Sicherungsschlüssel fehlt.");
        var h=new byte[HeaderSize];Magic.CopyTo(h);network.TryWriteBytes(h.AsSpan(8,16));
        RandomNumberGenerator.Fill(h.AsSpan(24));
        var file=OpenWrite(path);
        try{file.Write(h);return new(file,h,key);}
        catch{file.Dispose();throw;}
    }
    internal static PeerBackupStream Open(string path,Guid network,ReadOnlySpan<byte> key){
        if(key.Length!=32)throw new ArgumentException("Separater 256-Bit-Sicherungsschlüssel fehlt.");
        var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{
            if(file.Length>MaxArchive)throw new InvalidDataException("Peer-Sicherung ist zu groß.");
            var h=new byte[HeaderSize];file.ReadExactly(h);
            if(!h.AsSpan(0,8).SequenceEqual(Magic)||new Guid(h.AsSpan(8,16))!=network)
                throw new InvalidDataException("Falsches Sicherungsformat oder fremdes Peer-Netz.");
            return new(file,h,key);
        }catch{file.Dispose();throw;}
    }
    private void Context(Span<byte> nonce,Span<byte> aad,int length){
        nonce.Clear();BinaryPrimitives.WriteUInt64BigEndian(nonce[4..],index);
        header.CopyTo(aad);
        BinaryPrimitives.WriteUInt64BigEndian(aad.Slice(HeaderSize,8),index);
        BinaryPrimitives.WriteInt32BigEndian(aad[(HeaderSize+8)..],length);
    }
    internal void Write<T>(T value){
        byte[] plain=JsonSerializer.SerializeToUtf8Bytes(value);
        try{
            int len=plain.Length;
            if(len is <1 or >MaxFrame||file.Position+4+len+TagSize>MaxArchive)
                throw new InvalidDataException("Sicherungsdatensatz überschreitet das Limit.");
            Span<byte> nonce=stackalloc byte[12],aad=stackalloc byte[HeaderSize+12],tag=stackalloc byte[TagSize],size=stackalloc byte[4];
            byte[] encrypted=new byte[len];
            Context(nonce,aad,len);cipher.Encrypt(nonce,plain,encrypted,tag,aad);
            BinaryPrimitives.WriteInt32BigEndian(size,len);
            file.Write(size);file.Write(encrypted);file.Write(tag);
            checked{index++;}
        }finally{CryptographicOperations.ZeroMemory(plain);}
    }
    internal T Read<T>(){
        Span<byte> size=stackalloc byte[4];
        file.ReadExactly(size);int len=BinaryPrimitives.ReadInt32BigEndian(size);
        if(len is <1 or >MaxFrame)throw new InvalidDataException("Ungültige Rahmengröße in Peer-Sicherung.");
        var plain=new byte[len];var encrypted=new byte[len];
        Span<byte> nonce=stackalloc byte[12],aad=stackalloc byte[HeaderSize+12],tag=stackalloc byte[TagSize];
        try{
            file.ReadExactly(encrypted);file.ReadExactly(tag);
            Context(nonce,aad,len);cipher.Decrypt(nonce,encrypted,tag,plain,aad);
            checked{index++;}
            return JsonSerializer.Deserialize<T>(plain,PeerRoleSession.Strict)
                ??throw new InvalidDataException("Leerer Sicherungsrahmen.");
        }catch(JsonException e){throw new InvalidDataException("Ungültiger Sicherungsrahmen.",e);}
        finally{CryptographicOperations.ZeroMemory(plain);}
    }
    internal void EndOfInput(){
        if(file.Position!=file.Length)throw new InvalidDataException("Unerwartete Daten nach Ende der Peer-Sicherung.");
    }
    internal void Flush()=>file.Flush(flushToDisk:true);
    public void Dispose(){cipher.Dispose();file.Dispose();}
}
