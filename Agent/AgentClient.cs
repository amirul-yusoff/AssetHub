using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AssetHub;

namespace AssetHubAgent;

public record DeviceIdentity(string BiosNumber, string DeviceName, string AgentVersion, string AssetHubVersion);

public class AgentCommand
{
    [JsonPropertyName("id")]     public long   Id { get; set; }
    [JsonPropertyName("action")] public string Action { get; set; } = "";
}

public class CheckInReply
{
    [JsonPropertyName("success")] public bool          Success { get; set; }
    [JsonPropertyName("message")] public string?       Message { get; set; }
    [JsonPropertyName("code")]    public string?       Code { get; set; }
    [JsonPropertyName("command")] public AgentCommand? Command { get; set; }
}

/// <summary>One run: check in -> do the command, if any -> report the result.</summary>
public class AgentClient
{
    private readonly HttpClient http;
    private readonly string[] servers;
    private readonly KeyStore keys;
    private readonly AgentLog log;

    // What happened in this run (see AgentStatus.cs)
    public string Code { get; private set; } = AgentStatus.Connection;
    public string Detail { get; private set; } = "";

    public AgentClient(HttpClient http, string[] servers, KeyStore keys, AgentLog log)
    {
        this.http = http; this.servers = servers; this.keys = keys; this.log = log;
    }

    // Two addresses can fail for different reasons: keep the most useful one
    private void Failed(string code, string detail)
    {
        static int Rank(string c) => c == AgentStatus.JtkmsError ? 2 : c == AgentStatus.Certificate ? 1 : 0;
        if (Detail == "" || Rank(code) > Rank(Code)) { Code = code; Detail = detail; }
    }

    private static string NetworkCode(Exception ex) =>
        ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
            ? AgentStatus.Certificate : AgentStatus.Connection;

    private static string NetworkText(Exception ex) =>
        ex is TaskCanceledException ? "No answer within the time limit" : ex.InnerException?.Message ?? ex.Message;

    // before = status of the previous run. JTKMS cannot see a laptop that has no connection,
    // so an earlier problem is reported at the first check-in that works again.
    public async Task<bool> RunOnce(DeviceIdentity me, AgentStatus? before = null)
    {
        // Same rule as update_laptop_inventory.bat
        if (string.IsNullOrWhiteSpace(me.BiosNumber) ||
            Regex.IsMatch(me.BiosNumber, @"O\.E\.M|Default string|System Serial|^0+$|^None$"))
        {
            log.Write($"ERROR BIOS serial number not valid ('{me.BiosNumber}')");
            Code = AgentStatus.BadSerial; Detail = $"Serial: '{me.BiosNumber}'";
            return false;
        }

        string key = keys.GetOrCreate(me.BiosNumber);
        var body = new
        {
            bios_number = me.BiosNumber,
            device_name = me.DeviceName,
            agent_version = me.AgentVersion,
            assethub_version = me.AssetHubVersion,
            last_problem = before == null || before.Code is AgentStatus.Ok or AgentStatus.WrongKey or AgentStatus.NotInInventory ? null : new
            {
                code = before.Code,
                message = before.Detail.Length > 400 ? before.Detail[..400] : before.Detail,
                at = before.CheckedAt.ToString("yyyy-MM-dd HH:mm:ss")
            }
        };

        foreach (string server in servers)
        {
            CheckInReply? reply;
            try
            {
                using var resp = await Post(server + ApiConfig.PathAgentCheckIn, key, body);
                string text = await resp.Content.ReadAsStringAsync();
                try { reply = JsonSerializer.Deserialize<CheckInReply>(text); } catch (JsonException) { reply = null; }

                if (reply == null)
                {
                    log.Write($"FAILED {server} HTTP {(int)resp.StatusCode}, not a JTKMS agent answer");
                    Failed(AgentStatus.JtkmsError, $"{server} answered HTTP {(int)resp.StatusCode}");
                    continue;                                // wrong page -> try the next address
                }
                if (!resp.IsSuccessStatusCode || !reply.Success)
                {
                    log.Write($"REFUSED {server} HTTP {(int)resp.StatusCode}: {reply.Message}");
                    Code = reply.Code is AgentStatus.WrongKey or AgentStatus.NotInInventory ? reply.Code : AgentStatus.JtkmsError;
                    Detail = $"HTTP {(int)resp.StatusCode}: {reply.Message}";
                    return false;                            // JTKMS answered -> the other address says the same
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                log.Write($"FAILED {server} {NetworkText(ex)}");
                Failed(NetworkCode(ex), $"{server}: {NetworkText(ex)}");
                continue;
            }

            Code = AgentStatus.Ok; Detail = "Checked in at " + server;

            if (reply.Command == null)
            {
                log.Write($"OK {server} nothing to do");
                return true;
            }

            var (status, message) = Execute(reply.Command, me);
            log.Write($"COMMAND #{reply.Command.Id} {reply.Command.Action} -> {status}: {message}");
            try
            {
                using var done = await Post(server + ApiConfig.PathAgentResult, key, new
                {
                    bios_number = me.BiosNumber,
                    command_id = reply.Command.Id,
                    status,
                    message
                });
                if (done.IsSuccessStatusCode) return true;
                log.Write($"FAILED sending result, HTTP {(int)done.StatusCode}");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                log.Write($"FAILED sending result, {NetworkText(ex)}");
            }
            return false;                                    // JTKMS gives the command again later
        }
        return false;
    }

    // ONLY the actions listed here can ever run. JTKMS sends a name, never a command line.
    private static (string Status, string Message) Execute(AgentCommand c, DeviceIdentity me) => c.Action switch
    {
        "test" => ("Success", $"Hello from {me.DeviceName}, agent {me.AgentVersion}"),
        // Next phase: "update" => download, check signature, install silently
        _ => ("Failed", "This agent version does not know this action")
    };

    private Task<HttpResponseMessage> Post(string url, string key, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) 
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Add("X-Agent-Key", key);
        return http.SendAsync(req);
    }
}
