using System.Text.Json;

namespace AssetHub
{
    // =====================================================================
    //  AgentStatus.cs  -  what happened at the last agent check-in
    //
    //  AssetHubAgent.exe WRITES it, AssetHub.exe (Agent Status page) READS it.
    //  File: C:\Program Files\AssetHub\agent_status.json  (no key inside)
    // =====================================================================
    public class AgentStatus
    {
        public const string FileName = "agent_status.json";

        // Same codes as AssetHubAgentController in JTKMS
        public const string Ok             = "OK";
        public const string WrongKey       = "WRONG_KEY";
        public const string NotInInventory = "NOT_IN_INVENTORY";
        public const string Connection     = "CONNECTION";
        public const string Certificate    = "CERTIFICATE";
        public const string JtkmsError     = "JTKMS_ERROR";
        public const string BadSerial      = "BAD_SERIAL";
        public const string AgentError     = "AGENT_ERROR";

        public string    Code { get; set; } = "";
        public string    Detail { get; set; } = "";
        public string    AgentVersion { get; set; } = "";
        public DateTime  CheckedAt { get; set; }
        public DateTime? LastOkAt { get; set; }

        public static string Title(string code) => code switch
        {
            Ok             => "Connected",
            WrongKey       => "Wrong laptop key",
            NotInInventory => "Laptop not found in JTKMS",
            Connection     => "Cannot reach JTKMS",
            Certificate    => "JTKMS certificate not trusted",
            JtkmsError     => "Problem in JTKMS",
            BadSerial      => "BIOS serial number not valid",
            _              => "Agent error",
        };

        public static string WhatToDo(string code) => code switch
        {
            Ok             => "Nothing. The agent is working.",
            WrongKey       => "ICT: if this laptop was reformatted, click Reset Key in JTKMS. If not, find out why the key changed first.",
            NotInInventory => "Click Scan Laptop once.",
            Connection     => "Check the internet, VPN, DNS or firewall.",
            Certificate    => "ICT: install the JTKMS certificate on this laptop.",
            JtkmsError     => "ICT: the problem is in JTKMS, not this laptop. Check the Laravel log.",
            BadSerial      => "ICT: the BIOS of this laptop has no real serial number.",
            _              => "ICT: check AgentData\\agent.log.",
        };

        public static AgentStatus? Load(string folder)
        {
            try { return JsonSerializer.Deserialize<AgentStatus>(File.ReadAllText(Path.Combine(folder, FileName))); }
            catch { return null; }   // no file yet, or being written right now
        }

        public void Save(string folder)
        {
            string file = Path.Combine(folder, FileName);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(this));
            File.Move(file + ".tmp", file, true);
        }
    }
}
