using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AIHub
{
    public class ServerConfig
    {
        public string name { get; set; }
        public string type { get; set; }          // "stdio" or "http"
        public string command { get; set; }
        public List<string> args { get; set; }
        public string url { get; set; }
        public Dictionary<string, string> env { get; set; }
        public bool singleWriter { get; set; }    // serialize all calls (one at a time) from every agent
        public bool enabled { get; set; }

        public ServerConfig() { type = "stdio"; args = new List<string>(); env = new Dictionary<string, string>(); enabled = true; }
        public ServerConfig Clone() { return J.To<ServerConfig>(J.Str(this)); }
        public override string ToString() { return (enabled ? "" : "(off) ") + name + "  [" + type + (singleWriter ? ", single writer" : "") + "]"; }
    }

    public class Settings
    {
        public int maxConcurrent { get; set; }
        public int maxDepth { get; set; }
        public int maxAgents { get; set; }
        public int maxMessagesPerPair { get; set; }
        public int claudeCompactAt { get; set; }   // Claude Code compacts its conversation near this many tokens (negative = its own default)
        public int codexCompactAt { get; set; }    // Codex: model_auto_compact_token_limit (negative = its default)
        public int toolOutputChars { get; set; }   // longest command output kept in an agent's context (negative = the CLI default)
        public int port { get; set; }                 // 0 = pick a free port
        public string workDir { get; set; }
        public string claudePath { get; set; }
        public string codexPath { get; set; }
        public string claudePermissionMode { get; set; } // dontAsk | acceptEdits | bypassPermissions | auto
        public string codexSandbox { get; set; }         // read-only | workspace-write | danger-full-access
        public string claudeModel { get; set; }
        public string codexModel { get; set; }
        public string agentChips { get; set; }     // agents above the chat: "working" (default), "all" or "hidden"
        public int seenLog { get; set; }           // newest update log entry already shown (UpdateLog)
        public bool skipUpdateCheck { get; set; }  // true = do not look for a new version on launch
        public int permVersion { get; set; }      // 1 = Claude default moved from acceptEdits to auto
        public int compactVersion { get; set; }   // 1 = compaction default 160k -> 100k; 2 = Claude 130k (100k thrashed: ~67k stays after a compaction)
        public string codexEffort { get; set; }   // model_reasoning_effort for GPT agents ("" = high)
        public string claudeExtraArgs { get; set; }
        public string codexExtraArgs { get; set; }
        public List<ServerConfig> servers { get; set; }
        // phone companion: the relay this AI Hub connects to, whether it reconnects on launch, and the link it got
        // from each relay it ever used ("https://relay" -> "hubId.secret"), so switching relays keeps old links
        public string companionRelay { get; set; }
        public bool companionOn { get; set; }
        public Dictionary<string, string> companionLinks { get; set; }
        public bool messagesOnly { get; set; }       // chat shows only messages (no tool steps, status lines or spawn cards)
        public string notifSeen { get; set; }        // notifications older than this (ISO time) are read
        public List<string> notifRead { get; set; }
        public bool pairLimitTotal { get; set; }     // false (default) = the limit between two agents starts again at each message of the user
        public string usageCache { get; set; }       // last plan usage readings (Usage.cs)  // notifications opened since then ("chatId:itemId")

        public Settings()
        {
            maxConcurrent = 4; maxDepth = 2; maxAgents = 12; maxMessagesPerPair = 30; port = 0; claudeCompactAt = 130000; codexCompactAt = 100000; toolOutputChars = 12000;
            workDir = ""; claudePath = ""; codexPath = "";
            claudePermissionMode = "auto"; codexSandbox = "workspace-write";
            claudeModel = ""; codexModel = ""; claudeExtraArgs = ""; codexExtraArgs = "";
            servers = new List<ServerConfig>();
        }

        public static string OverridePath;   // --settings <file>

        public static string FilePath
        {
            get
            {
                if (!string.IsNullOrEmpty(OverridePath)) return OverridePath;
                // Portable mode: settings.json next to the exe wins if it exists.
                var local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");
                if (File.Exists(local)) return local;
                return Path.Combine(Util.AppDataDir, "settings.json");
            }
        }

        public static Settings Load()
        {
            Settings s = null;
            try { if (File.Exists(FilePath)) s = J.To<Settings>(File.ReadAllText(FilePath)); } catch { }
            if (s == null) s = new Settings();
            if (s.servers == null) s.servers = new List<ServerConfig>();
            s.Fill();
            return s;
        }

        public void Fill()
        {
            if (maxConcurrent < 1) maxConcurrent = 1;
            if (maxDepth < 0) maxDepth = 0;
            if (maxAgents < 1) maxAgents = 1;
            if (maxMessagesPerPair < 1) maxMessagesPerPair = 1;
            // token limits: 0 (not set yet) = the hub default, negative = leave it to the CLI
            if (claudeCompactAt == 0) claudeCompactAt = 130000;
            if (codexCompactAt == 0) codexCompactAt = 100000;
            if (toolOutputChars == 0) toolOutputChars = 12000;
            if (string.IsNullOrWhiteSpace(workDir))
                workDir = Path.Combine(Util.DocumentsDir, "AI-Hub", "projects");
            if (string.IsNullOrWhiteSpace(claudePath))
            {
                var p = Path.Combine(Util.Home, ".local", "bin", Util.IsWindows ? "claude.exe" : "claude");
                claudePath = File.Exists(p) ? p : (Util.Which("claude") ?? "claude");
            }
            if (string.IsNullOrWhiteSpace(codexPath))
            {
                var js = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules", "@openai", "codex", "bin", "codex.js");
                codexPath = Util.IsWindows && File.Exists(js) ? js : (Util.Which("codex") ?? "codex");
            }
            if (string.IsNullOrWhiteSpace(claudePermissionMode)) claudePermissionMode = "auto";
            // acceptEdits refuses every non read-only shell command in -p runs (node, blender...): move the old default to auto once
            if (permVersion < 1) { if (claudePermissionMode == "acceptEdits") claudePermissionMode = "auto"; permVersion = 1; }
            if (compactVersion < 1) { if (claudeCompactAt == 160000) claudeCompactAt = 100000; if (codexCompactAt == 160000) codexCompactAt = 100000; compactVersion = 1; }
            if (compactVersion < 2) { if (claudeCompactAt == 100000) claudeCompactAt = 130000; compactVersion = 2; }
            if (string.IsNullOrWhiteSpace(codexSandbox)) codexSandbox = "workspace-write";
            if (companionLinks == null) companionLinks = new Dictionary<string, string>();
            if (companionRelay == null) companionRelay = "";
            if (notifRead == null) notifRead = new List<string>();
            if (string.IsNullOrEmpty(notifSeen)) notifSeen = DateTime.Now.ToString("o");
            foreach (var sv in servers) { if (sv.args == null) sv.args = new List<string>(); if (sv.env == null) sv.env = new Dictionary<string, string>(); if (string.IsNullOrEmpty(sv.type)) sv.type = "stdio"; }
        }

        public void Save()
        {
            File.WriteAllText(FilePath, Pretty(J.Str(this)), new UTF8Encoding(false));
        }

        public Settings Clone() { var s = J.To<Settings>(J.Str(this)); s.Fill(); return s; }

        public static string Pretty(string json)
        {
            var sb = new StringBuilder(); int ind = 0; bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inStr) { sb.Append(c); if (c == '\\') { sb.Append(json[++i]); } else if (c == '"') inStr = false; continue; }
                switch (c)
                {
                    case '"': inStr = true; sb.Append(c); break;
                    case '{': case '[':
                        sb.Append(c);
                        if (i + 1 < json.Length && (json[i + 1] == '}' || json[i + 1] == ']')) { sb.Append(json[++i]); break; }
                        ind++; sb.Append('\n').Append(' ', ind * 2); break;
                    case '}': case ']': ind--; sb.Append('\n').Append(' ', ind * 2).Append(c); break;
                    case ',': sb.Append(c).Append('\n').Append(' ', ind * 2); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }
}
