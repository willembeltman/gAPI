using System.Globalization;

internal static class LoadMenu
{
    private const string Direct = "Task<string> ProbeDirect(string runId, string payload, CancellationToken ct)";
    private const string Fabric = "Task<string> Probe(string runId, string payload, CancellationToken ct)";
    private const string DirectTimed = "Task<string> ProbeDirectTimed(string runId, string payload, CancellationToken ct)";
    private const string FabricTimed = "Task<string> ProbeTimed(string runId, string payload, CancellationToken ct)";
    private const string Push = "IAsyncEnumerable<string> EchoPush(string payload, CancellationToken ct)";
    private const string Register = "Task<BaseResponse> RegisterAsync(string userName, string email, string password, string passwordRepeat, CancellationToken ct)";
    private const string Login = "Task<BaseResponse> LoginAsync(string email, string password, CancellationToken ct)";
    private const string Logoff = "Task<BaseResponse> LogoffAsync(CancellationToken ct)";
    private const string ReadActivity = "Task<string[]> ReadRecentActivity(string runId, CancellationToken ct)";
    private const string WriteActivity = "Task AppendActivity(string runId, string payload, CancellationToken ct)";

    private sealed record Scenario(string Title, string? Argument, bool HasRoute = false, bool NeedsServer = false);
    private static readonly Scenario[] Scenarios =
    [
        new("WebSocket-echo", null, HasRoute: true),
        new("WebSocket- en Fabric-timing per onderdeel", "timings", HasRoute: true),
        new("Server naar WebSocket-client (push)", "push"),
        new("Gemengde workload met PostgreSQL", "workload"),
        new("Alleen PostgreSQL-accountregistratie", null, NeedsServer: true),
        new("WebSocket vóór en na registratie", "phased", NeedsServer: true)
    ];

    public static LoadOptions? Read(TextReader input, TextWriter output)
    {
        try
        {
            while (true)
            {
                output.WriteLine();
                output.WriteLine("gAPI-loadtest");
                output.WriteLine("Kies een scenario. Typ q om af te sluiten.");
                for (var i = 0; i < Scenarios.Length; i++)
                {
                    output.WriteLine($"  {i + 1}. {Scenarios[i].Title}");
                    WriteSignatures(output, i + 1);
                }

                var selection = Number(input, output, "Scenario", 1, 1, Scenarios.Length);
                var scenario = Scenarios[selection - 1];
                var values = new List<string>();
                void Add(string name, object value) =>
                    values.AddRange([name, Convert.ToString(value, CultureInfo.InvariantCulture)!]);

                if (scenario.Argument is { } argument)
                    Add("--scenario", argument);

                var registrationsOnly = selection == 5;
                if (!registrationsOnly)
                {
                    Add("--clients", Number(input, output, "Aantal clients", 100, 1, 10_000));
                    Add("--connect-parallelism", Number(input, output, "Max. verbindingen tegelijk opstarten", 32, 1, 128));
                    Add("--seconds", Number(input, output, "Meettijd in seconden", selection == 4 ? 120 : 30, 1, 120));
                    Add("--hold", Number(input, output, "Rustpauze vóór de meting in seconden", 3, 0, 120));
                }

                if (scenario.HasRoute)
                {
                    output.WriteLine($"  1. Direct:     {(selection == 2 ? DirectTimed : Direct)}");
                    output.WriteLine($"  2. Via Fabric: {(selection == 2 ? FabricTimed : Fabric)}");
                    output.WriteLine("  3. Beide");
                    Add("--route", Number(input, output, "Route", 3, 1, 3) switch { 1 => "direct", 2 => "fabric", _ => "both" });
                }

                if (selection != 3)
                {
                    var remote = scenario.NeedsServer;
                    if (!remote)
                    {
                        output.WriteLine("Testomgeving: 1. Lokale AppHost, 2. Bestaande geïsoleerde testserver");
                        remote = Number(input, output, "Omgeving", 1, 1, 2) == 2;
                    }

                    if (remote)
                        Add("--server", Value(input, output, "HTTP-adres van de geïsoleerde testserver", null));
                    else if (selection == 4)
                    {
                        output.WriteLine("Gebruik een aparte, tijdelijke PostgreSQL-instantie op localhost.");
                        Add("--postgres-port", Number(input, output, "Lokale PostgreSQL-testpoort", 15432, 1024, 65535));
                    }
                }

                if (scenario.NeedsServer)
                {
                    var min = registrationsOnly ? 1 : int.Parse(values[values.IndexOf("--clients") + 1], CultureInfo.InvariantCulture);
                    Add("--registrations", Number(input, output, "Aantal registraties", Math.Max(100, min), min, 10_000));
                    Add("--registration-parallelism", Number(input, output, "Max. registraties tegelijk", 8, 1, 128));
                }

                LoadOptions options;
                try { options = LoadOptions.Parse([.. values]); }
                catch (ArgumentException ex)
                {
                    output.WriteLine(ex.Message);
                    continue;
                }

                output.WriteLine();
                output.WriteLine($"Gekozen: {scenario.Title}");
                WriteSignatures(output, selection, options.Route);
                if (!registrationsOnly)
                    output.WriteLine($"  {options.Clients} clients, {options.ConnectParallelism} tegelijk verbinden, {options.Seconds}s meten na {options.HoldSeconds}s rust.");
                if (scenario.HasRoute)
                    output.WriteLine($"  Route: {options.Route}.");
                if (options.Registrations is { } count)
                    output.WriteLine($"  {count} registraties, {options.RegistrationParallelism} tegelijk.");
                output.WriteLine(options.Server is { } endpoint
                    ? $"  Testserver: {endpoint}"
                    : $"  Lokale AppHost{(options.PostgresPort is { } port ? $", PostgreSQL op poort {port}" : "")}.");
                output.WriteLine($"  Voor scripts: dotnet run -c Release -- {string.Join(" ", values)}");

                while (true)
                {
                    var action = Value(input, output, "[s] Starten, [w] wijzigen, [q] afsluiten", "q");
                    if (action.Equals("s", StringComparison.OrdinalIgnoreCase))
                        return options;
                    if (action.Equals("w", StringComparison.OrdinalIgnoreCase))
                        break;
                }
            }
        }
        catch (MenuClosedException)
        {
            return null;
        }
    }

    private static void WriteSignatures(TextWriter output, int scenario, LoadRoute? route = null)
    {
        void Line(string signature) => output.WriteLine($"       {signature}");
        switch (scenario)
        {
            case 1:
            case 2:
                if (route is null or LoadRoute.Direct or LoadRoute.Both)
                    Line(scenario == 2 ? DirectTimed : Direct);
                if (route is null or LoadRoute.Fabric or LoadRoute.Both)
                    Line(scenario == 2 ? FabricTimed : Fabric);
                break;
            case 3:
                Line(Push);
                break;
            case 4:
                Line(Login);
                Line(ReadActivity);
                Line(WriteActivity);
                Line(Fabric);
                Line(Logoff);
                break;
            case 5:
                Line(Register);
                break;
            case 6:
                Line(Register);
                Line(Direct);
                Line(Fabric);
                break;
        }
    }

    private static int Number(TextReader input, TextWriter output, string label, int fallback, int min, int max)
    {
        while (true)
        {
            var value = Value(input, output, label, fallback.ToString(CultureInfo.InvariantCulture));
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max)
                return number;
            output.WriteLine($"Kies een geheel getal van {min} tot {max}.");
        }
    }

    private static string Value(TextReader input, TextWriter output, string label, string? fallback)
    {
        while (true)
        {
            output.Write(fallback is null ? $"{label}: " : $"{label} [{fallback}]: ");
            output.Flush();
            var value = input.ReadLine()?.Trim();
            if (value is null || value.Equals("q", StringComparison.OrdinalIgnoreCase))
                throw new MenuClosedException();
            if (value.Length != 0)
                return value;
            if (fallback is not null)
            {
                if (fallback == "q")
                    throw new MenuClosedException();
                return fallback;
            }
        }
    }

    private sealed class MenuClosedException : Exception;
}
