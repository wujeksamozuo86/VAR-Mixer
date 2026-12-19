using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PulseRoute;

public sealed class PhoneRemoteServer : IDisposable
{
    private readonly RemoteIdentity _identity;
    private readonly Func<Task<MixerRemoteState>> _state;
    private readonly Func<RemoteCommand, Task<MixerRemoteState>> _command;
    private readonly string _updates;
    private readonly TcpListener _tcp;
    private readonly UdpClient _udp;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(12, 12);
    private int _tlsFailures;
    public int Port => ((IPEndPoint)_tcp.LocalEndpoint).Port;
    public int DiscoveryPort => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
    public string Version => typeof(PhoneRemoteServer).Assembly.GetName().Version?.ToString(3) ?? "2.54.0";
    public PhoneRemoteServer(RemoteIdentity identity, Func<Task<MixerRemoteState>> state, Func<RemoteCommand, Task<MixerRemoteState>> command, string updates, int port = RemoteWire.ControlPort, int discoveryPort = RemoteWire.DiscoveryPort)
    {
        _identity = identity; _state = state; _command = command; _updates = updates;
        _tcp = new TcpListener(IPAddress.Any, port); _udp = new UdpClient(new IPEndPoint(IPAddress.Any, discoveryPort));
    }
    public void Start() { _tcp.Start(16); _ = AcceptAsync(); _ = DiscoverAsync(); }
    private async Task DiscoverAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var datagram = await _udp.ReceiveAsync(_stop.Token); if (datagram.Buffer.Length > 1024 || !RemoteWire.LocalPeer(datagram.RemoteEndPoint.Address)) continue;
                using var request = JsonDocument.Parse(datagram.Buffer);
                if (!request.RootElement.TryGetProperty("protocol", out var p) || p.GetString() != RemoteWire.DiscoveryProtocol || !request.RootElement.TryGetProperty("nonce", out var n)) continue;
                var nonce = n.GetString() ?? ""; if (nonce.Length < 16 || nonce.Length > 64) continue;
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new { protocol = RemoteWire.DiscoveryProtocol, nonce, serverId = _identity.Preferences.ServerId, name = Environment.MachineName, version = Version, port = Port, fingerprint = _identity.Fingerprint, pairing = _identity.PairingOpen }, RemoteWire.Json);
                await _udp.SendAsync(bytes, datagram.RemoteEndPoint, _stop.Token);
            }
            catch (OperationCanceledException) { break; } catch (ObjectDisposedException) { break; } catch { }
        }
    }
    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var peer = await _tcp.AcceptTcpClientAsync(_stop.Token);
                if (!RemoteWire.LocalPeer(((IPEndPoint)peer.Client.RemoteEndPoint!).Address) || !_slots.Wait(0)) { peer.Dispose(); continue; }
                _ = ServeAsync(peer);
            }
            catch (OperationCanceledException) { break; } catch (ObjectDisposedException) { break; } catch (SocketException) { if (_stop.IsCancellationRequested) break; }
        }
    }
    private async Task ServeAsync(TcpClient peer)
    {
        using (peer)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                peer.NoDelay = true;
                using var stream = new SslStream(peer.GetStream(), false);
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _identity.Certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, ClientCertificateRequired = false }, timeout.Token);
                var request = await RemoteWire.ReadAsync<RemoteRequest>(stream, timeout.Token);
                try
                {
                    var address = ((IPEndPoint)peer.Client.RemoteEndPoint!).Address.ToString();
                    if (request.Action == "pair") { await RemoteWire.WriteAsync(stream, _identity.Pair(request.Code, request.Name, address, request.ListenPort), timeout.Token); return; }
                    if (!_identity.Authorized(request.Token, address, request.ListenPort)) { await RemoteWire.WriteAsync(stream, new { ok = false, code = "unauthorized", error = "Telefon nie jest sparowany albo cofnięto jego dostęp." }, timeout.Token); return; }
                    if (request.Action == "state") await RemoteWire.WriteAsync(stream, new { ok = true, state = await _state() }, timeout.Token);
                    else if (request.Action == "command" && request.Command is not null) await RemoteWire.WriteAsync(stream, new { ok = true, state = await _command(request.Command) }, timeout.Token);
                    else if (request.Action is "update" or "downloadAndroid")
                    {
                        var package = ReleaseCatalog.BundledAndroid(_updates);
                        if (package is null) { await RemoteWire.WriteAsync(stream, new { ok = true, available = false }, timeout.Token); return; }
                        await RemoteWire.WriteAsync(stream, new { ok = true, available = true, android = package.Value.Artifact }, timeout.Token);
                        if (request.Action == "downloadAndroid") { await using var file = File.OpenRead(package.Value.File); await file.CopyToAsync(stream, timeout.Token); await stream.FlushAsync(timeout.Token); }
                    }
                    else throw new InvalidOperationException("Nieobsługiwane polecenie.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { try { await RemoteWire.WriteAsync(stream, new { ok = false, error = ex.Message }, timeout.Token); } catch (IOException) { } }
            }
            catch (AuthenticationException ex) { if (Interlocked.Increment(ref _tlsFailures) <= 4) DiagnosticLog.Add("Pilot TLS: " + ex.Message + " " + ex.InnerException?.Message); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or JsonException or ObjectDisposedException) { }
            finally { _slots.Release(); }
        }
    }
    public void Dispose() { _stop.Cancel(); _tcp.Stop(); _udp.Dispose(); }
}
