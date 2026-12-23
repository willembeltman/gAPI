namespace gAPI.Test.AutoApiEndpoints.Server;

public class Cache
{
    public TaskCompletionSource<string> ServerFireAndForget { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<string> ServerTask { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<string>? PongResult { get; set; }
}
