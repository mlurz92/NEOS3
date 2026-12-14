using System.Security.Cryptography;

namespace Neos.PeerJournal;

public sealed partial class Journal {
    // Diagnostic fingerprint of effective record heads, independent of the
    // order in which the peer originally received immutable operations.
    public string EffectiveHeadFingerprint(){
        using var c=Open();
        using var tx=c.BeginTransaction(deferred:true);
        DemandPersistedSecurity(c,tx);
        using var select=Cmd(c,tx,"SELECT record,op FROM heads ORDER BY record,op;");
        using var rows=select.ExecuteReader();
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while(rows.Read()){
            digest.AppendData(Convert.FromHexString(rows.GetString(0)));
            digest.AppendData(Convert.FromHexString(rows.GetString(1)));
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }
}
