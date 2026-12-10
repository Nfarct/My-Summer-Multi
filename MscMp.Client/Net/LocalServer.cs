using System;
using System.Diagnostics;
using System.IO;

namespace MscMp.Client.Net
{
    internal sealed class LocalServer
    {
        private Process _process;
        private volatile bool _ready;
        public volatile string Lobby;
        private DateTime _deadline;
        public bool Active { get { return _process != null; } }
        public bool Starting { get; private set; }
        public bool Stopping { get; private set; }
        public string Status { get; private set; }

        public void Start(string assets, string data, string password)
        {
            if (Active) return;
            string exe = Path.Combine(Path.Combine(assets, "Server"), "MscMp.Server.exe");
            if (!File.Exists(exe))
                throw new FileNotFoundException("Установите папку Server из комплекта мода: " + exe);

            Directory.CreateDirectory(data);
            var start = new ProcessStartInfo(exe, "--local-host")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                WorkingDirectory = data
            };
            start.EnvironmentVariables["MSCMP_DATA"] = data;
            start.EnvironmentVariables["MSCMP_WORLD"] = "world";
            start.EnvironmentVariables["MSCMP_PASSWORD"] = password;
            start.EnvironmentVariables["MSCMP_TCP_PORT"] = "7777";
            start.EnvironmentVariables["MSCMP_UDP_PORT"] = "7778";
            var child = new Process { StartInfo = start };
            _ready = false;
            Lobby = "Создаётся лобби Porthole…";
            child.OutputDataReceived += (s, e) => { if (e.Data == "MSCMP_READY") _ready = true;
                else if (e.Data != null && e.Data.StartsWith("MSCMP_CODE ")) Lobby = "Код для друга: " + e.Data.Substring(11);
                else if (e.Data == "MSCMP_LOBBY_ERROR") Lobby = "Лобби недоступно. Проверьте Steam и Porthole или создайте лобби вручную."; };
            try
            {
                child.Start();
                child.BeginOutputReadLine();
            }
            catch
            {
                try { child.StandardInput.Close(); } catch (InvalidOperationException) { }
                child.Dispose();
                throw;
            }
            _process = child;
            Starting = true;
            _deadline = DateTime.UtcNow.AddMinutes(2);
            Status = "Запускается домашний сервер…";
        }

        // Returns true once, after both sockets are listening.
        public bool Poll()
        {
            if (!Active) return false;
            if (_process.HasExited)
            {
                Status = Stopping ? Status : "Сервер завершился. Проверьте, свободны ли TCP 7777 и UDP 7778.";
                _process.Dispose();
                _process = null;
                Starting = Stopping = false;
            }
            else if (Starting && _ready)
            {
                Starting = false;
                Status = "Домашний сервер работает.";
                return true;
            }
            else if (Starting && DateTime.UtcNow > _deadline)
            {
                Stop();
                Status = "Истекло время запуска сервера.";
            }
            return false;
        }

        public void Stop()
        {
            if (!Active || Stopping) return;
            Starting = false;
            Stopping = true;
            _process.StandardInput.Close();
            Status = "Домашний сервер остановлен.";
        }
    }
}
