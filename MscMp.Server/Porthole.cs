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
        public static Process Start()
        {
            string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (steam == null) throw new IOException("Steam не найден");
            string libraries = File.ReadAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"));
            foreach (Match match in Regex.Matches(libraries, @"""path""\s+""([^""]+)"""))
            {
                string exe = Path.Combine(match.Groups[1].Value.Replace(@"\\", @"\"), "steamapps", "common", "porthole", "porthole.exe");
                if (!File.Exists(exe)) continue;
                var info = new ProcessStartInfo(exe, "--json expose --visibility private tcp/127.0.0.1:7777,udp/127.0.0.1:7778")
                {
                    WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true
                };
                info.Environment["SteamAppId"] = info.Environment["SteamGameId"] = "4963920";
                var process = new Process { StartInfo = info, EnableRaisingEvents = true };
                process.OutputDataReceived += (_, e) => ReadEvent(e.Data);
                process.ErrorDataReceived += (_, e) => ReadEvent(e.Data);
                process.Exited += (_, _) => Console.WriteLine("MSCMP_LOBBY_ERROR");
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                return process;
            }
            throw new FileNotFoundException("Porthole не установлен");
        }

        private static void ReadEvent(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            try
            {
                using var json = JsonDocument.Parse(line);
                foreach (var field in json.RootElement.EnumerateObject())
                    if ((field.Name == "share_code" || field.Name == "code") && field.Value.ValueKind == JsonValueKind.String)
                        Console.WriteLine("MSCMP_CODE " + field.Value.GetString());
            }
            catch (JsonException) { }
        }
    }
}
