using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PulseRoute;

public sealed class ReleaseArtifact
{
    public string Version { get; set; } = "";
    public int VersionCode { get; set; }
    public string File { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    public string PackageId { get; set; } = "";
}
public sealed class ReleaseManifest
{
    public int Schema { get; set; } = 1;
    public ReleaseArtifact Windows { get; set; } = new();
    public ReleaseArtifact Android { get; set; } = new();
}
public static class ReleaseCatalog
{
    public static ReleaseManifest Load(string file)
    {
        if (new FileInfo(file).Length > 65536) throw new InvalidDataException("Zbyt duży opis aktualizacji.");
        var manifest = JsonSerializer.Deserialize<ReleaseManifest>(System.IO.File.ReadAllText(file), RemoteWire.Json) ?? throw new InvalidDataException("Pusty opis aktualizacji.");
        if (manifest.Schema != 1) throw new InvalidDataException("Nieobsługiwana wersja opisu aktualizacji.");
        return manifest;
    }
    public static string ResolveLocal(string folder, ReleaseArtifact artifact)
    {
        if (string.IsNullOrWhiteSpace(artifact.File) || Path.GetFileName(artifact.File) != artifact.File || artifact.File.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Niepoprawna nazwa pakietu.");
        return Path.Combine(folder, artifact.File);
    }
    public static void Verify(string file, ReleaseArtifact artifact)
    {
        var info = new FileInfo(file);
        if (artifact.Size <= 0 || artifact.Size > 512L * 1024 * 1024 || info.Length != artifact.Size || artifact.Sha256.Length != 64)
            throw new InvalidDataException("Nieprawidłowy rozmiar aktualizacji.");
        using var input = System.IO.File.OpenRead(file);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(input), Convert.FromHexString(artifact.Sha256)))
            throw new InvalidDataException("Suma kontrolna aktualizacji jest niezgodna.");
    }
    public static (ReleaseArtifact Artifact, string File)? BundledAndroid(string folder)
    {
        var manifest = Path.Combine(folder, "release.json"); if (!System.IO.File.Exists(manifest)) return null;
        var artifact = Load(manifest).Android; var file = ResolveLocal(folder, artifact); Verify(file, artifact);
        return (artifact, file);
    }
    public static async Task<string> DownloadFeedAsync(Uri feed, string destination, CancellationToken cancel, Version? current = null)
    {
        if (feed.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("Adres aktualizacji musi zaczynać się od https://.");
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(5) };
        using var meta = await http.GetAsync(feed, HttpCompletionOption.ResponseHeadersRead, cancel); meta.EnsureSuccessStatusCode();
        using var metadataBytes = new MemoryStream();
        await using (var metadataStream = await meta.Content.ReadAsStreamAsync(cancel))
        {
            var buffer = new byte[4096]; int read;
            while ((read = await metadataStream.ReadAsync(buffer, cancel)) > 0) { if (metadataBytes.Length + read > 65536) throw new InvalidDataException("Zbyt duży opis aktualizacji."); metadataBytes.Write(buffer, 0, read); }
        }
        var bytes = metadataBytes.ToArray();
        Directory.CreateDirectory(destination); var manifestFile = Path.Combine(destination, "release.json");
        await System.IO.File.WriteAllBytesAsync(manifestFile, bytes, cancel);
        var artifact = Load(manifestFile).Windows; var local = ResolveLocal(destination, artifact);
        if (!Version.TryParse(artifact.Version, out var incoming)) throw new InvalidDataException("Nieprawidłowa wersja aktualizacji.");
        if (current is not null && incoming <= current) return manifestFile;
        var url = new Uri(feed, artifact.File); if (url.Scheme != Uri.UriSchemeHttps || url.Host != feed.Host) throw new InvalidDataException("Nieprawidłowy adres pakietu.");
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel); response.EnsureSuccessStatusCode();
        if (artifact.Size <= 0 || artifact.Size > 512L * 1024 * 1024) throw new InvalidDataException("Nieprawidłowy rozmiar pakietu.");
        await using (var output = new FileStream(local + ".partial", FileMode.Create, FileAccess.Write))
        await using (var input = await response.Content.ReadAsStreamAsync(cancel))
        {
            var buffer = new byte[65536]; long total = 0; int n;
            while ((n = await input.ReadAsync(buffer, cancel)) > 0) { total += n; if (total > artifact.Size) throw new InvalidDataException("Pakiet przekroczył deklarowany rozmiar."); await output.WriteAsync(buffer.AsMemory(0, n), cancel); }
        }
        Verify(local + ".partial", artifact); System.IO.File.Move(local + ".partial", local, true); return manifestFile;
    }
}
