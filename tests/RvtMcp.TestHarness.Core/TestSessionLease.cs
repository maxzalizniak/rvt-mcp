using System.Diagnostics;
using System.Text;
using Newtonsoft.Json;

namespace RvtMcp.TestHarness.Core;

public sealed class TestSessionLease : IDisposable
{
    private readonly FileStream _stream;

    private TestSessionLease(FileStream stream, SessionLeaseInfo info)
    {
        _stream = stream;
        Info = info;
    }

    public SessionLeaseInfo Info { get; }

    public static TestSessionLease Acquire(string ownerId, int revitYear, string runId, string? root = null)
    {
        if (string.IsNullOrWhiteSpace(ownerId))
            throw new InvalidOperationException("TEST_SESSION_OWNER_REQUIRED");
        var directory = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RvtMcp", "test-sessions");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{ownerId.ToLowerInvariant()}-{revitYear}.lock");
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        }
        catch (IOException)
        {
            string holder;
            try
            {
                using var readerStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(readerStream, Encoding.UTF8);
                holder = reader.ReadToEnd();
            }
            catch { holder = "holder metadata unavailable"; }
            throw new InvalidOperationException("TARGET_LEASE_HELD:" + holder);
        }

        var info = new SessionLeaseInfo
        {
            OwnerId = ownerId,
            RevitYear = revitYear,
            RunId = runId,
            HolderPid = Process.GetCurrentProcess().Id,
            LockFile = path,
            AcquiredUtc = DateTimeOffset.UtcNow
        };
        var payload = JsonConvert.SerializeObject(info, Formatting.Indented) + Environment.NewLine;
        var bytes = new UTF8Encoding(false).GetBytes(payload);
        stream.SetLength(0);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(true);
        return new TestSessionLease(stream, info);
    }

    public void Dispose()
    {
        _stream.Dispose();
    }
}
