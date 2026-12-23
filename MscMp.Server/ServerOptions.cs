using System;
using MscMp.Shared;

namespace MscMp.Server
{
    public sealed class ServerOptions
    {
        public int TcpPort = Protocol.DefaultTcpPort;
        public int UdpPort = Protocol.DefaultUdpPort;
        public bool LocalHost;
        public bool LoopbackOnly;
        public bool SharedCar;
        public string Password = string.Empty;      // пусто = без пароля
        public string DataDir = "data";             // рабочая папка сервера (сейвы, состояние)
        public string WorldName = "world";          // папка сейва мира внутри DataDir
        public int MaxPlayers = 8;                  // протокол рассчитан на 2+, лимит — на будущее
        public int AfkTimeoutSec = 300;
        public float StartClockMinutes = 9f * 60f;  // 09:00 при первом старте мира

        public static ServerOptions FromArgs(string[] args)
        {
            var o = new ServerOptions();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next() { return i + 1 < args.Length ? args[++i] : string.Empty; }
                switch (a)
                {
                    case "--loopback": o.LoopbackOnly = true; break;
                    case "--shared-car": o.SharedCar = true; break;
                    case "--local-host": o.LocalHost = true; break;
                    case "--tcp-port": o.TcpPort = int.Parse(Next()); break;
                    case "--udp-port": o.UdpPort = int.Parse(Next()); break;
                    case "--password": o.Password = Next(); break;
                    case "--data": o.DataDir = Next(); break;
                    case "--world": o.WorldName = Next(); break;
                    case "--max-players": o.MaxPlayers = int.Parse(Next()); break;
                    case "--help":
                        Console.WriteLine("MscMp.Server --tcp-port 17877 --udp-port 17878 --password secret --data data --world world [--shared-car] [--loopback]");
                        Environment.Exit(0);
                        break;
                }
            }

            // Переменные окружения (Docker): аргументы CLI приоритетнее — env только если значение дефолтное.
            int tcp; if (o.TcpPort == Protocol.DefaultTcpPort && int.TryParse(Environment.GetEnvironmentVariable("MSCMP_TCP_PORT"), out tcp)) o.TcpPort = tcp;
            int udp; if (o.UdpPort == Protocol.DefaultUdpPort && int.TryParse(Environment.GetEnvironmentVariable("MSCMP_UDP_PORT"), out udp)) o.UdpPort = udp;
            if (string.IsNullOrEmpty(o.Password)) o.Password = Environment.GetEnvironmentVariable("MSCMP_PASSWORD") ?? string.Empty;
            if (o.WorldName == "world" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MSCMP_WORLD"))) o.WorldName = Environment.GetEnvironmentVariable("MSCMP_WORLD");
            if (o.DataDir == "data" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MSCMP_DATA"))) o.DataDir = Environment.GetEnvironmentVariable("MSCMP_DATA");
            int mp; if (int.TryParse(Environment.GetEnvironmentVariable("MSCMP_MAX_PLAYERS"), out mp)) o.MaxPlayers = mp;

            return o;
        }
    }
}
