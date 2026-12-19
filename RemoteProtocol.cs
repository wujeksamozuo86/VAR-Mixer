using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PulseRoute;

public sealed record RemoteChannel(string Id, string Name, string Kind, float Gain, bool Muted, string[] Routes, bool Available);
public sealed record RemoteBus(string Id, string Name, float Gain, float Left, float Right);
public sealed record RemoteRecorder(bool Recording, string[] Buses, string Status);
public sealed record MixerRemoteState(string Version, RemoteChannel[] Channels, RemoteBus[] Buses, RemoteRecorder Recorder);
public sealed class RemoteCommand
{
    public string Type { get; set; } = "";
    public string Id { get; set; } = "";
    public string Bus { get; set; } = "";
    public float Gain { get; set; }
    public bool Enabled { get; set; }
    public string[] Buses { get; set; } = [];
}
public sealed class RemoteRequest
{
    public string Action { get; set; } = "";
    public string Token { get; set; } = "";
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int ListenPort { get; set; }
    public RemoteCommand? Command { get; set; }
}
public static class RemoteWire
{
    public const int DiscoveryPort = 39410, ControlPort = 39411;
    public const string DiscoveryProtocol = "VAR-DISCOVER-1";
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken cancel, int maximum = 65536)
    {
        var header = new byte[4]; await stream.ReadExactlyAsync(header, cancel);
        var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > maximum) throw new InvalidDataException("Nieprawidłowy rozmiar wiadomości.");
        var bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, cancel);
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("Pusta wiadomość.");
    }
    public static async Task WriteAsync(Stream stream, object value, CancellationToken cancel)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        var header = new byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, bytes.Length);
        await stream.WriteAsync(header, cancel); await stream.WriteAsync(bytes, cancel); await stream.FlushAsync(cancel);
    }
    public static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    public static bool LocalPeer(IPAddress peer)
    {
        if (IPAddress.IsLoopback(peer)) return true;
        var incoming = peer.GetAddressBytes(); if (incoming.Length != 4) return false;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up) continue;
            foreach (var address in adapter.GetIPProperties().UnicastAddresses)
            {
                var local = address.Address.GetAddressBytes(); if (local.Length != 4) continue;
                var mask = address.IPv4Mask?.GetAddressBytes();
                if (mask?.Length != 4 || mask.All(b => b == 0)) continue;
                bool same = true; for (int i = 0; i < 4; i++) same &= (local[i] & mask[i]) == (incoming[i] & mask[i]);
                if (same) return true;
            }
        }
        return false;
    }
}
