namespace AssetHub
{
    // =====================================================================
    //  ApiConfig.cs  -  ALL JTKMS server addresses used by AssetHub
    //
    //  IsProduction = false  ->  LOCAL (dev) server only   (testing on your PC)
    //  IsProduction = true   ->  office server first, then external
    //                            (office first when the office host answers ping)
    //
    //  Before building the installer for users: set IsProduction = true
    // =====================================================================
    public static class ApiConfig
    {
        // ---------------- MODE ----------------
        public static readonly bool IsProduction = true;

        // ---------------- AUTO SCAN ----------------
        // Scheduled task starts "AssetHub.exe /auto" 5 min after network connects / user logs in.
        // AssetHub only scans if the last successful send is this many days old.
        // 1 = once a day, 3 = every 3 days, 4 = every 4 days
        public static readonly int AutoScanEveryDays = 3;

        // ---------------- SERVERS ----------------
        public const string ApiPingHost = "jtkms.ds.jatitinggi.com";            // used to decide office-first or external-first
        public const string ApiInternal = "http://jtkms.ds.jatitinggi.com";     // office network
        public const string ApiExternal = "http://jtkms-app.ddns.net:10089";    // outside office / site laptops
        public const string ApiLocal    = "http://jtkms";                       // DEV server (C:\dev\JTKMS)

        // AssetHubAgent.exe uses https ONLY, because it runs as SYSTEM
        public const string AgentInternal = "https://jtkms.ds.jatitinggi.com";     // office network
        public const string AgentExternal = "https://jtkms-app.ddns.net:10079";    // outside office / site laptops
        public static string[] AgentServers => IsProduction ? new[] { AgentInternal, AgentExternal } : new[] { ApiLocal };

        // ---------------- ENDPOINTS ----------------
        public const string PathStore        = "/api/asset-from-script/store";            // POST scan result
        public const string PathCheckVersion = "/asset-hub-api-assethub/check-version";  // GET ?version=x.x.x

        public const string PathAgentCheckIn = "/asset-hub-agent/check-in";              // POST "Anything for me?"
        public const string PathAgentResult  = "/asset-hub-agent/result";                // POST result of a command

        // ---------------- HELPERS ----------------
        public static string ModeName => IsProduction ? "PRODUCTION" : "LOCAL";

        /// <summary>Servers to try, in order.</summary>
        public static string[] Servers(bool officeFirst)
        {
            if (!IsProduction) return new[] { ApiLocal };
            return officeFirst ? new[] { ApiInternal, ApiExternal }
                               : new[] { ApiExternal, ApiInternal };
        }

        public static string[] StoreUrls(bool officeFirst)        => Servers(officeFirst).Select(s => s + PathStore).ToArray();
        public static string[] CheckVersionUrls(bool officeFirst) => Servers(officeFirst).Select(s => s + PathCheckVersion).ToArray();
    }
}
