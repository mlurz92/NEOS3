using System.Buffers;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DotNext.IO;
using DotNext.Net.Cluster.Consensus.Raft;
using DotNext.Net.Cluster.Consensus.Raft.Membership;
using DotNext.Net.Cluster.Consensus.Raft.StateMachine;
using Neos;

// A loopback-only engineering proof, not a feature of the Windows client.
if (args is not [var work, var local, var a, var b, var c])
    throw new ArgumentException("Expected proof-directory, local port, and exactly three member ports.");
int self = Port(local);
int[] ports = [Port(a), Port(b), Port(c)];
Array.Sort(ports);
if (ports.Distinct().Count() != 3 || !ports.Contains(self))
    throw new ArgumentException("A peer must use the same list of three distinct members.");

var root = Path.GetFullPath(work);
var marker = Path.Combine(root, "neos-peer-proof");
Directory.CreateDirectory(root);
using var owner = new FileStream(Path.Combine(root, "proof.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
var identity = self + ":" + string.Join(",", ports);
if (File.Exists(marker))
{
    if (File.ReadAllText(marker) != identity) throw new InvalidOperationException("The enrolled member set changed.");
}
else
{
    if (Directory.EnumerateFileSystemEntries(root).Any(p => Path.GetFileName(p) != "proof.lock"))
        throw new InvalidOperationException("Use an empty, dedicated test directory.");
    File.WriteAllText(marker, identity);
}
var log = Directory.CreateDirectory(Path.Combine(root, "log"));
var snapshots = Directory.CreateDirectory(Path.Combine(root, "snapshots"));
var state = new ProofState(snapshots, Path.Combine(root, "replica.sqlite"));
using var stopping = new CancellationTokenSource();
await state.RestoreAsync(stopping.Token);
await using var raft = new RaftCluster(new RaftCluster.TcpConfiguration(new IPEndPoint(IPAddress.Loopback, self))
{
    TransmissionBlockSize = 4096
})
{
    ElectionTimeoutBoundaries = new() { LowerValue = 1500, UpperValue = 3000 },
    ColdStart = false,
    AuditTrail = new WriteAheadLog(new WriteAheadLog.Options { Location = log.FullName }, state)
};
var enrollment = ((InMemoryClusterConfigurationStorage<EndPoint>)raft.ConfigurationStorage).CreateInitialConfigurationBuilder();
foreach (var port in ports) enrollment.Add(new IPEndPoint(IPAddress.Loopback, port));
enrollment.Build();
await raft.StartAsync(stopping.Token);

CancellationToken? uncertain = null;
while (await Console.In.ReadLineAsync(stopping.Token) is { } line)
{
    if (line == "quit") break;
    bool submitted = false;
    try
    {
        if (line == "status")
        {
            var bytes = state.Current;
            Reply(new { ok = true, leader = raft.Leader?.EndPoint.ToString(),
                local = !raft.LeadershipToken.IsCancellationRequested,
                sha = bytes.Length == 0 ? "" : Convert.ToHexString(SHA256.HashData(bytes)) });
            continue;
        }
        if (line == "ready")
        {
            var leader = raft.LeadershipToken;
            if (leader.IsCancellationRequested)
            {
                Reply(new { ok = false });
                continue;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(leader, stopping.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            await raft.ApplyReadBarrierAsync(timeout.Token);
            Reply(new { ok = !leader.IsCancellationRequested });
            continue;
        }
        if (!line.StartsWith("write ", StringComparison.Ordinal)) throw new ArgumentException("Unknown test command.");
        var title = line["write ".Length..];
        if (!title.StartsWith("DEMO-", StringComparison.Ordinal) || title.Length > 60)
            throw new InvalidOperationException("Only bounded synthetic proof values are accepted.");
        var leadership = raft.LeadershipToken;
        if (leadership.IsCancellationRequested || uncertain == leadership)
        {
            Reply(new { ok = false, reason = "not-safe-to-write", submitted });
            continue;
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(leadership, stopping.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        await raft.ApplyReadBarrierAsync(limit.Token);
        var baseline = state.Current;
        var next = await Task.Run(() => MakeNext(root, baseline, title), limit.Token);
        if (next is null)
        {
            await raft.ApplyReadBarrierAsync(limit.Token);
            Reply(new { ok = true, sha = Convert.ToHexString(SHA256.HashData(state.Current)) });
            continue;
        }
        limit.Token.ThrowIfCancellationRequested();
        // From here an interrupted submission has an unknown outcome. Never base another
        // full-image mutation on this leadership again until a new term establishes its state.
        uncertain = leadership;
        submitted = true;
        await raft.ReplicateAsync(next, token: limit.Token);
        uncertain = null;
        Reply(new { ok = true, sha = Convert.ToHexString(SHA256.HashData(next)) });
    }
    catch (Exception e)
    {
        Reply(new { ok = false, reason = e.GetType().Name, submitted });
    }
}
await raft.StopAsync(CancellationToken.None);

static int Port(string input) => int.TryParse(input, out int port) && port is >= 1024 and <= 65535
    ? port : throw new ArgumentException("Invalid test port.");
static void Reply<T>(T result) => Console.WriteLine("PROOF " + JsonSerializer.Serialize(result));

static byte[]? MakeNext(string root, byte[] current, string title)
{
    string dir = Path.Combine(root, "stage-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        string db = Path.Combine(dir, "stage.sqlite"), image = Path.Combine(dir, "commit.sqlite");
        if (current.Length > 0) File.WriteAllBytes(db, current);
        var flow = new Store(db, "DEMO-PEER");
        flow.Initialize();
        // In this proof the unique synthetic title also identifies the immutable
        // request. A retry in a new term is a receipt, not a second insertion.
        if (flow.Read("tasks").Rows.Cast<System.Data.DataRow>().Any(row => Equals(row["title"], title))) return null;
        flow.Save("tasks", null, 0, new Dictionary<string, string?> {
            ["title"] = title, ["day"] = "2026-12-14", ["status"] = "Offen", ["priority"] = "Normal" });
        flow.Backup(image);
        if (new FileInfo(image).Length > ProofState.MaxImageBytes) throw new IOException("Synthetic image limit.");
        return File.ReadAllBytes(image);
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(dir, true);
    }
}

sealed class ProofState(DirectoryInfo snapshots, string replica) : SimpleStateMachine(snapshots)
{
    internal const int MaxImageBytes = 2 * 1024 * 1024;
    private byte[] current = [];
    internal byte[] Current => Volatile.Read(ref current);
    protected override async ValueTask RestoreAsync(FileInfo snapshot, CancellationToken token)
        => Publish(await File.ReadAllBytesAsync(snapshot.FullName, token));
    protected override ValueTask PersistAsync(IAsyncBinaryWriter writer, CancellationToken token)
        => writer.Invoke(Current, token);
    protected override ValueTask<bool> ApplyAsync(LogEntry entry, CancellationToken token)
    {
        if (!entry.TryGetPayload(out var data) || data.Length > MaxImageBytes)
            throw new InvalidDataException("Invalid bounded proof payload.");
        Publish(data.ToArray());
        return new(entry.Index % 4 == 0);
    }
    private void Publish(byte[] database)
    {
        if (database.Length < 100 || database.Length > MaxImageBytes ||
            !database.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8))
            throw new InvalidDataException("Invalid SQLite image.");
        string tmp = replica + ".next";
        using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(database);
            file.Flush(flushToDisk: true);
        }
        File.Move(tmp, replica, overwrite: true);
        Volatile.Write(ref current, database);
    }
}
