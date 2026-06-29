using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
});

var app = builder.Build();
var catalog = AircraftCatalog.CreateDefault();
var telemetry = new TelemetryStream(catalog);
var sockets = new ConcurrentDictionary<Guid, WebSocket>();
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
};

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();

app.MapGet("/api/status", () => Results.Ok(new
{
    name = "DCSDisplay Dashboard Server",
    aircraft = telemetry.Current.Aircraft,
    aircraftId = telemetry.Current.AircraftId,
    dataSource = "simulated",
    connectedClients = sockets.Count,
    startedAt = telemetry.StartedAt
}));

app.MapGet("/api/aircraft", () => Results.Ok(catalog.Profiles));
app.MapPost("/api/sim/aircraft/{aircraftId}", (string aircraftId) =>
{
    if (!catalog.TryGet(aircraftId, out _))
    {
        return Results.NotFound(new { message = $"Unknown aircraft '{aircraftId}'." });
    }

    telemetry.SetAircraft(aircraftId);
    return Results.Ok(telemetry.Current);
});

app.MapGet("/api/dashboards/templates/mig-29-fuel-rwr", () => Results.Ok(DashboardTemplate.CreateMig29FuelRwr()));

app.Map("/ws/dashboard", async context =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsync("Expected a WebSocket request.");
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var id = Guid.NewGuid();
    sockets[id] = socket;
    Console.WriteLine($"Client connected: {id}");

    try
    {
        await ReceiveCommandsAsync(id, socket, jsonOptions);
    }
    finally
    {
        sockets.TryRemove(id, out _);
        Console.WriteLine($"Client disconnected: {id}");
    }
});

var broadcast = Task.Run(async () =>
{
    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
    while (await timer.WaitForNextTickAsync())
    {
        var packet = telemetry.Next();
        var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new ServerMessage("telemetry", packet), jsonOptions));

        foreach (var (id, socket) in sockets.ToArray())
        {
            if (socket.State != WebSocketState.Open)
            {
                sockets.TryRemove(id, out _);
                continue;
            }

            try
            {
                await socket.SendAsync(payload, WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch
            {
                sockets.TryRemove(id, out _);
            }
        }
    }
});

app.Run();

static async Task ReceiveCommandsAsync(Guid clientId, WebSocket socket, JsonSerializerOptions jsonOptions)
{
    var buffer = new byte[4096];

    while (socket.State == WebSocketState.Open)
    {
        var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
        if (result.MessageType == WebSocketMessageType.Close)
        {
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None);
            return;
        }

        var message = Encoding.UTF8.GetString(buffer, 0, result.Count);
        var command = JsonSerializer.Deserialize<ClientCommand>(message, jsonOptions);
        if (command is not null)
        {
            Console.WriteLine($"Command from {clientId}: {command.Action} -> {command.Target} ({command.Value})");
        }
    }
}

sealed record ServerMessage(string Type, object Payload);
sealed record ClientCommand(string Action, string Target, string? Value);

sealed class TelemetryStream
{
    private readonly AircraftCatalog _catalog;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private string _aircraftId = "mig-29a";
    private double _tick;

    public TelemetryStream(AircraftCatalog catalog)
    {
        _catalog = catalog;
        Current = AircraftTelemetry.CreateInitial(catalog.Get(_aircraftId));
    }

    public DateTimeOffset StartedAt => _startedAt;
    public AircraftTelemetry Current { get; private set; }

    public void SetAircraft(string aircraftId)
    {
        _aircraftId = aircraftId;
        _tick = 0;
        Current = AircraftTelemetry.CreateInitial(_catalog.Get(_aircraftId));
    }

    public AircraftTelemetry Next()
    {
        var profile = _catalog.Get(_aircraftId);
        _tick += 0.1;
        var fuel = Math.Max(0, profile.FuelCapacityKg - (_tick * Math.Max(1.2, profile.FuelCapacityKg / 1900.0)));
        var leftRpm = profile.EngineBaseline + Math.Sin(_tick * 0.9) * 4;
        var rightRpm = profile.EngineBaseline + 1 + Math.Cos(_tick * 0.7) * 3.5;
        var aoa = 8.5 + Math.Sin(_tick * 0.45) * 5.5;
        var gLoad = 1 + Math.Max(0, Math.Sin(_tick * 0.35)) * 3.6;
        var ias = profile.SpeedBaselineKts + Math.Sin(_tick * 0.28) * 35;
        var altitude = 14300 + Math.Sin(_tick * 0.16) * 2200;
        var threatSweep = (_tick * 28) % 360;
        var radarSweep = (_tick * 20) % 90 - 45;

        Current = new AircraftTelemetry(
            AircraftId: profile.Id,
            Aircraft: profile.DisplayName,
            Time: DateTimeOffset.UtcNow,
            Values: new Dictionary<string, object>
            {
                ["fuel.totalKg"] = Math.Round(fuel, 0),
                ["fuel.capacityKg"] = profile.FuelCapacityKg,
                ["engine.leftRpm"] = Math.Round(leftRpm, 1),
                ["engine.rightRpm"] = Math.Round(rightRpm, 1),
                ["flight.aoa"] = Math.Round(aoa, 1),
                ["flight.gLoad"] = Math.Round(gLoad, 1),
                ["flight.iasKts"] = Math.Round(ias, 0),
                ["flight.altitudeFt"] = Math.Round(altitude, 0),
                ["gear.noseDown"] = true,
                ["warnings.masterCaution"] = fuel < 900 || Math.Sin(_tick * 0.6) > 0.96,
                ["aircraft.theme"] = profile.Theme,
                ["aircraft.systems"] = profile.Systems,
                ["radar.mode"] = profile.RadarStyle,
                ["radar.scanAzimuth"] = Math.Round(radarSweep, 1),
                ["radar.contacts"] = CreateRadarContacts(profile, _tick),
                ["rwr.contacts"] = new[]
                {
                    new RwrContact("29", Math.Round(threatSweep, 1), 0.72, Math.Sin(_tick * 0.8) > 0.72),
                    new RwrContact("SAM", Math.Round((threatSweep + 146) % 360, 1), 0.44, false),
                    new RwrContact("AAA", Math.Round((threatSweep + 258) % 360, 1), 0.31, false)
                }
            });

        return Current;
    }

    private static RadarContact[] CreateRadarContacts(AircraftProfile profile, double tick)
    {
        if (!profile.Systems.Contains("radar"))
        {
            return Array.Empty<RadarContact>();
        }

        return profile.RadarStyle switch
        {
            "f22-tactical" => new[]
            {
                new RadarContact("B1", 18 + Math.Sin(tick * 0.21) * 8, 32, 23000, "hostile", true, true),
                new RadarContact("F1", -28 + Math.Cos(tick * 0.18) * 6, 21, 26000, "friendly", false, true),
                new RadarContact("U1", 42, 48, 19000, "unknown", false, false)
            },
            "nato-bscope" => new[]
            {
                new RadarContact("T1", 14 + Math.Sin(tick * 0.2) * 7, 26, 18000, "hostile", true, false),
                new RadarContact("T2", -34, 42, 22000, "unknown", false, false)
            },
            "soviet-hdd" => new[]
            {
                new RadarContact("1", -18 + Math.Sin(tick * 0.17) * 9, 24, 16000, "unknown", true, false),
                new RadarContact("2", 31, 51, 24000, "unknown", false, false)
            },
            "attack-ccip" => new[]
            {
                new RadarContact("CCIP", 0, 8 + Math.Sin(tick * 0.3) * 2, 0, "ground", true, false)
            },
            _ => Array.Empty<RadarContact>()
        };
    }
}

sealed record AircraftTelemetry(string AircraftId, string Aircraft, DateTimeOffset Time, IReadOnlyDictionary<string, object> Values)
{
    public static AircraftTelemetry CreateInitial(AircraftProfile profile) => new(profile.Id, profile.DisplayName, DateTimeOffset.UtcNow, new Dictionary<string, object>
    {
        ["fuel.totalKg"] = profile.FuelCapacityKg,
        ["fuel.capacityKg"] = profile.FuelCapacityKg,
        ["engine.leftRpm"] = profile.EngineBaseline,
        ["engine.rightRpm"] = profile.EngineBaseline,
        ["flight.aoa"] = 8.5,
        ["flight.gLoad"] = 1,
        ["flight.iasKts"] = profile.SpeedBaselineKts,
        ["flight.altitudeFt"] = 14300,
        ["gear.noseDown"] = true,
        ["warnings.masterCaution"] = false,
        ["aircraft.theme"] = profile.Theme,
        ["aircraft.systems"] = profile.Systems,
        ["radar.mode"] = profile.RadarStyle,
        ["radar.scanAzimuth"] = 0,
        ["radar.contacts"] = Array.Empty<RadarContact>(),
        ["rwr.contacts"] = Array.Empty<RwrContact>()
    });
}

sealed record RwrContact(string Label, double BearingDeg, double Strength, bool Locked);
sealed record RadarContact(string Label, double AzimuthDeg, double RangeNm, double AltitudeFt, string Kind, bool Locked, bool Datalink);

sealed class AircraftCatalog
{
    private readonly Dictionary<string, AircraftProfile> _profiles;

    private AircraftCatalog(IEnumerable<AircraftProfile> profiles)
    {
        _profiles = profiles.ToDictionary(profile => profile.Id, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<AircraftProfile> Profiles => _profiles.Values.OrderBy(profile => profile.Collection).ThenBy(profile => profile.DisplayName).ToArray();

    public AircraftProfile Get(string id) => _profiles[id];
    public bool TryGet(string id, out AircraftProfile? profile) => _profiles.TryGetValue(id, out profile);

    public static AircraftCatalog CreateDefault() => new(new[]
    {
        new AircraftProfile("f-15c", "F-15C Eagle", "Flaming Cliffs", "nato-modern", "nato-bscope", 6100, 82, 420,
            new[] { "flight", "fuel", "engine", "radar", "rwr", "weapons", "virtual-input" },
            new[] { "flight.aoa", "flight.gLoad", "flight.iasKts", "flight.altitudeFt", "fuel.totalKg", "engine.leftRpm", "engine.rightRpm", "radar.contacts", "rwr.contacts" }),
        new AircraftProfile("a-10a", "A-10A Warthog", "Flaming Cliffs", "nato-attack", "attack-ccip", 5029, 76, 245,
            new[] { "flight", "fuel", "engine", "rwr", "weapons", "attack", "virtual-input" },
            new[] { "flight.aoa", "flight.gLoad", "flight.iasKts", "flight.altitudeFt", "fuel.totalKg", "engine.leftRpm", "engine.rightRpm", "rwr.contacts" }),
        new AircraftProfile("su-25", "Su-25 Frogfoot", "Flaming Cliffs", "soviet-analog", "attack-ccip", 2835, 80, 290,
            new[] { "flight", "fuel", "engine", "weapons", "attack", "virtual-input" },
            new[] { "flight.aoa", "flight.gLoad", "flight.iasKts", "flight.altitudeFt", "fuel.totalKg", "engine.leftRpm", "engine.rightRpm" }),
        new AircraftProfile("su-25t", "Su-25T Frogfoot", "Flaming Cliffs", "soviet-analog", "attack-ccip", 3790, 80, 285,
            new[] { "flight", "fuel", "engine", "rwr", "weapons", "attack", "virtual-input" },
            new[] { "flight.aoa", "flight.gLoad", "flight.iasKts", "flight.altitudeFt", "fuel.totalKg", "engine.leftRpm", "engine.rightRpm", "rwr.contacts" }),
        new AircraftProfile("su-27", "Su-27 Flanker", "Flaming Cliffs", "soviet-green", "soviet-hdd", 9400, 84, 430,
            new[] { "flight", "fuel", "engine", "radar", "irst", "rwr", "weapons", "virtual-input" },
            new[] { "flight.aoa", "flight.gLoad", "flight.iasKts", "flight.altitudeFt", "fuel.totalKg", "engine.leftRpm", "engine.rightRpm", "radar.contacts", "rwr.contacts" }),
        new AircraftProfile("su-33", "Su-33 Flanker-D", "Flaming Cliffs", "soviet-green", "soviet-hdd", 9500, 84, 410,
            new[] { "flight", "fuel", "engine", "radar", "irst", "rwr", "carrier", "weapons", "virtual-input" },
            new[] { "flight.aoa", "flight.gLoad", "flight.iasKts", "flight.altitudeFt", "fuel.totalKg", "engine.leftRpm", "engine.rightRpm", "radar.contacts", "rwr.contacts" }),
        new AircraftProfile("mig-29a", "MiG-29A Fulcrum", "Flaming Cliffs", "soviet-green", "soviet-hdd", 3470, 78, 430,
            new[] { "flight", "fuel", "engine", "radar", "irst", "rwr", "weapons", "virtual-input" },
            new[] { "flight.aoa", "flight.gLoad", "flight.iasKts", "flight.altitudeFt", "fuel.totalKg", "engine.leftRpm", "engine.rightRpm", "radar.contacts", "rwr.contacts" }),
        new AircraftProfile("mig-29s", "MiG-29S Fulcrum-C", "Flaming Cliffs", "soviet-green", "soviet-hdd", 3470, 78, 430,
            new[] { "flight", "fuel", "engine", "radar", "irst", "rwr", "weapons", "virtual-input" },
            new[] { "flight.aoa", "flight.gLoad", "flight.iasKts", "flight.altitudeFt", "fuel.totalKg", "engine.leftRpm", "engine.rightRpm", "radar.contacts", "rwr.contacts" }),
        new AircraftProfile("j-11a", "J-11A Flanker", "Flaming Cliffs", "soviet-green", "soviet-hdd", 9400, 84, 430,
            new[] { "flight", "fuel", "engine", "radar", "irst", "rwr", "weapons", "virtual-input" },
            new[] { "flight.aoa", "flight.gLoad", "flight.iasKts", "flight.altitudeFt", "fuel.totalKg", "engine.leftRpm", "engine.rightRpm", "radar.contacts", "rwr.contacts" }),
        new AircraftProfile("f-22a", "F-22A Raptor", "Community Mod", "stealth-glass", "f22-tactical", 8200, 86, 520,
            new[] { "flight", "fuel", "engine", "radar", "datalink", "rwr", "weapons", "virtual-input" },
            new[] { "flight.aoa", "flight.gLoad", "flight.iasKts", "flight.altitudeFt", "fuel.totalKg", "engine.leftRpm", "engine.rightRpm", "radar.contacts", "rwr.contacts" })
    });
}

sealed record AircraftProfile(
    string Id,
    string DisplayName,
    string Collection,
    string Theme,
    string RadarStyle,
    int FuelCapacityKg,
    double EngineBaseline,
    double SpeedBaselineKts,
    IReadOnlyList<string> Systems,
    IReadOnlyList<string> Bindings);

sealed record DashboardTemplate(string Aircraft, string Name, IReadOnlyList<DashboardWidget> Widgets)
{
    public static DashboardTemplate CreateMig29FuelRwr() => new(
        "MiG-29A",
        "Fuel + RWR",
        new[]
        {
            new DashboardWidget("fuel-main", "gauge", "Fuel", "fuel.totalKg", 36, 36, 260, 260),
            new DashboardWidget("rwr-main", "rwr", "RWR", "rwr.contacts", 328, 28, 340, 340),
            new DashboardWidget("rpm-left", "bar", "Left RPM", "engine.leftRpm", 36, 326, 280, 82),
            new DashboardWidget("rpm-right", "bar", "Right RPM", "engine.rightRpm", 36, 424, 280, 82),
            new DashboardWidget("caution", "lamp", "Master Caution", "warnings.masterCaution", 700, 44, 180, 94),
            new DashboardWidget("gear", "button", "Gear Toggle", "virtual.gearToggle", 700, 166, 180, 94)
        });
}

sealed record DashboardWidget(string Id, string Type, string Label, string Binding, int X, int Y, int W, int H);
