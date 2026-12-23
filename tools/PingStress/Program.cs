using MscMp.Client.Net;
using MscMp.Shared;
using MscMp.Server;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Diagnostics;
var dir = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString());
var s = new GameServer(new ServerOptions { LocalHost = true, TcpPort = 0, UdpPort = 0, DataDir = dir });
s.Start();
T Get<T>(string n) => (T)typeof(GameServer).GetField(n, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(s);
int tcp = ((IPEndPoint)Get<TcpListener>("_tcpListener").LocalEndpoint).Port, udp = ((IPEndPoint)Get<UdpClient>("_udp").Client.LocalEndPoint).Port;
int failed = 0;
try
{
    for (int run = 0; run < 5; run++)
    {
        var c = new MpConnection(); int sent = 0, got = 0; string err = null;
        c.OnDisconnected += msg => err = msg;
        c.OnMessage += (t, r) => { if (t == MsgType.Pong && r.ReadInt64() == got) got++; };
        c.Connect("127.0.0.1", tcp, udp, "Probe" + run, "");
        var sw = Stopwatch.StartNew();
        while (got < 2500 && err == null && sw.ElapsedMilliseconds < 8000)
        {
            c.Pump();
            if (c.IsConnected && sent < 2500 && sent == got) c.SendTcp(MsgType.Ping, w => w.WriteInt64(sent++));
            Thread.Yield();
        }
        Console.WriteLine((got == 2500 ? "PASS " : "FAIL ") + run + " sent=" + sent + " got=" + got + " reason=" + err);
        if (got != 2500) failed++;
        c.Disconnect();
    }
}
finally { s.Stop(); }
Environment.ExitCode = failed;
