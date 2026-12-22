namespace OpenKern.CrossCutting.ErrorHandling;

internal sealed class WorkspaceProblemException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public object? Errors { get; init; }
    public object? Diagnostics { get; init; }
}