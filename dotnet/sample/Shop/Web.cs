using System.Text.Json;
using System.Text.Json.Serialization;
using Kepler.Calls;
using Kepler.Shop.Estate;

namespace Kepler.Shop;

/// <summary>What the page needs. Only for browsers on this machine, and only for this page.</summary>
internal static partial class Web
{
    private static readonly TimeSpan CallInterval = TimeSpan.FromMilliseconds(100);
    private const int CallIntervalsPerState = 5;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    public static void Map(WebApplication app, ZooKeeperProcess zooKeeper)
    {
        app.Use(GuardAsync);
        app.MapGet("/", () => Results.Stream(typeof(Web).Assembly.GetManifestResourceStream("index.html")!, "text/html; charset=utf-8"));
        app.MapGet("/api/state", (Journal journal, Scenes scenes) => Results.Json(StateOf(journal, scenes, zooKeeper), Json));
        app.MapGet("/api/events", (HttpContext http, Journal journal, Scenes scenes) => EventsAsync(http, journal, () => StateOf(journal, scenes, zooKeeper), app.Lifetime.ApplicationStopping));
        app.MapPost("/api/scenes/{number:int}/{step:int}", (int number, int step, Scenes scenes) => CommandAsync(app.Logger, async () => await scenes.PlayAsync(number, step)));
        app.MapPost("/api/instances/{name}/{command}", (string name, string command, Scenes scenes, Journal journal) =>
            CommandAsync(app.Logger, async () => await scenes.DirectAsync(name, command) ? StateOf(journal, scenes, zooKeeper) : null));
        app.MapPost("/api/orders", (Scenes scenes) => CommandAsync(app.Logger, async () => await scenes.OrderAsync()));
        app.MapPost("/api/reset", (Scenes scenes, Journal journal) => CommandAsync(app.Logger, async () =>
        {
            await scenes.ResetAsync();
            return StateOf(journal, scenes, zooKeeper);
        }));
    }

    /// <summary>
    /// A web site that the user visits can send requests to this machine, and give itself the address of this machine. It cannot hide its
    /// own name, though: a browser puts that into <c>Origin</c> or <c>Host</c>.
    /// </summary>
    private static Task GuardAsync(HttpContext http, RequestDelegate next)
    {
        // Such a site could also show this page in a frame that nobody sees, and have the user click on it
        http.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data:; frame-ancestors 'none'";
        http.Response.Headers.XFrameOptions = "DENY";
        var origin = http.Request.Headers.Origin;
        if (http.Request.Host.Host is "127.0.0.1" or "localhost" && (origin.Count == 0 || origin == $"http://{http.Request.Host}"))
        {
            return next(http);
        }

        http.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    private static object StateOf(Journal journal, Scenes scenes, ZooKeeperProcess zooKeeper)
    {
        var view = journal.View();
        return new
        {
            view.Calls,
            view.PerSecond,
            view.Failed,
            view.Repeated,
            view.SlowestMs,
            view.Taken,
            Busy = scenes.IsBusy,
            AskTwo = scenes.AsksTwo,
            ZooKeeper = new { Pid = zooKeeper.ProcessId },
            view.Instances,
            Scenes = scenes.View,
            view.Mismatches,
            view.Log,
        };
    }

    /// <param name="command">Null if there is no such thing. It goes on if the browser does not wait for it.</param>
    private static async Task<IResult> CommandAsync(ILogger logger, Func<Task<object?>> command)
    {
        try
        {
            return await command() is { } result ? Results.Json(result, Json) : Results.NotFound();
        }
        catch (CommandException refusal)
        {
            return Results.Json(new { refusal.Message }, Json, statusCode: StatusCodes.Status409Conflict);
        }
        catch (OperationCanceledException)
        {
            return Results.Json(new { Message = "The shop closes." }, Json, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (Exception failure) when (failure is ShopException or KeplerException)
        {
            LogFailure(logger, failure);
            return Results.Json(new { failure.Message }, Json, statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    [LoggerMessage(1, LogLevel.Warning, "A command of the page has failed")]
    private static partial void LogFailure(ILogger logger, Exception failure);

    private static async Task EventsAsync(HttpContext http, Journal journal, Func<object> state, CancellationToken stopping)
    {
        // The server waits for open requests before it stops
        using var ends = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, stopping);
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-store";
        using var listener = journal.Listen();
        using var timer = new PeriodicTimer(CallInterval);
        try
        {
            for (var round = 0; round == 0 || await timer.WaitForNextTickAsync(ends.Token); round = (round + 1) % CallIntervalsPerState)
            {
                while (listener.Calls.TryRead(out var call))
                {
                    await WriteAsync("call", call);
                }

                if (round == 0)
                {
                    await WriteAsync("state", state());
                }

                await http.Response.Body.FlushAsync(ends.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // The page was closed, or the shop ends
        }

        Task WriteAsync(string kind, object data) => http.Response.WriteAsync($"event: {kind}\ndata: {JsonSerializer.Serialize(data, Json)}\n\n", ends.Token);
    }
}
