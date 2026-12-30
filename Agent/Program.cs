using System.Diagnostics;
using System.Reflection;
using AssetHub;
using AssetHubAgent;

// =====================================================================
//  AssetHubAgent.exe  -  asks JTKMS "Anything for me?"
//
//  Started by Task Scheduler (AssetHub\Agent) every hour as SYSTEM.
//  One run = one check-in, then it closes. Nothing stays in memory.
//
//  AssetHubAgent.exe        -> waits 0-60 seconds, then checks in
//  AssetHubAgent.exe /now   -> checks in immediately (for testing)
//
//  Log: C:\Program Files\AssetHub\AgentData\agent.log  (open as Administrator)
// =====================================================================

string dataDir = Path.Combine(AppContext.BaseDirectory, "AgentData");
var log = new AgentLog(dataDir);
string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
var before = AgentStatus.Load(AppContext.BaseDirectory);

// Saved for the "Agent Status" page in AssetHub
void SaveStatus(string code, string detail)
{
    var now = DateTime.Now;
    try
    {
        new AgentStatus
        {
            Code = code, Detail = detail, AgentVersion = version, CheckedAt = now,
            LastOkAt = code == AgentStatus.Ok ? now : before?.LastOkAt
        }.Save(AppContext.BaseDirectory);
    }
    catch (Exception ex) { log.Write("ERROR saving status: " + ex.Message); }
}

try
{
    // So all laptops do not contact JTKMS in the same second
    if (!args.Contains("/now", StringComparer.OrdinalIgnoreCase))
        await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(0, 61)));

    string assetHubExe = Path.Combine(AppContext.BaseDirectory, "AssetHub.exe");
    string assetHubVersion = File.Exists(assetHubExe)
        ? (FileVersionInfo.GetVersionInfo(assetHubExe).ProductVersion ?? "").Split('+')[0]
        : "";

    var info = new DeviceIdentity(
        BiosSerial.Read(),
        Environment.MachineName,
        version,
        assetHubVersion);

    // Redirects are refused: a login page or an http:// address must never look like a good answer
    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    var agent = new AgentClient(http, ApiConfig.AgentServers, new KeyStore(dataDir), log);
    bool ok = await agent.RunOnce(info, before);
    SaveStatus(agent.Code, agent.Detail);
    return ok ? 0 : 1;
}
catch (Exception ex)
{
    log.Write("ERROR " + ex.Message);
    SaveStatus(AgentStatus.AgentError, ex.Message);
    return 1;
}
