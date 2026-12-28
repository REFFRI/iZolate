using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

static partial class Updater
{
    internal const long MaxArchive = 300L * 1024 * 1024;
    internal const long MaxExpanded = 800L * 1024 * 1024;
    const int ManifestLimit = 256 * 1024;
    internal static string PublicKey()
    {
        using var stream = typeof(Updater).Assembly.GetManifestResourceStream("ReleaseKey.txt")
            ?? throw new InvalidDataException("Нет ключа обновлений.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }

    // Only the signed bytes supply release metadata. Legacy fields serve older clients.
    internal static UpdateManifest ReadManifest(string json, string key, bool allowOlder = false)
    {
        if (json.Length > ManifestLimit) throw new InvalidDataException("Слишком большой манифест.");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("signed", out var body) || !root.TryGetProperty("signature", out var sig))
        {
            // The currently deployed 2.3.7 feed has no signature. Never offer an unsigned download.
            if (allowOlder && root.TryGetProperty("version", out var ver) &&
                Version.TryParse(ver.GetString(), out var old) && old < Version.Parse(CurrentVersion))
                return new UpdateManifest { Version = old.ToString() };
            throw new InvalidDataException("У обновления нет подписи издателя.");
        }
        byte[] bytes = body.GetBytesFromBase64();
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
        if (!verifier.VerifyData(bytes, sig.GetBytesFromBase64(), HashAlgorithmName.SHA256))
            throw new InvalidDataException("Подпись обновления не прошла проверку.");
        var m = JsonSerializer.Deserialize<UpdateManifest>(bytes) ?? throw new InvalidDataException();
        if (!Version.TryParse(m.Version, out var version) || version.Build < 0 ||
            version.Revision >= 0 || version.ToString() != m.Version ||
            m.FullSize is <= 0 or > MaxArchive || m.FullSha256 is not {Length:64} ||
            !m.FullSha256.All(Uri.IsHexDigit) || !ManifestUrls.Any(url =>
                new Uri(new Uri(url), $"iZolate-win-x64-{m.Version}.zip").AbsoluteUri == m.FullUrl))
            throw new InvalidDataException("Неверная версия, размер или адрес пакета.");
        m.Envelope = json;
        return m;
    }

    static HttpClient Client(TimeSpan timeout) => new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = timeout, MaxResponseContentBufferSize = ManifestLimit
    };

    public static async Task<UpdateManifest> FetchManifestAsync(CancellationToken ct)
    {
        Exception? error = null;
        UpdateManifest? legacy = null;
        using var client = Client(TimeSpan.FromSeconds(8));
        client.DefaultRequestHeaders.UserAgent.ParseAdd("iZolate/" + CurrentVersion);
        foreach (var url in ManifestUrls)
        {
            try
            {
                string json = await client.GetStringAsync(url + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds(),ct);
                var result = ReadManifest(json,PublicKey(),true);
                if (result.Envelope != null) return result;
                legacy = result;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                if (error == null || ex is InvalidDataException) error = ex;
            }
        }
        if (legacy != null && (error == null || error is HttpRequestException or TaskCanceledException)) return legacy;
        throw error ?? new IOException("Сервер обновлений недоступен.");
    }

    public static string ComputeSha256Hex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    public static void ExtractVerifiedZip(string zipPath, string expectedSha256, string stageDir)
    {
        using var stream = File.OpenRead(zipPath);
        if (stream.Length > MaxArchive || !string.Equals(Convert.ToHexString(SHA256.HashData(stream)),
            expectedSha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма пакета не совпала.");
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        if (archive.Entries.Count is 0 or > 4096 || Directory.Exists(stageDir))
            throw new InvalidDataException("Неверный пакет или занята временная папка.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = MaxExpanded;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            if ((name != "iZolate.exe" && !name.StartsWith("App/",StringComparison.Ordinal)) ||
                name.Contains('\\') || name.Contains(':') || !paths.Add(name) ||
                name.Split('/').Any(s=>string.IsNullOrWhiteSpace(s) || s.EndsWith('.') || s.EndsWith(' ')) ||
                entry.Length > remaining || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Недопустимый путь или размер файла в пакете.");
            remaining -= entry.Length;
        }
        if (!paths.Contains("iZolate.exe")) throw new InvalidDataException("Отсутствует программа запуска.");
        Directory.CreateDirectory(stageDir);
        foreach (var entry in archive.Entries)
        {
            string file = Path.Combine(stageDir,entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            entry.ExtractToFile(file,false);
        }
    }

    public static async Task<string> DownloadAsync(UpdateManifest manifest, Action<string> progress, CancellationToken ct)
    {
        var m = ReadManifest(manifest.Envelope ?? "",PublicKey());
        if (!IsNewer(m.Version)) throw new InvalidDataException("Уже установлена актуальная версия.");
        var root = UpdateSwap.InstallRoot();
        if (new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace < m.FullSize + 2 * MaxExpanded)
            throw new IOException("Для обновления и отката освободите 2 ГБ на диске.");
        var dir = Path.Combine(root,UpdateSwap.Prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var zip = Path.Combine(dir,"package.zip");
            await File.WriteAllTextAsync(Path.Combine(dir,"manifest.json"),m.Envelope!,ct);
            using var client = Client(TimeSpan.FromMinutes(5));
            using var response = await client.GetAsync(m.FullUrl,HttpCompletionOption.ResponseHeadersRead,ct);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long size && size != m.FullSize)
                throw new InvalidDataException("Размер обновления не совпал.");
            await using(var input = await response.Content.ReadAsStreamAsync(ct))
            await using(var output = new FileStream(zip,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                var buffer = new byte[65536];
                long total=0, shown=-1;
                int n;
                while ((n=await input.ReadAsync(buffer,ct))>0)
                {
                    if ((total+=n)>m.FullSize) throw new InvalidDataException("Превышен размер пакета.");
                    await output.WriteAsync(buffer.AsMemory(0,n),ct);
                    long pct=total*100/m.FullSize;
                    if(pct!=shown){progress($"Загрузка обновления · {pct}%");shown=pct;}
                }
                if(total!=m.FullSize) throw new InvalidDataException("Загрузка прервана.");
            }
            progress("Проверяю подпись и файлы…");
            ExtractVerifiedZip(zip,m.FullSha256,Path.Combine(dir,"runner"));
            UpdateSwap.Validate(Path.Combine(dir,"runner"),m.Version);
            ct.ThrowIfCancellationRequested();
            return dir;
        }
        catch { UpdateSwap.Discard(dir); throw; }
    }
}
