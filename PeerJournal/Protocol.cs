using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Neos.PeerJournal;

// Archaeology is deliberate: an operation may refer only to the same record in an older operation.
public sealed record RecordEdit(Guid RecordId, string[] Parents, string? Value, bool IsResolution = false);
public enum ChangePurpose { Edit, LegacyBootstrap }
public sealed record PeerUserProof(string Sid,DateTimeOffset ClaimedAt,SignedPeerRole Role);
public sealed record ChangeSet(int Protocol, Guid Network, string Device, Guid Nonce, RecordEdit[] Edits,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] ChangePurpose Purpose=ChangePurpose.Edit,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] PeerUserProof? UserProof=null);
public sealed record SignedChange(byte[] Body, byte[] Signature);
public sealed record JournalPageItem(long Sequence, SignedChange Change);
public sealed record RecordHead(string Operation, string Device, string? Value);
public sealed record RecordState(Guid RecordId, RecordHead[] Heads) {
    public bool IsConflict => Heads.Length > 1;
    public bool IsRetired => Heads.Length == 1 && Heads[0].Value is null;
}
public enum Receipt { Pending, Applied, Quarantined }
public sealed record ImportResult(string Operation, Receipt State, bool AlreadyPresent);
public sealed record DeviceGrant(byte[] PublicKey, bool CanWrite, bool CanResolve, bool CanBootstrap=false);
public sealed class JournalConflict() : InvalidOperationException("Lokaler Stand hat sich geändert. Änderungen prüfen und erneut auswählen.");

public static class Protocol {
    public const int Version = 1, MaxBody = 64 * 1024, MaxEdits = 32, MaxParents = 16, ReceivePageSize = 4;

    public static string Identity(ECDsa key) => Hash(key.ExportSubjectPublicKeyInfo());
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal static string CanonicalGuid(Guid id) => id.ToString("N");
    internal static bool IsHash(string? value) => value is { Length: 64 } && value.All(x => x is >= '0' and <= '9' or >= 'A' and <= 'F');
    public static SignedChange Sign(Guid network, ECDsa key, IEnumerable<RecordEdit> edits,ChangePurpose purpose=ChangePurpose.Edit,PeerUserProof? userProof=null) {
        var set = new ChangeSet(Version, network, Identity(key), Guid.NewGuid(), edits
            .Select(e => e with { Parents = e.Parents.Order(StringComparer.Ordinal).ToArray() })
            .OrderBy(e => CanonicalGuid(e.RecordId), StringComparer.Ordinal).ToArray(),purpose,userProof);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(set);
        Validate(set, bytes);
        return new(bytes, key.SignData(bytes, HashAlgorithmName.SHA256));
    }

    internal static ChangeSet Verify(SignedChange entry, Guid network, IReadOnlyDictionary<string, DeviceGrant> trust) {
        if (entry.Body is not { Length: >0 and <=MaxBody } || entry.Signature is not { Length: 64 })
            throw new InvalidDataException("Ungültige Größe der Peer-Änderung.");
        var body = JsonSerializer.Deserialize<ChangeSet>(entry.Body) ?? throw new InvalidDataException("Peer-Änderung fehlt.");
        Validate(body, entry.Body);
        if (body.Network != network || !trust.TryGetValue(body.Device, out var grant) || !grant.CanWrite ||
            body.Edits.Any(e => e.IsResolution) && !grant.CanResolve ||
            body.Purpose==ChangePurpose.LegacyBootstrap && !grant.CanBootstrap)
            throw new UnauthorizedAccessException("Gerät bzw. Aktion ist für dieses Testnetz nicht zugelassen.");
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(grant.PublicKey, out int used);
        if (used != grant.PublicKey.Length || key.KeySize != 256 || Identity(key) != body.Device ||
            !key.VerifyData(entry.Body, entry.Signature, HashAlgorithmName.SHA256))
            throw new CryptographicException("Ungültige Gerätesignatur.");
        return body;
    }

    private static void Validate(ChangeSet body, byte[] canonical) {
        if (body.Protocol != Version || !Enum.IsDefined(body.Purpose) || body.Network == Guid.Empty || body.Nonce == Guid.Empty || !IsHash(body.Device) ||
            canonical.Length > MaxBody || body.Purpose==ChangePurpose.LegacyBootstrap&&body.UserProof is not null || body.Edits is not { Length: >0 and <=MaxEdits })
            throw new InvalidDataException("Unzulässige Peer-Änderung.");
        string? previous = null;
        foreach (var e in body.Edits) {
            if (e is null || e.RecordId == Guid.Empty || e.Parents is not { Length: <=MaxParents } ||
                e.Parents.Any(p => !IsHash(p)) || !UniqueSorted(e.Parents) ||
                e.IsResolution != (e.Parents.Length >= 2) ||
                body.Purpose==ChangePurpose.LegacyBootstrap&&(e.Parents.Length!=0||e.Value is null))
                throw new InvalidDataException("Ungültige Änderungslinie.");
            var id = CanonicalGuid(e.RecordId);
            if (previous is not null && string.CompareOrdinal(previous, id) >= 0)
                throw new InvalidDataException("Datensatz muss innerhalb einer Änderung eindeutig sein.");
            previous = id;
        }
        if (!canonical.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(body)))
            throw new InvalidDataException("Nicht-kanonische Peer-Änderung.");
    }

    private static bool UniqueSorted(string[] values) {
        for (int i = 1; i < values.Length; i++)
            if (string.CompareOrdinal(values[i - 1], values[i]) >= 0) return false;
        return true;
    }
}
