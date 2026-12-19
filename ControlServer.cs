using System;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

namespace PulseRoute;

public sealed class ControlServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Action<string> _command;
    private CancellationTokenSource? _cts;
    public ControlServer(Action<string> command) { _command = command; _listener.Prefixes.Add("http://127.0.0.1:39123/"); }
    public void Start()
    {
        try { _listener.Start(); _cts = new CancellationTokenSource(); _ = ListenAsync(_cts.Token); DiagnosticLog.Add("Interfejs Stream Deck uruchomiony na porcie 39123"); }
        catch (Exception ex) { DiagnosticLog.Add("Nie można uruchomić interfejsu Stream Deck: " + ex.Message); }
    }
    private async Task ListenAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync().ConfigureAwait(false); } catch { break; }
            var command = context.Request.Url?.AbsolutePath.Trim('/').ToLowerInvariant() ?? "";
            if (command is "mute" or "record" or "diagnostics" || command.StartsWith("channel/", StringComparison.OrdinalIgnoreCase) || command.StartsWith("bus/", StringComparison.OrdinalIgnoreCase)) { _command(command); Write(context, 200, "{\"ok\":true,\"command\":\"" + command + "\"}", "application/json"); }
            else if (command is "status" or "health") Write(context, 200, JsonSerializer.Serialize(new { ok = true, online = true, application = "VAR Mixer", version = "2.42" }), "application/json");
            else Write(context, 404, "Unknown command");
        }
    }
    private static void Write(HttpListenerContext context, int code, string body, string contentType = "text/plain; charset=utf-8")
    {
        var bytes = Encoding.UTF8.GetBytes(body); context.Response.StatusCode = code; context.Response.ContentType = contentType; context.Response.Headers["Access-Control-Allow-Origin"] = "*"; context.Response.ContentLength64 = bytes.Length; context.Response.OutputStream.Write(bytes, 0, bytes.Length); context.Response.Close();
    }
    public void Dispose() { try { _cts?.Cancel(); _listener.Stop(); _listener.Close(); } catch { } }
}
