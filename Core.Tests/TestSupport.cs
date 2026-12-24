using System.Net;
using System.Text;
using WorkflowBoard.Core.Secrets;

namespace WorkflowBoard.Core.Tests;

internal static class TestSupport
{
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "repos.yaml"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("repo root not found");
    }

    public static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wb-core-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
}

internal sealed class StubHandler : HttpMessageHandler
{
    readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
    public int Hits { get; private set; }
    public List<HttpRequestMessage> Requests { get; } = new();

    public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Hits++;
        Requests.Add(request);
        return Task.FromResult(_respond(request));
    }

    public static HttpResponseMessage Json(int status, string json) => new((HttpStatusCode)status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };
}

internal sealed class FlakyProtector : ISecretProtector
{
    readonly ISecretProtector _inner;
    public int UnprotectCalls;
    public int FailuresRemaining;
    public TimeSpan Delay = TimeSpan.Zero;

    public FlakyProtector(ISecretProtector inner, int failures = 0)
    {
        _inner = inner;
        FailuresRemaining = failures;
    }

    public Task<byte[]> ProtectAsync(byte[] plain, CancellationToken ct = default) => _inner.ProtectAsync(plain, ct);

    public async Task<byte[]> UnprotectAsync(byte[] protectedBytes, CancellationToken ct = default)
    {
        Interlocked.Increment(ref UnprotectCalls);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        if (FailuresRemaining > 0)
        {
            FailuresRemaining--;
            throw new InvalidOperationException("dpapi glitch");
        }
        return await _inner.UnprotectAsync(protectedBytes, ct);
    }
}
