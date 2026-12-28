using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace ProbeCast.Web;

internal sealed class DashboardServer : IAsyncDisposable
{
    private const string ResourcePrefix = "ProbeCast.Dashboard.";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private WebApplication? _app;
    private WifiAddress? _wifi;
    private int _port;
    private DashboardFrame _frame = DashboardFrame.Empty;

    public void Publish(DashboardFrame frame) => Volatile.Write(ref _frame, frame);

    public async Task<(Uri? Address, string Status)> RefreshAsync(int port)
    {
        var wifi = WifiAddress.Find();
        if (_app is not null && wifi == _wifi && port == _port)
            return (MakeUri(wifi!, port), "");

        await DisposeAsync().ConfigureAwait(false);
        if (wifi is null)
            return (null, "Connect this laptop to Wi-Fi to share the dashboard.");

        var address = MakeUri(wifi, port);
        try
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                Args = [],
                ContentRootPath = AppContext.BaseDirectory
            });
            builder.Configuration.Sources.Clear();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxConcurrentUpgradedConnections = 16;
                options.Limits.MaxRequestBodySize = 0;
                options.Listen(wifi.Address, port, endpoint => endpoint.Protocols = HttpProtocols.Http1);
            });

            var app = builder.Build();
            try
            {
                Configure(app, wifi, address);
                await app.StartAsync().ConfigureAwait(false);
            }
            catch
            {
                await app.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            _app = app;
            _wifi = wifi;
            _port = port;
            return (address, "");
        }
        catch (Exception exception) when (exception is IOException or SocketException or InvalidOperationException)
        {
            return (null, $"Could not start the Wi-Fi dashboard on port {port}. {exception.Message}");
        }
    }

    private void Configure(WebApplication app, WifiAddress wifi, Uri address)
    {
        string host = wifi.Address.ToString();
        string origin = address.GetLeftPart(UriPartial.Authority);
        app.Use(async (context, next) =>
        {
            if (!wifi.Contains(context.Connection.RemoteIpAddress))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            if (!string.Equals(context.Request.Host.Host, host, StringComparison.Ordinal)
                || (context.Request.Host.Port ?? 80) != address.Port)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers.ContentSecurityPolicy =
                $"default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; connect-src ws://{address.Authority}; " +
                "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            await next(context);
        });

        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(20),
            AllowedOrigins = { origin }
        });

        MapAsset(app, "/", "index.html", "text/html; charset=utf-8");
        MapAsset(app, "/dashboard.css", "dashboard.css", "text/css; charset=utf-8");
        MapAsset(app, "/dashboard.js", "dashboard.js", "application/javascript; charset=utf-8");
        MapAsset(app, "/icon.png", "icon.png", "image/png");
        app.MapGet("/live", (HttpContext context) => StreamAsync(context, app.Lifetime.ApplicationStopping));
    }

    private static void MapAsset(WebApplication app, string route, string name, string contentType)
    {
        using var resource = typeof(DashboardServer).Assembly.GetManifestResourceStream(ResourcePrefix + name)
            ?? throw new InvalidOperationException($"Missing dashboard asset {name}.");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        var bytes = buffer.ToArray();
        app.MapGet(route, () => Results.Bytes(bytes, contentType));
    }

    private async Task StreamAsync(HttpContext context, CancellationToken applicationStopping)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, applicationStopping);
        var receive = WatchForClientCloseAsync(socket, stop);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var lastSampleByProbe = new Dictionary<string, long>();
        DashboardFrame? lastFrame = null;

        try
        {
            do
            {
                var frame = Volatile.Read(ref _frame);
                if (ReferenceEquals(lastFrame, frame))
                    continue;

                var samples = new List<DashboardSample>();
                foreach (var sample in frame.Samples)
                {
                    if (lastSampleByProbe.TryGetValue(sample.Id, out long lastTime) && sample.Time <= lastTime)
                        continue;

                    samples.Add(sample);
                    lastSampleByProbe[sample.Id] = sample.Time;
                }

                var message = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    frame.CookTitle,
                    frame.PollIntervalSeconds,
                    frame.Time,
                    frame.Probes,
                    frame.SharedTargets,
                    // Sent as elapsed time because the phone's clock may not match this one.
                    Stopwatch = new
                    {
                        Elapsed = (long)(frame.Stopwatch?.Elapsed(DateTimeOffset.UtcNow).TotalMilliseconds ?? 0),
                        Running = frame.Stopwatch?.IsRunning ?? false
                    },
                    Samples = samples
                }, JsonOptions);

                using var sendTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                sendTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                await socket.SendAsync(message.AsMemory(), WebSocketMessageType.Text, true, sendTimeout.Token);
                lastFrame = frame;
            }
            while (await timer.WaitForNextTickAsync(stop.Token));
        }
        catch (OperationCanceledException)
        {
            // A closed laptop window, a departed client, or a stalled send ends this stream.
        }
        catch (WebSocketException)
        {
            // The browser can reconnect after losing Wi-Fi.
        }
        finally
        {
            await stop.CancelAsync();
            await receive;
        }

        if (socket.State == WebSocketState.CloseReceived)
        {
            try
            {
                using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", closeTimeout.Token);
            }
            catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
            {
                // The client already ended the connection.
            }
        }
    }

    private static async Task WatchForClientCloseAsync(WebSocket socket, CancellationTokenSource stop)
    {
        try
        {
            await socket.ReceiveAsync(new byte[1].AsMemory(), stop.Token);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
            // This connection only sends readings.
        }
        finally
        {
            await stop.CancelAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not { } app)
            return;

        _app = null;
        _wifi = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await app.StopAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            // Disposing the host releases its listening socket if shutdown took too long.
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static Uri MakeUri(WifiAddress wifi, int port) => new($"http://{wifi.Address}:{port}/");
}
