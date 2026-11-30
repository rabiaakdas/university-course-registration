var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(60));
var app = builder.Build();
var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var entered = 0;
app.Lifetime.ApplicationStopping.Register(() => { Console.WriteLine("FIXTURE stopping"); stopping.TrySetResult(); });
app.Lifetime.ApplicationStopped.Register(() => Console.WriteLine("FIXTURE stopped"));
app.MapGet("/entered", () => Volatile.Read(ref entered));
app.MapGet("/work", async () =>
{
    Interlocked.Exchange(ref entered, 1);
    Console.WriteLine("FIXTURE entered");
    try
    {
        if (Environment.GetEnvironmentVariable("FIXTURE_MODE") == "hang") await never.Task;
        else await stopping.Task; // Signal releases the request, not an arbitrary sleep.
        Console.WriteLine("FIXTURE completed");
        return Results.Text("completed");
    }
    finally { Console.WriteLine("FIXTURE request finally"); }
});
await app.RunAsync();
