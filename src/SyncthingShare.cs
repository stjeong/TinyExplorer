using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace TinyExplorer;

// Adds a folder to the running Syncthing through its REST API, with the address and API key from its config.xml.
internal static class SyncthingShare
{
    internal sealed record Device(string Id, string Name);

    // What a new folder is made from: this device, the others it knows, its default folder settings, and the
    // folders it has already, so the same folder is not added twice.
    internal sealed record Setup(Uri Address, string ApiKey, string MyId, IReadOnlyList<Device> Devices,
        JsonObject DefaultFolder, IReadOnlyList<(string Label, string Path)> Folders)
    {
        internal string? FindFolder(string path)
        {
            string wanted = Normalize(path);
            foreach (var (label, existing) in Folders)
            {
                if (string.Equals(Normalize(existing), wanted, StringComparison.OrdinalIgnoreCase))
                    return label;
            }
            return null;
        }
    }

    internal static bool IsRunning => SyncthingFolders.IsRunning();

    internal static async Task<Setup> LoadAsync()
    {
        var (address, apiKey) = ReadGui();
        using HttpClient client = CreateClient(address, apiKey);
        JsonObject status = await GetAsync<JsonObject>(client, "rest/system/status");
        string myId = status["myID"]?.GetValue<string>() ?? throw new IOException("Syncthing이 이 기기의 ID를 알려 주지 않았습니다.");
        var devices = new List<Device>();
        foreach (JsonNode? device in await GetAsync<JsonArray>(client, "rest/config/devices"))
        {
            if (device?["deviceID"]?.GetValue<string>() is { } id && id != myId)
                devices.Add(new Device(id, device["name"]?.GetValue<string>() is { Length: > 0 } name ? name : id[..7]));
        }
        var folders = new List<(string, string)>();
        foreach (JsonNode? folder in await GetAsync<JsonArray>(client, "rest/config/folders"))
        {
            string label = folder?["label"]?.GetValue<string>() is { Length: > 0 } l ? l : folder?["id"]?.GetValue<string>() ?? "";
            if (folder?["path"]?.GetValue<string>() is { Length: > 0 } path)
                folders.Add((label, path));
        }
        JsonObject defaults = await GetAsync<JsonObject>(client, "rest/config/defaults/folder");
        return new Setup(address, apiKey, myId, devices, defaults, folders);
    }

    internal static async Task AddFolderAsync(Setup setup, string path, string label, IEnumerable<string> deviceIds)
    {
        JsonObject folder = setup.DefaultFolder.DeepClone().AsObject();
        folder["id"] = NewFolderId();
        folder["label"] = label;
        folder["path"] = Path.TrimEndingDirectorySeparator(path) is { Length: 2 } drive ? drive + @"\" : Path.TrimEndingDirectorySeparator(path);
        var devices = new JsonArray();
        foreach (string id in deviceIds.Prepend(setup.MyId).Distinct())
            devices.Add(new JsonObject { ["deviceID"] = id, ["introducedBy"] = "", ["encryptionPassword"] = "" });
        folder["devices"] = devices;

        using HttpClient client = CreateClient(setup.Address, setup.ApiKey);
        using HttpResponseMessage response = await client.PostAsJsonAsync("rest/config/folders", folder);
        if (!response.IsSuccessStatusCode)
        {
            string detail = (await response.Content.ReadAsStringAsync()).Trim();
            throw new IOException($"Syncthing이 폴더를 등록하지 않았습니다. ({(int)response.StatusCode}) {detail}");
        }
    }

    private static string Normalize(string path)
    {
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
            path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    // Syncthing's own form of folder ID: two groups of five lowercase letters and digits.
    private static string NewFolderId()
    {
        const string characters = "abcdefghijklmnopqrstuvwxyz0123456789";
        string part() => RandomNumberGenerator.GetString(characters, 5);
        return $"{part()}-{part()}";
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string path) where T : JsonNode
    {
        using HttpResponseMessage response = await client.GetAsync(path);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"Syncthing에 연결할 수 없습니다. ({(int)response.StatusCode} {response.ReasonPhrase})");
        return await response.Content.ReadFromJsonAsync<JsonNode>() as T
            ?? throw new IOException("Syncthing의 응답을 읽을 수 없습니다.");
    }

    private static HttpClient CreateClient(Uri address, string apiKey)
    {
        // The GUI's certificate is self-signed; only this computer's own Syncthing is reached.
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => address.IsLoopback
        };
        var client = new HttpClient(handler) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.Add("X-API-Key", apiKey);
        return client;
    }

    private static (Uri Address, string ApiKey) ReadGui()
    {
        string config = Path.Combine(SyncthingFolders.ConfigurationFolder(), "config.xml");
        XElement? gui;
        using (var file = new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            gui = XDocument.Load(file).Root?.Element("gui");
        string apiKey = gui?.Element("apikey")?.Value is { Length: > 0 } key
            ? key : throw new IOException("Syncthing 설정에 API 키가 없습니다.");
        string address = gui.Element("address")?.Value.Trim() ?? "127.0.0.1:8384";
        if (address.StartsWith("unix", StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Syncthing GUI 주소({address})에는 연결할 수 없습니다.");
        if (address.Contains("://", StringComparison.Ordinal))
            address = address[(address.IndexOf("://", StringComparison.Ordinal) + 3)..];
        int colon = address.LastIndexOf(':');
        string host = colon >= 0 ? address[..colon] : address;
        string port = colon >= 0 ? address[(colon + 1)..] : "8384";
        // Listening on every address, or on a name, is reached here through this computer's loopback address.
        if (host is "" or "0.0.0.0" or "[::]" or "localhost" || !host.StartsWith('[') && !host.Any(char.IsDigit))
            host = "127.0.0.1";
        bool tls = string.Equals(gui.Attribute("tls")?.Value, "true", StringComparison.OrdinalIgnoreCase);
        return (new Uri($"{(tls ? "https" : "http")}://{host}:{port}/"), apiKey);
    }
}
