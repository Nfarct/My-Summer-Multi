using System;
using System.Diagnostics;
using System.IO;

namespace MscMp.Client.Net
{
    internal sealed class LocalServer
    {
        private Process _process;
        private StreamWriter _log;
        private readonly object _logGate = new object();
        private string _logPath;
        private volatile bool _ready;
        public volatile string Lobby;
        private DateTime _deadline;
        public bool Active { get { return _process != null; } }
        public bool Starting { get; private set; }
        public bool Stopping { get; private set; }
        public string Status { get; private set; }

        internal static ProcessStartInfo LaunchOptions(string exe, string data, string password, bool sharedCar)
        {
            var start = new ProcessStartInfo(exe, sharedCar ? "--local-host --shared-car" : "--local-host")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                WorkingDirectory = data,
                StandardOutputEncoding = new System.Text.UTF8Encoding(false)
            };
            start.EnvironmentVariables["MSCMP_DATA"] = data;
            start.EnvironmentVariables["MSCMP_WORLD"] = sharedCar ? "world-shared" : "world";
            start.EnvironmentVariables["MSCMP_PASSWORD"] = password;
            start.EnvironmentVariables["MSCMP_TCP_PORT"] = "17877";
            start.EnvironmentVariables["MSCMP_UDP_PORT"] = "17878";
            return start;
        }

        public void Start(string assets, string data, string password, bool sharedCar)
        {
            if (Active) return;
            string exe = Path.Combine(Path.Combine(assets, "Server"), "MscMp.Server.exe");
            if (!File.Exists(exe))
                throw new FileNotFoundException("Установите папку Server из комплекта мода: " + exe);

            Directory.CreateDirectory(data);
            _logPath = Path.Combine(data, "server.log");
            _log = new StreamWriter(_logPath, false) { AutoFlush = true };
            var start = LaunchOptions(exe, data, password, sharedCar);
            var child = new Process { StartInfo = start };
            _ready = false;
            Lobby = "Создаётся лобби Porthole…";
            child.OutputDataReceived += (s, e) =>
            {
                if (e.Data == null) return;
                lock (_logGate)
                    if (_log != null) _log.WriteLine("{0:yyyy-MM-dd HH:mm:ss} {1}", DateTime.Now, e.Data);
                string line = e.Data.Trim();
                if (line == "MSCMP_READY") _ready = true;
                else if (line.StartsWith("MSCMP_CODE "))
                {
                    // The server starts Porthole only after both game ports are listening.
                    _ready = true;
                    Lobby = "Код для друга: " + line.Substring(11);
                }
                else if (line.StartsWith("MSCMP_LOBBY_ERROR"))
                {
                    string error = line.Substring("MSCMP_LOBBY_ERROR".Length).Trim();
                    Lobby = "Лобби Porthole недоступно" + (error.Length > 0 ? ": " + error : ". Проверьте Steam и Porthole.");
                }
            };
            try
            {
                child.Start();
                child.BeginOutputReadLine();
            }
            catch
            {
                try { child.StandardInput.Close(); } catch (InvalidOperationException) { }
                child.Dispose();
                CloseLog();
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
                Status = Stopping ? Status : "Сервер завершился (код " + _process.ExitCode + "). Подробности: " + _logPath;
                _process.Dispose();
                _process = null;
                Starting = Stopping = false;
                CloseLog();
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
            try { _process.StandardInput.Close(); }
            catch (InvalidOperationException) { }
            catch (IOException) { }
            Status = "Домашний сервер остановлен.";
        }

        private void CloseLog()
        {
            lock (_logGate)
            {
                if (_log == null) return;
                _log.Dispose();
                _log = null;
            }
        }
    }
}
