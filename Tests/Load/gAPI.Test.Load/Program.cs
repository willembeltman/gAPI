using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using gAPI.Core.Client.Config;
using gAPI.Core.Client.Interfaces;
using gAPI.Core.Client.Wss;
using gAPI.Core.Interfaces;
using gAPI.Test.Load.Public;
using gAPI.Generated;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

try
{
    if (args.Contains("--help"))
    {
        Console.WriteLine("Start zonder argumenten in een terminal voor het menu (of gebruik --interactive).");
        Console.WriteLine("gAPI load test: --clients 8 --hold 3 --seconds 5 --connect-parallelism 8");
        Console.WriteLine("--route fabric (default), direct, or both (direct then fabric, same clients).");
        Console.WriteLine("Mixed PostgreSQL workload: --scenario workload --clients 1000 --seconds 120 --postgres-port PORT (local) or --server http://IP:PORT (isolated Compose).");
        Console.WriteLine("Add --scenario timings to compare local request stages; use --route both for direct and Fabric.");
        Console.WriteLine("Add --scenario push to measure server-initiated per-client calls on the local Aspire stack.");
        Console.WriteLine("Add --scenario phased and --registrations N to compare direct/Fabric before and after registration.");
        Console.WriteLine("PostgreSQL registration only: --registrations 100 --registration-parallelism 8 --server http://IP:PORT.");
        Console.WriteLine("Default: start a local Aspire test stack. To use the Docker test stack on a private IPv4 address, pass --server http://IP:PORT and set GAPI_LOAD_RUN_ID.");
        return 0;
    }
    var interactive = args is ["--interactive"] || (args.Length == 0 && !Console.IsInputRedirected && !Console.IsOutputRedirected);
    if (!interactive && args.Length == 0)
    {
        Console.Error.WriteLine("Geen testopties opgegeven. Gebruik --help of --interactive.");
        return 2;
    }

    var options = interactive ? LoadMenu.Read(Console.In, Console.Out) : LoadOptions.Parse(args);
    if (options is null)
        return 0;

    using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(45));
    ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; stop.Cancel(); };
    Console.CancelKeyPress += handler;
    try { return await RunAsync(options, stop.Token); }
    finally { Console.CancelKeyPress -= handler; }
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Load test cancelled or exceeded its time budget.");
    return 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static async Task<int> RunAsync(LoadOptions options, CancellationToken ct)
{
    if (options.Server is { } remote)
    {
        var key = Environment.GetEnvironmentVariable("GAPI_LOAD_RUN_ID");
        if (!Guid.TryParseExact(key, "N", out var runKey) || runKey == Guid.Empty)
            throw new ArgumentException("Set GAPI_LOAD_RUN_ID to the run key of the isolated Docker test server.");
        await VerifyTestServerAsync(remote, runKey, options.Registrations.HasValue, ct, options.MixedWorkload);
        if (options.Registrations is { } count)
            return options.PhasedScenario
                ? await RunPhasedScenarioAsync(options, remote, key!, count, ct)
                : await RegistrationBenchmark.RunAsync(remote, count, options.RegistrationParallelism, ct);
        return await MeasureAsync(options, remote, key!, ct);
    }

    var runId = Guid.NewGuid().ToString("N");
    var ports = GetTwoLocalPorts();
    var hostArgs = new List<string> { $"--LoadTestRunId={runId}", $"--LoadTestFabricPort={ports.Fabric}", $"--LoadTestBusPort={ports.Bus}", $"--LoadTestPushEnabled={options.Push}" };
    if (options.PostgresPort is { } port)
        hostArgs.Add($"--LoadTestPostgresPort={port}");
    var host = await DistributedApplicationTestingBuilder.CreateAsync<Projects.gAPI_Test_Load_AppHost>([.. hostArgs], ct);
    await using var application = await host.BuildAsync(ct);
    await application.StartAsync(ct);
    using var readiness = CancellationTokenSource.CreateLinkedTokenSource(ct);
    readiness.CancelAfter(TimeSpan.FromMinutes(1));
    foreach (var resource in new[] { "backbus", "wssserver", "loadworker" })
        await application.ResourceNotifications.WaitForResourceAsync(resource, KnownResourceStates.Running, readiness.Token);

    var endpoint = application.GetEndpoint("wssserver", "http");
    if (!endpoint.IsLoopback)
        throw new InvalidOperationException("The example server must have a loopback endpoint.");
    if (options.MixedWorkload)
        await VerifyTestServerAsync(endpoint, Guid.ParseExact(runId, "N"), false, ct, mixed: true);
    return await MeasureAsync(options, endpoint, runId, ct);
}

static async Task VerifyTestServerAsync(Uri address, Guid key, bool postgresRegistration, CancellationToken ct, bool mixed = false)
{
    using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false };
    using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 1024 };
    var challenge = Guid.NewGuid();
    var path = mixed ? "workload-proof" : postgresRegistration ? "postgres-proof" : "proof";
    string proof;
    try
    {
        proof = await http.GetStringAsync(new Uri(address, $"/_gapi_load/{path}/{challenge:N}"), ct);
    }
    catch (HttpRequestException ex) when ((mixed || postgresRegistration) && ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
    {
        throw new InvalidOperationException("This server is not running the requested PostgreSQL test scenario.", ex);
    }
    var prefix = mixed ? "postgres-workload-v1:" : postgresRegistration ? "postgres-registration-v1:" : null;
    var message = prefix is null ? challenge.ToByteArray() : Encoding.ASCII.GetBytes(prefix + challenge.ToString("N"));
    var expected = HMACSHA256.HashData(key.ToByteArray(), message);
    if (proof.Length != 64 || !proof.All(Uri.IsHexDigit) ||
        !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(proof), expected))
        throw new InvalidOperationException("Endpoint did not prove that it is the requested Docker load-test server.");
}

static async Task<int> RunPhasedScenarioAsync(LoadOptions options, Uri endpoint, string runId, int registrationCount, CancellationToken ct)
{
    Console.WriteLine("Baseline: prepare and authenticate disposable accounts outside the measurements.");
    if (await MeasureAsync(options, endpoint, runId, ct) != 0)
    {
        Console.Error.WriteLine("Baseline failed; registration and post-registration measurements were not started.");
        return 1;
    }

    var accounts = new LoadClient?[options.Clients];
    try
    {
        Console.WriteLine("Registration phase: PostgreSQL HTTP requests only, no WebSockets.");
        var registrationExit = await RegistrationBenchmark.RunAsync(endpoint, registrationCount,
            options.RegistrationParallelism, ct, accounts);
        if (accounts.Any(account => account is null))
        {
            Console.Error.WriteLine("Not enough newly registered accounts for the same WebSocket load; skipping the post-registration comparison.");
            return 1;
        }

        Console.WriteLine("Post-registration: connect and warm up WebSockets using the newly registered accounts.");
        var trafficExit = await MeasureAsync(options, endpoint, runId, ct, accounts);
        return registrationExit == 0 && trafficExit == 0 ? 0 : 1;
    }
    finally
    {
        foreach (var account in accounts.OfType<LoadClient>())
            await account.DisposeAsync();
    }
}

static async Task<int> MeasureAsync(LoadOptions options, Uri endpoint, string runId, CancellationToken ct,
    LoadClient?[]? newAccounts = null)
{
    var ws = new UriBuilder(endpoint) { Scheme = "ws", Port = endpoint.Port };
    var config = new ClientConfig(endpoint.GetLeftPart(UriPartial.Authority), ws.Uri.GetLeftPart(UriPartial.Authority),
        MinimumLogLevel: LogLevel.Error);
    using var lifecycle = CancellationTokenSource.CreateLinkedTokenSource(ct);
    var clients = newAccounts ?? new LoadClient?[options.Clients];
    var errors = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
    var logins = new LatencyHistogram();
    try
    {
        // Provision baseline/standalone users serially outside the measured requests.
        if (newAccounts is null)
        {
            Console.WriteLine($"Registering {options.Clients:N0} disposable accounts.");
            var registrationTime = Stopwatch.StartNew();
            var registered = 0;
            for (var index = 0; index < clients.Length; index++)
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attempt.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    clients[index] = await LoadClient.RegisterAsync(config, index, attempt.Token, options.MixedWorkload ? logins : null);
                    registered++;
                    if (registered % 500 == 0) Console.WriteLine($"Registered: {registered:N0}");
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    var cause = ex is LoadRegistrationException ? ex.Message : ex.GetType().Name;
                    errors.AddOrUpdate("register:" + cause, 1, (_, n) => n + 1);
                }
            }
            Console.WriteLine($"Registered: {registered:N0}/{options.Clients:N0} in {registrationTime.Elapsed.TotalSeconds:F2}s");
        }
        var prepared = clients.OfType<LoadClient>().ToArray();
        if (prepared.Length == 0)
        {
            foreach (var error in errors.OrderBy(pair => pair.Key))
                Console.WriteLine($"{error.Key}: {error.Value:N0}");
            return 1;
        }

        // Open and verify one connection before ramping up.
        using var readiness = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readiness.CancelAfter(TimeSpan.FromMinutes(1));
        await prepared[0].ConnectAsync(lifecycle.Token, readiness.Token);
        // Both paths are used in the phased scenario; establish that the worker is ready.
        var warmupRoute = !options.Push && (options.MixedWorkload || options.PhasedScenario || options.Route == LoadRoute.Fabric ||
            (options.Timings && options.Route == LoadRoute.Both)) ? LoadRoute.Fabric : LoadRoute.Direct;
        var probeReady = false;
        while (!probeReady)
        {
            readiness.Token.ThrowIfCancellationRequested();
            try
            {
                using var call = CancellationTokenSource.CreateLinkedTokenSource(readiness.Token);
                call.CancelAfter(TimeSpan.FromSeconds(6));
                probeReady = await ProbeAsync(prepared[0], warmupRoute, runId, "ready", call.Token) == Prefix(warmupRoute) + "ready";
            }
            catch (Exception) when (!readiness.IsCancellationRequested)
            {
                await Task.Delay(150, readiness.Token);
            }
        }

        Console.WriteLine($"Ramping to {options.Clients:N0} authenticated WebSocket clients.");
        var connectTime = Stopwatch.StartNew();
        var connectCount = 1;
        await Parallel.ForEachAsync(prepared.Skip(1),
            new ParallelOptions { MaxDegreeOfParallelism = options.ConnectParallelism, CancellationToken = ct },
            async (client, token) =>
            {
                try
                {
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                    attempt.CancelAfter(TimeSpan.FromSeconds(30));
                    await client.ConnectAsync(lifecycle.Token, attempt.Token);
                    var current = Interlocked.Increment(ref connectCount);
                    if (current % 500 == 0) Console.WriteLine($"Connected: {current:N0}");
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    errors.AddOrUpdate("connect:" + ex.GetType().Name, 1, (_, n) => n + 1);
                }
            });
        var connected = prepared.Where(client => client.Admitted).ToArray();
        Console.WriteLine($"Authenticated: {connected.Length:N0}/{options.Clients:N0} in {connectTime.Elapsed.TotalSeconds:F2}s");
        foreach (var error in errors.OrderBy(pair => pair.Key))
            Console.WriteLine($"{error.Key}: {error.Value:N0}");
        if (options.Push)
        {
            if (connected.Length != options.Clients)
            {
                Console.Error.WriteLine("Not all WebSockets were admitted; skipping push measurement.");
                return 1;
            }
            var minimum = await HoldAsync(connected, options.HoldSeconds, ct);
            Console.WriteLine($"Idle hold: minimum {minimum:N0} connected across {options.HoldSeconds}s.");
            if (minimum != connected.Length)
                return 1;
            return await PushLoad.RunAsync(connected, options, endpoint, runId, ct);
        }
        if (options.PhasedScenario)
        {
            if (connected.Length != options.Clients)
            {
                Console.Error.WriteLine("Not all WebSockets were admitted; skipping this comparison.");
                return 1;
            }

            var warmCount = await WarmUpClientsAsync(connected, options.ConnectParallelism, runId, ct);
            if (warmCount != connected.Length)
                return 1;
        }

        if (options.MixedWorkload)
            return connected.Length != options.Clients ? 1 : await MixedWorkload.RunAsync(connected, options, runId, logins, ct);

        if (options.Timings && connected.Length != options.Clients)
        {
            Console.Error.WriteLine("Not all WebSockets were admitted; skipping the timing comparison.");
            return 1;
        }

        var routes = options.PhasedScenario
            ? newAccounts is null
                ? new[] { LoadRoute.Direct, LoadRoute.Fabric }
                : new[] { LoadRoute.Direct, LoadRoute.Fabric, LoadRoute.Direct }
            : options.Route == LoadRoute.Both ? new[] { LoadRoute.Direct, LoadRoute.Fabric } : new[] { options.Route };
        var passed = connected.Length == options.Clients;
        for (var index = 0; index < routes.Length; index++)
        {
            if (options.Timings && (await WarmUpClientsAsync(connected, options.ConnectParallelism,
                    runId, ct, [routes[index]], timings: true) != connected.Length))
                return 1;
            if (options.PhasedScenario)
                Console.WriteLine($"{(newAccounts is null ? "Baseline" : "Post-registration")} WebSocket round {index + 1}/{routes.Length}.");
            // Reuse the same admitted clients and workload shape within each cohort.
            passed &= await MeasureRouteAsync(connected, options, routes[index], runId, ct);
        }

        return passed ? 0 : 1;
    }
    finally
    {
        await lifecycle.CancelAsync();
        if (newAccounts is null)
            foreach (var client in clients.OfType<LoadClient>())
                await client.DisposeAsync();
    }
}

static async Task<int> WarmUpClientsAsync(LoadClient[] clients, int parallelism, string runId, CancellationToken ct,
    LoadRoute[]? routes = null, bool timings = false)
{
    var elapsed = Stopwatch.StartNew();
    var warmed = 0;
    routes ??= [LoadRoute.Direct, LoadRoute.Fabric];
    var errors = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
    await Parallel.ForEachAsync(clients,
        new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct },
        async (client, token) =>
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                const string payload = "00000:00000000";
                foreach (var route in routes)
                {
                    var reply = await ProbeAsync(client, route, runId, payload, timeout.Token, timings);
                    if (timings) _ = StageTimings.Parse(reply, Prefix(route) + payload);
                    else if (reply != Prefix(route) + payload)
                        throw new InvalidOperationException("Unexpected warm-up response.");
                }
                Interlocked.Increment(ref warmed);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                errors.AddOrUpdate(ex.GetType().Name, 1, (_, n) => n + 1);
            }
        });

    Console.WriteLine($"WebSocket warm-up (excluded from traffic): {warmed:N0}/{clients.Length:N0} authenticated clients completed the selected probes in {elapsed.Elapsed.TotalSeconds:F2}s.");
    foreach (var error in errors.OrderBy(pair => pair.Key))
        Console.WriteLine($"warmup:{error.Key}: {error.Value:N0}");
    return warmed;
}

static Task<string> ProbeAsync(LoadClient client, LoadRoute route, string runId, string payload, CancellationToken ct,
    bool timings = false) => (route, timings) switch
    {
        (LoadRoute.Direct, true) => client.Api.ProbeDirectTimed(runId, payload, ct),
        (_, true) => client.Api.ProbeTimed(runId, payload, ct),
        (LoadRoute.Direct, false) => client.Api.ProbeDirect(runId, payload, ct),
        _ => client.Api.Probe(runId, payload, ct)
    };

static string Prefix(LoadRoute route) => route == LoadRoute.Direct ? "server:" : "worker:";

static async Task<bool> MeasureRouteAsync(LoadClient[] connected, LoadOptions options, LoadRoute route, string runId, CancellationToken ct)
{
    Console.WriteLine(route == LoadRoute.Direct ? "Route: direct WebSocket echo (test server)" : "Route: WebSocket via Fabric and worker");
    var minConnected = await HoldAsync(connected, options.HoldSeconds, ct);
    Console.WriteLine($"Idle hold: minimum {minConnected:N0} connected across {options.HoldSeconds}s.");
    Console.WriteLine($"Traffic: {options.Seconds}s, one request in flight per connected client.");

    var results = new LatencyHistogram();
    var stages = options.Timings ? new StageTimings() : null;
    var errors = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
    long failures = 0;
    using var trafficStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var prefix = Prefix(route);
    var workers = connected.Select(async client =>
    {
        await start.Task;
        var ordinal = 0;
        while (!trafficStop.IsCancellationRequested)
        {
            var payload = FormattableString.Invariant($"{client.Index:D5}:{++ordinal:D8}");
            var started = Stopwatch.GetTimestamp();
            try
            {
                // In-flight requests may finish after the traffic window ends.
                using var call = CancellationTokenSource.CreateLinkedTokenSource(ct);
                call.CancelAfter(TimeSpan.FromSeconds(6));
                var response = await ProbeAsync(client, route, runId, payload, call.Token, options.Timings);
                var elapsed = Stopwatch.GetElapsedTime(started);
                if (stages is not null)
                    stages.Record(StageTimings.Parse(response, prefix + payload), elapsed);
                else if (!string.Equals(response, prefix + payload, StringComparison.Ordinal))
                    throw new InvalidOperationException("The selected route returned an unexpected response.");
                results.Record(elapsed);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Interlocked.Increment(ref failures);
                errors.AddOrUpdate("request:" + ex.GetType().Name, 1, (_, n) => n + 1);
                await Task.Delay(50, ct);
            }
        }
    }).ToArray();
    var traffic = Stopwatch.StartNew();
    trafficStop.CancelAfter(TimeSpan.FromSeconds(options.Seconds));
    start.SetResult();
    await Task.WhenAll(workers);
    var seconds = traffic.Elapsed.TotalSeconds;
    var online = connected.Count(c => c.Connection.IsConnected);
    var changed = connected.Count(c => c.Connection.ClientConnectionId != c.InitialConnectionId);
    Console.WriteLine($"Completed {results.Count:N0}; failed {failures:N0}; {results.Count / seconds:N1} successful/s over {seconds:F2}s.");
    Console.WriteLine(results.Count == 0 ? "No successful latency samples." :
        $"Latency ms: p50={results.Percentile(0.50):F1}, p95={results.Percentile(0.95):F1}, p99={results.Percentile(0.99):F1}.");
    if (results.Count > 0) stages?.Print(route);
    Console.WriteLine($"Final connected: {online:N0}; reconnected since admission: {changed:N0}.");
    foreach (var error in errors.OrderBy(pair => pair.Key))
        Console.WriteLine($"{error.Key}: {error.Value:N0}");
    return minConnected == options.Clients && online == options.Clients && changed == 0 && failures == 0 && results.Count > 0;
}

static async Task<int> HoldAsync(LoadClient[] clients, int seconds, CancellationToken ct)
{
    var minimum = clients.Count(c => c.Connection.IsConnected);
    for (var i = 0; i < seconds; i++)
    {
        await Task.Delay(1000, ct);
        minimum = Math.Min(minimum, clients.Count(c => c.Connection.IsConnected));
    }
    return minimum;
}

static (int Fabric, int Bus) GetTwoLocalPorts()
{
    using var fabric = new TcpListener(IPAddress.Loopback, 0);
    using var bus = new TcpListener(IPAddress.Loopback, 0);
    fabric.Start();
    bus.Start();
    return (((IPEndPoint)fabric.LocalEndpoint).Port, ((IPEndPoint)bus.LocalEndpoint).Port);
}

internal enum LoadRoute { Fabric, Direct, Both }

internal sealed record LoadOptions(int Clients, int HoldSeconds, int Seconds, int ConnectParallelism, Uri? Server, LoadRoute Route,
    int? Registrations, int RegistrationParallelism, bool PhasedScenario, bool MixedWorkload, int? PostgresPort, bool Timings, bool Push)
{
    public static LoadOptions Parse(string[] args)
    {
        var values = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["--clients"] = 8, ["--hold"] = 3, ["--seconds"] = 5, ["--connect-parallelism"] = 8,
            ["--registrations"] = 0, ["--registration-parallelism"] = 8, ["--postgres-port"] = 0
        };
        Uri? server = null;
        LoadRoute? route = null;
        string? scenario = null;
        for (var i = 0; i < args.Length; i += 2)
        {
            if (args[i] == "--scenario" && i + 1 < args.Length && scenario is null)
            {
                scenario = args[i + 1];
                if (scenario is not ("phased" or "timings" or "push" or "workload"))
                    throw new ArgumentException("--scenario must be phased, timings, push, or workload.");
                continue;
            }

            if (args[i] == "--route" && i + 1 < args.Length && route is null)
            {
                route = args[i + 1] switch
                {
                    "fabric" => LoadRoute.Fabric,
                    "direct" => LoadRoute.Direct,
                    "both" => LoadRoute.Both,
                    _ => throw new ArgumentException("--route must be fabric, direct, or both.")
                };
                continue;
            }

            if (args[i] == "--server" && i + 1 < args.Length && server is null)
            {
                server = ParseTestEndpoint(args[i + 1]);
                continue;
            }

            if (i + 1 >= args.Length || !values.ContainsKey(args[i]) ||
                !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                throw new ArgumentException($"Unknown or invalid option: {args[i]}.");
            values[args[i]] = value;
        }

        static int Check(Dictionary<string, int> values, string name, int min, int max) =>
            values[name] >= min && values[name] <= max ? values[name] :
            throw new ArgumentOutOfRangeException(name, $"Expected a value between {min} and {max}.");

        var optionNames = args.Where((_, index) => index % 2 == 0).ToHashSet(StringComparer.Ordinal);
        var phasedScenario = scenario == "phased";
        var timings = scenario == "timings";
        var push = scenario == "push";
        if (push && (server is not null || route is not null || optionNames.Contains("--registrations")))
            throw new ArgumentException("--scenario push is local-only and cannot be combined with --route or --registrations.");
        int? registrations = optionNames.Contains("--registrations") ? Check(values, "--registrations", 1, 10_000) : null;
        if (timings && registrations.HasValue)
            throw new ArgumentException("--scenario timings cannot be combined with --registrations.");
        if (registrations.HasValue && server is null)
            throw new ArgumentException("--registrations requires --server.");
        if (registrations.HasValue && scenario != "phased" &&
            optionNames.Overlaps(new[] { "--clients", "--hold", "--seconds", "--connect-parallelism", "--route" }))
            throw new ArgumentException("Combine --registrations with WebSocket load options only in --scenario phased.");
        var mixed = scenario == "workload";
        int? postgresPort = optionNames.Contains("--postgres-port") ? Check(values, "--postgres-port", 1024, 65535) : null;
        if (mixed && (registrations.HasValue || route is not null || (server is null) != postgresPort.HasValue))
            throw new ArgumentException("--scenario workload requires either local --postgres-port or isolated --server, with no --route or --registrations.");
        if (!mixed && postgresPort.HasValue)
            throw new ArgumentException("--postgres-port is only for --scenario workload.");
        var clients = Check(values, "--clients", 1, 10_000);
        if (phasedScenario && (!registrations.HasValue || registrations.Value < clients || route is not null))
            throw new ArgumentException("--scenario phased requires --registrations >= --clients and defines its own route order.");
        if (!registrations.HasValue && optionNames.Contains("--registration-parallelism"))
            throw new ArgumentException("--registration-parallelism requires --registrations.");

        return new(clients, Check(values, "--hold", 0, 120),
            Check(values, "--seconds", 1, 120), Check(values, "--connect-parallelism", 1, 128), server,
            route ?? LoadRoute.Fabric, registrations, Check(values, "--registration-parallelism", 1, 128), phasedScenario, mixed, postgresPort, timings, push);
    }

    private static Uri ParseTestEndpoint(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
            uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !IPAddress.TryParse(uri.Host, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("--server requires a bare HTTP address with a private IPv4 address.");

        var b = ip.GetAddressBytes();
        if (!(IPAddress.IsLoopback(ip) || b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) ||
            (b[0] == 192 && b[1] == 168)))
            throw new ArgumentException("--server only accepts loopback and private LAN addresses.");

        return uri;
    }
}

internal sealed class LoadClient(ServiceProvider provider, int index) : IAsyncDisposable
{
    private CancellationTokenSource? connectionLifetime;
    public WssClientConnection Connection { get; private set; } = null!;
    public ILoadApi Api { get; private set; } = null!;
    public int Index { get; } = index;
    public bool Admitted { get; private set; }
    public gAPI.Core.Ids.ClientConnectionId InitialConnectionId { get; private set; } = new(-1);

    public static async Task<LoadClient> RegisterAsync(ClientConfig config, int index, CancellationToken admission, LatencyHistogram? loginLatency = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddAutoAuthClient(config);
        services.AddAutoWssClient(config);
        var provider = services.BuildServiceProvider();
        try
        {
            var account = provider.GetRequiredService<IAccountServiceApi>();
            var identity = $"load-{Guid.NewGuid():N}-{index}";
            var password = $"Load!42-{Guid.NewGuid():N}";
            var result = await account.RegisterAsync(identity, identity + "@example.test", password, password, admission);
            if (!result.Success)
                throw new LoadRegistrationException(result.Error?.ToString() ?? "Rejected");
            if (loginLatency is not null)
            {
                // Registration signs the provisioning session in. Use a fresh browser session for real login.
                await provider.DisposeAsync();
                provider = services.BuildServiceProvider();
                var started = Stopwatch.GetTimestamp();
                var login = await provider.GetRequiredService<IAccountServiceApi>()
                    .LoginAsync(identity + "@example.test", password, admission);
                if (!login.Success)
                    throw new LoadRegistrationException("login:" + (login.Error?.ToString() ?? "Rejected"));
                loginLatency.Record(Stopwatch.GetElapsedTime(started));
            }
            return new(provider, index);
        }
        catch
        {
            await provider.DisposeAsync();
            throw;
        }
    }

    public async Task ConnectAsync(CancellationToken lifetime, CancellationToken admission)
    {
        connectionLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        try
        {
            Connection = (WssClientConnection)provider.GetRequiredService<IWssClientConnection>();
            Api = provider.GetRequiredService<ILoadApi>();
            Connection.Start(connectionLifetime.Token);
            await Connection.WaitForConnectionAsync(admission);
            while (!Connection.IsConnected || Connection.ClientConnectionId.Value < 0 || Connection.FabricConnectionId.Value < 0)
                await Task.Delay(25, admission);
            InitialConnectionId = Connection.ClientConnectionId;
            Admitted = true;
        }
        catch
        {
            await connectionLifetime.CancelAsync();
            throw;
        }
    }

    public async Task LogoffAsync(CancellationToken ct)
    {
        if (connectionLifetime is not null)
            await connectionLifetime.CancelAsync();
        var result = await provider.GetRequiredService<IAccountServiceApi>().LogoffAsync(ct);
        if (!result.Success)
            throw new LoadRegistrationException(result.Error?.ToString() ?? "Rejected");
    }

    public async ValueTask DisposeAsync()
    {
        if (connectionLifetime is not null)
        {
            await connectionLifetime.CancelAsync();
            connectionLifetime.Dispose();
        }
        await provider.DisposeAsync();
    }
}

internal sealed class LoadRegistrationException(string error) : Exception(error);

internal sealed class LatencyHistogram
{
    // 0.1 ms buckets up to the per-call deadline, with a final overflow bucket.
    private readonly long[] buckets = new long[60_001];
    private long count;
    public long Count => Interlocked.Read(ref count);

    public void Record(TimeSpan duration)
    {
        var bucket = (int)Math.Clamp(Math.Ceiling(duration.TotalMilliseconds * 10), 0, buckets.Length - 1);
        Interlocked.Increment(ref buckets[bucket]);
        Interlocked.Increment(ref count);
    }

    public double Percentile(double percentile)
    {
        var target = (long)Math.Ceiling(Count * percentile);
        long total = 0;
        for (var i = 0; i < buckets.Length; i++)
        {
            total += buckets[i];
            if (total >= target) return i / 10.0;
        }
        return (buckets.Length - 1) / 10.0;
    }
}
