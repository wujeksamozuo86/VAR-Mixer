using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace PulseRoute;

public sealed class PairedPhone
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public string Address { get; set; } = "";
    public int ListenPort { get; set; } = 49000;
    public DateTime LastSeen { get; set; }
    public override string ToString() => Name + (Address.Length > 0 ? " · " + Address : "");
}
public sealed class RemotePreferences
{
    public string ServerId { get; set; } = Guid.NewGuid().ToString("N");
    public bool Enabled { get; set; } = true;
    public string UpdateFeed { get; set; } = "";
    public List<PairedPhone> Phones { get; set; } = [];
}
public sealed class RemoteIdentity : IDisposable
{
    private readonly object _gate = new();
    private readonly string _file;
    private string _pin = "";
    private DateTime _expires;
    private int _attempts;
    private readonly Func<DateTime> _clock;
    public RemotePreferences Preferences { get; }
    public X509Certificate2 Certificate { get; }
    public string Fingerprint { get; }
    public RemoteIdentity(string folder, Func<DateTime>? clock = null)
    {
        _clock = clock ?? (() => DateTime.UtcNow);
        Directory.CreateDirectory(folder); _file = Path.Combine(folder, "remote.json");
        Preferences = File.Exists(_file) ? JsonSerializer.Deserialize<RemotePreferences>(File.ReadAllText(_file), RemoteWire.Json) ?? new() : new();
        var certFile = Path.Combine(folder, "remote-certificate.dat");
        if (File.Exists(certFile))
            Certificate = new X509Certificate2(ProtectedData.Unprotect(File.ReadAllBytes(certFile), null, DataProtectionScope.CurrentUser), (string?)null, X509KeyStorageFlags.UserKeySet);
        else
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=VAR Mixer " + Preferences.ServerId, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new System.Security.Cryptography.OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
            using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            var pfx = generated.Export(X509ContentType.Pfx);
            File.WriteAllBytes(certFile, ProtectedData.Protect(pfx, null, DataProtectionScope.CurrentUser));
            Certificate = new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.UserKeySet);
        }
        Fingerprint = RemoteWire.Hash(Certificate.RawData); Save();
    }
    public bool PairingOpen { get { lock (_gate) return _pin.Length > 0 && _clock() < _expires && _attempts < 10; } }
    public string OpenPairing()
    {
        lock (_gate) { _pin = RandomNumberGenerator.GetInt32(100000, 1000000).ToString(); _expires = _clock().AddMinutes(3); _attempts = 0; return _pin + "-" + Fingerprint[..12]; }
    }
    public object Pair(string code, string name, string address = "", int listenPort = 0)
    {
        lock (_gate)
        {
            if (!PairingOpen || ++_attempts > 10) throw new InvalidOperationException("Otwórz parowanie na komputerze.");
            var expected = _pin + "-" + Fingerprint[..12];
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code.Trim().ToUpperInvariant()), Encoding.UTF8.GetBytes(expected))) throw new InvalidOperationException("Niepoprawny lub wygasły kod parowania.");
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var phone = new PairedPhone { Id = Guid.NewGuid().ToString("N"), Name = string.IsNullOrWhiteSpace(name) ? "Telefon" : name[..Math.Min(64, name.Length)], TokenHash = RemoteWire.Hash(Encoding.UTF8.GetBytes(token)), Address = address, ListenPort = listenPort is >= 1024 and <= 65535 ? listenPort : 49000, LastSeen = _clock() };
            Preferences.Phones.Add(phone); _pin = ""; Save();
            return new { ok = true, token, clientId = phone.Id, serverId = Preferences.ServerId, fingerprint = Fingerprint };
        }
    }
    public bool Authorized(string token, string? address = null, int listenPort = 0)
    {
        if (token.Length != 64) return false; var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        lock (_gate)
        {
            var phone = Preferences.Phones.FirstOrDefault(p => CryptographicOperations.FixedTimeEquals(Convert.FromHexString(p.TokenHash), hash));
            if (phone is null) return false;
            if (address is not null)
            {
                bool changed = phone.Address != address || (listenPort is >= 1024 and <= 65535 && phone.ListenPort != listenPort);
                phone.Address = address; phone.LastSeen = _clock(); if (listenPort is >= 1024 and <= 65535) phone.ListenPort = listenPort;
                if (changed) Save();
            }
            return true;
        }
    }
    public PairedPhone[] Phones { get { lock (_gate) return Preferences.Phones.ToArray(); } }
    public void Revoke(string id) { lock (_gate) { Preferences.Phones.RemoveAll(p => p.Id == id); Save(); } }
    public void Save() { lock (_gate) { File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(Preferences, RemoteWire.Json)); File.Move(_file + ".tmp", _file, true); } }
    public void Dispose() => Certificate.Dispose();
}
