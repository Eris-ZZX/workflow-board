namespace WorkflowBoard.Core.Secrets;

public sealed class SecretStoreException : Exception
{
    public string Code { get; }
    public int Status { get; } = 503;

    public SecretStoreException(string message, string code = "secrets_unreadable") : base(message)
    {
        Code = code;
    }
}

public sealed class SecretGatewayKey
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Key { get; set; } = "";
}

public sealed class SecretPayload
{
    public string CursorSessionToken { get; set; } = "";
    public List<SecretGatewayKey> GatewayKeys { get; set; } = new();
    public string Source { get; set; } = "env";
    public bool Stale { get; set; }
}

public sealed class SecretPublicMeta
{
    public bool CursorSessionSet { get; set; }
    public int GatewayKeyCount { get; set; }
}

public interface ISecretProtector
{
    Task<byte[]> ProtectAsync(byte[] plain, CancellationToken ct = default);
    Task<byte[]> UnprotectAsync(byte[] protectedBytes, CancellationToken ct = default);
}
