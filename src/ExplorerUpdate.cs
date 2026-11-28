using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TinyExplorer;

internal sealed record ExplorerUpdate(Version Version, Uri DownloadUrl, long Size, string Digest)
{
    private const string Repository = "stjeong/TinyExplorer";
    private const int AppModelErrorNoPackage = 15700;
    private const long MaximumPackageSize = 512L * 1024 * 1024;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    static ExplorerUpdate() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("TinyExplorer");

    internal static bool IsPackaged
    {
        get
        {
            uint length = 0;
            return GetCurrentPackageFullName(ref length, IntPtr.Zero) != AppModelErrorNoPackage;
        }
    }

    internal static async Task<ExplorerUpdate?> FindLatestAsync(Version installedVersion, bool packaged)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("GitHub에 게시된 릴리스가 없습니다.");
        response.EnsureSuccessStatusCode();
        using var release = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        var root = release.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != $"v{version}")
            throw new InvalidDataException("GitHub 릴리스의 버전 형식이 올바르지 않습니다.");
        if (version <= installedVersion)
            return null;

        string name = $"TinyExplorer-{version}-win-x64.{(packaged ? "msix" : "zip")}";
        var url = new Uri($"https://github.com/{Repository}/releases/download/{tag}/{name}");
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name ||
                asset.GetProperty("browser_download_url").GetString() != url.AbsoluteUri)
                continue;

            long size = asset.GetProperty("size").GetInt64();
            string? digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : null;
            if (size <= 0 || size > MaximumPackageSize || digest is null || !digest.StartsWith("sha256:") ||
                digest.Length != 71 || !digest.AsSpan(7).ToString().All(Uri.IsHexDigit))
                throw new InvalidDataException("업데이트 파일의 크기 또는 SHA-256 정보를 확인할 수 없습니다.");

            return new ExplorerUpdate(version, url, size, digest[7..]);
        }
        throw new InvalidDataException($"GitHub 릴리스에서 {name} 파일을 찾을 수 없습니다.");
    }

    internal async Task<string> DownloadAsync(string directory)
    {
        string path = Path.Combine(directory, Path.GetFileName(DownloadUrl.AbsolutePath));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var response = await Http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
        await using var target = File.Create(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, timeout.Token)) > 0)
        {
            total += read;
            if (total > Size)
                throw new InvalidDataException("업데이트 파일의 실제 크기가 릴리스 정보와 다릅니다.");
            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
        }
        if (total != Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("업데이트 파일의 크기 또는 SHA-256 검증에 실패했습니다.");
        return path;
    }

    internal static void StartZipInstall(string directory, string archive)
    {
        string destination = Path.GetDirectoryName(Application.ExecutablePath)!;
        string staged = Path.Combine(directory, "payload");
        ZipFile.ExtractToDirectory(archive, staged);
        if (!File.Exists(Path.Combine(staged, "TinyExplorer.exe")) ||
            !File.Exists(Path.Combine(staged, "TinyExplorer.dll")))
            throw new InvalidDataException("ZIP에 TinyExplorer 실행 파일이 없습니다.");

        using var resource = typeof(ExplorerUpdate).Assembly.GetManifestResourceStream("TinyExplorer.InstallUpdate.ps1")!;
        using var reader = new StreamReader(resource);
        using var process = StartPowerShell(reader.ReadToEnd(), new
        {
            ParentPid = Environment.ProcessId,
            Directory = directory,
            Destination = destination,
            Executable = Application.ExecutablePath
        }, elevate: false);
    }

    internal async Task InstallMsixAsync(string path)
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            try {
                if ((Get-FileHash -LiteralPath $config.Path -Algorithm SHA256).Hash -ne $config.Digest) {
                    throw 'The MSIX file failed SHA-256 verification.'
                }
                Add-AppxPackage -Path $config.Path -AllowUnsigned -DeferRegistrationWhenPackagesAreInUse
            } catch {
                Add-Type -AssemblyName System.Windows.Forms
                [void][Windows.Forms.MessageBox]::Show($_.Exception.Message, 'TinyExplorer')
                exit 1
            }
            """;
        using var process = StartPowerShell(script, new { Path = path, Digest }, elevate: true);
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException("Windows에서 MSIX 업데이트를 설치하지 못했습니다.");
    }

    private static Process StartPowerShell(string script, object config, bool elevate)
    {
        string data = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(config));
        string command = $"$config = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{data}')) | ConvertFrom-Json\n{script}";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        return Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}",
            WorkingDirectory = Path.GetTempPath(),
            UseShellExecute = elevate,
            Verb = elevate ? "runas" : "",
            CreateNoWindow = !elevate
        }) ?? throw new InvalidOperationException("업데이트 설치 프로그램을 시작할 수 없습니다.");
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}
