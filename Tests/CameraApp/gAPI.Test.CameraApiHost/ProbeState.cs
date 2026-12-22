namespace gAPI.Test.CameraApi;

public sealed class ProbeState
{
    private readonly Lock gate = new();
    private object result = new { outcome = "pending", frames = 0 };
    private Task? run;
    public void Start(Func<Task> consume)
    {
        lock (gate)
        {
            if (run is { IsCompleted: false }) return;
            result = new { outcome = "pending", frames = 0 };
            run = Task.Run(consume);
        }
    }
    public volatile bool MoveNextPending;
    public void Finish(object value) { lock (gate) result = value; }
    public bool IsActive { get { lock (gate) return run is { IsCompleted: false }; } }
    public object Snapshot() { lock (gate) return result; }
}
