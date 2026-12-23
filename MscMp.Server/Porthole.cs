using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MscMp.Server
{
    internal static class Porthole
    {
        public static Process Start(int tcpPort, int udpPort)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Porthole requires Windows");
            string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (steam == null) throw new IOException("Steam не найден");
            string libraries = File.ReadAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"));
            foreach (Match match in Regex.Matches(libraries, @"""path""\s+""([^""]+)"""))
            {
                string exe = Path.Combine(match.Groups[1].Value.Replace(@"\\", @"\"), "steamapps", "common", "porthole", "porthole.exe");
                if (!File.Exists(exe)) continue;
                var info = new ProcessStartInfo(exe, string.Format(
                    "--json expose --visibility friends --max-peers 2 --game-name \"My Summer Car\" tcp/127.0.0.1:{0},udp/127.0.0.1:{1}",
                    tcpPort, udpPort))
                {
                    WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true
                };
                info.Environment["SteamAppId"] = info.Environment["SteamGameId"] = "4963920";
                var process = new Process { StartInfo = info, EnableRaisingEvents = true };
                var lobby = new LobbyEvents();
                process.OutputDataReceived += (_, e) => lobby.ReadEvent(e.Data);
                process.ErrorDataReceived += (_, e) => lobby.ReadEvent(e.Data);
                process.Exited += (_, _) => Console.WriteLine("MSCMP_LOBBY_ERROR");
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                return process;
            }
            throw new FileNotFoundException("Porthole не установлен");
        }

        private sealed class LobbyEvents
        {
            private string _code;
            private bool _ready;
            public void ReadEvent(string line)
            {
                if (string.IsNullOrEmpty(line)) return;
                try
                {
                    using var json = JsonDocument.Parse(line);
                    var root = json.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("event", out var kind)
                        || kind.ValueKind != JsonValueKind.String) return;
                    lock (this)
                    {
                        switch (kind.GetString())
                        {
                            case "static_code":
                                if (root.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String)
                                    _code = code.GetString();
                                break;
                            case "lobby_ready": _ready = root.TryGetProperty("lobby_id", out _); break;
                            case "error":
                                if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                                    Console.WriteLine("MSCMP_LOBBY_ERROR " + message.GetString());
                                return;
                            default: return;
                        }
                        if (_ready && !string.IsNullOrEmpty(_code))
                            Console.WriteLine("MSCMP_CODE " + _code);
                    }
                }
                catch (JsonException) { }
            }
        }
    }
}
