namespace WorkflowBoard.Core.Spend;

public sealed class CursorSpendException : Exception
{
    public int Status { get; }
    public string Code { get; }

    public CursorSpendException(string message, int status = 502, string code = "upstream_error") : base(message)
    {
        Status = status;
        Code = code;
    }
}

public sealed class CursorSpendSnapshot
{
    public bool Ok { get; set; } = true;
    public double? GrokBotSpend { get; set; }
    public double? CursorSpend { get; set; }
    public double? TotalSpend { get; set; }
    public double? SpendLimit { get; set; }
    public double? Percent { get; set; }
    public string? Text { get; set; }
    public string? AsOf { get; set; }
    public SpendPeriod? Period { get; set; }
    public string? Source { get; set; }
    public bool Complete { get; set; } = true;
    public bool Cached { get; set; }
    public bool Stale { get; set; }
    public string? Error { get; set; }
    public string? Code { get; set; }
}

public sealed class SpendPeriod
{
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
}

public sealed class GatewayBalanceSnapshot
{
    public bool Ok { get; set; } = true;
    public List<GatewayBalanceItem> Items { get; set; } = new();
    public string AsOf { get; set; } = "";
    public bool Cached { get; set; }
    public bool Stale { get; set; }
    public string? Code { get; set; }
    public string? Error { get; set; }
}

public sealed class GatewayBalanceItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Ok { get; set; }
    public double? Remaining { get; set; }
    public double? Limit { get; set; }
    public double? Used { get; set; }
    public double? Percent { get; set; }
    public string? Error { get; set; }
    public string? Code { get; set; }
}

public delegate Task<HttpResponseMessage> SpendHttpHandler(HttpRequestMessage request, CancellationToken ct);
