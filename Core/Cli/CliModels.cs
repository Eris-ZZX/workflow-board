namespace WorkflowBoard.Core.Cli;

public enum CliCommand
{
    Gui,
    Help,
    TestOpen,
    Status,
    List,
    Start,
    Stop,
    Restart,
    Invalid,
}

public sealed class CliRequest
{
    public CliCommand Command { get; init; }
    public string? Target { get; init; }
    public string? Error { get; init; }
    public bool IsGui => Command == CliCommand.Gui;
    public bool IsCli => Command is not CliCommand.Gui;
}

public sealed class CliResult
{
    public int ExitCode { get; init; }
    public string Output { get; init; } = "";
}
