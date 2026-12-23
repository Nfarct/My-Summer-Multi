using MscMp.Client.Net;
using MscMp.Shared;
using MscMp.Server;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Diagnostics;
class Peer : IDisposable
{
    public MpConnection c = new();
    public int id => c.PlayerId;
    public string err;
    public Dictionary<MsgType, int> counts = new();
    public int N(MsgType t) => counts.GetValueOrDefault(t);
    public bool ok, dead;
    public int vid, driver, released, answers;
    public string chat;
    public int[] vehicle = new int[11];
    public Peer(string name, int tcp, int udp)
    {
        c.OnDisconnected += s => err = s;
        c.OnMessage += (t, r) =>
        {
            counts[t] = N(t) + 1;
            switch (t)
            {
                case MsgType.Chat: r.ReadInt32(); chat = r.ReadString(); break;
                case MsgType.EnterVehicle: vid = r.ReadInt32(); driver = r.ReadInt32(); var seat = (SeatKind)r.ReadByte(); ok = r.ReadBool(); if (seat == SeatKind.Passenger || !ok || driver == id) answers++; break;
                case MsgType.ItemHeld: r.ReadString(); if (r.ReadInt32() == -1) released++; break;
                case MsgType.ItemClaim: r.ReadString(); ok = r.ReadBool(); break;
                case MsgType.Death: r.ReadInt32(); dead = r.ReadBool(); break;
                case MsgType.UdpVehicleState: r.ReadInt32(); vehicle[VehicleNetState.Deserialize(r).Vehicle]++; break;
            }
        };
        c.Connect("127.0.0.1", tcp, udp, name, "");
    }
    public void Send(MsgType t, Action<PacketWriter> a = null) => c.SendTcp(t, a ?? (w => { }));
    public void Dispose() => c.Disconnect();
    public void State() { var st = PlayerNetState.Create(); st.Position = new NetVector3(1, 2, 3); c.SendUdp(MsgType.UdpPlayerState, w => w.WriteRaw(st.SerializePayload())); }
}
class Program
{
    static int bad;
    static void Check(bool t, string s) { Console.WriteLine((t ? "PASS " : "FAIL ") + s); if (!t) bad++; }
    static T Field<T>(object a, string n) => (T)a.GetType().GetField(n, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(a);
    static void Main()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString());
        var o = new ServerOptions { LocalHost = true, TcpPort = 0, UdpPort = 0, MaxPlayers = 3, DataDir = dir };
        for (int cycle = 0; cycle < 2; cycle++)
        {
            var server = new GameServer(o); server.Start();
            var world = Field<WorldState>(server, "_world");
            int tcp = ((IPEndPoint)Field<TcpListener>(server, "_tcpListener").LocalEndpoint).Port, udp = ((IPEndPoint)Field<UdpClient>(server, "_udp").Client.LocalEndPoint).Port;
            List<Peer> clients = new();
            bool Wait(Func<bool> done, int ms = 1800)
            {
                var sw = Stopwatch.StartNew();
                do { foreach (var p in clients) p.c.Pump(); if (done()) return true; Thread.Sleep(4); } while (sw.ElapsedMilliseconds < ms);
                return false;
            }
            void Pause(int ms = 120) => Wait(() => false, ms);
            Peer Join(string name, bool denied = false)
            {
                var p = new Peer(name, tcp, udp); clients.Add(p);
                Wait(() => p.c.IsConnected || p.err != null);
                if (denied) Check(p.err != null && !p.c.IsConnected, "rejected " + name + " " + p.err);
                else if (!p.c.IsConnected) throw new Exception("join " + name + " " + p.err);
                return p;
            }
            bool Enter(Peer p, int v, SeatKind k)
            {
                int prev = p.answers; p.Send(MsgType.EnterVehicle, w => w.WriteInt32(v).WriteByte((byte)k));
                return Wait(() => p.answers > prev) && p.ok && p.vid == v;
            }
            const string key = "items/spanner set(itemx)#0";
            void Claim(Peer p) => p.Send(MsgType.ItemClaim, w => w.WriteString(key));
            void Pose(PacketWriter w) { w.WriteString(key).WriteSingle(1).WriteSingle(2).WriteSingle(3).WriteSingle(0).WriteSingle(0).WriteSingle(0).WriteSingle(1); }
            try
            {
                var a = Join("Коля");
                if (cycle == 1) { Check(world.GetPlayer(a.id).Wallet == 2734 && world.GetPlayer(a.id).Vitals.Hunger == 38 && a.c.Slot == 0, "profile after restart"); break; }
                var b = Join("Иван");
                Check(a.c.IsClockAuthority && a.c.IsNpcAuthority && !b.c.IsClockAuthority && a.c.Slot != b.c.Slot, "roles and slots");
                Join("кОЛЯ", true);
                a.Send(MsgType.Chat, w => w.WriteString("Привет!")); Check(Wait(() => b.chat == "Привет!" && a.chat == b.chat), "Cyrillic chat");
                b.Send(MsgType.Chat, w => w.WriteString(new string('x', 301))); b.Send(MsgType.Chat, w => w.WriteString(new string('y', 300)));
                Check(Wait(() => a.chat?.Length == 300) && a.N(MsgType.Chat) == 2, "chat 300 and 301");
                b.Send(MsgType.NpcBatch, w => w.WriteByte(0)); a.Send(MsgType.NpcBatch, w => w.WriteByte(0));
                Check(Wait(() => b.N(MsgType.NpcBatch) == 1) && a.N(MsgType.NpcBatch) == 0, "NPC authority");
                a.Send(MsgType.Clock, w => w.WriteSingle(555)); Check(Wait(() => b.c.ServerClock == 555), "clock authority");
                b.Send(MsgType.Clock, w => w.WriteSingle(999)); Pause(); Check(world.ClockMinutes == 555, "guest cannot change clock");
                a.Send(MsgType.SleepRequest); Pause(); Check(world.GetPlayer(a.id).Sleeping && world.ClockMinutes == 555, "one sleeps");
                b.Send(MsgType.SleepRequest); Check(Wait(() => b.c.ServerClock == 420 && a.c.ServerClock == 420 && !world.GetPlayer(a.id).Sleeping), "both sleep");
                a.Send(MsgType.Death, w => w.WriteBool(true)); Check(Wait(() => b.dead && a.dead), "death broadcast");
                a.Send(MsgType.Respawn); Check(Wait(() => !b.dead && !a.dead && !world.GetPlayer(a.id).Dead), "respawn broadcast");
                a.Send(MsgType.WalletDelta, w => w.WriteSingle(2734).WriteByte(1));
                a.Send(MsgType.Vitals, w => w.WriteSingle(1).WriteSingle(2).WriteSingle(37).WriteSingle(4).WriteSingle(5).WriteSingle(6));
                Check(Wait(() => world.GetPlayer(a.id).Wallet == 2734 && world.GetPlayer(a.id).Vitals.Hunger == 37) && world.GetPlayer(b.id).Wallet != 2734, "private profile");
                Claim(a); Claim(b);
                Check(Wait(() => a.N(MsgType.ItemClaim) == 1 && b.N(MsgType.ItemClaim) == 1) && a.ok != b.ok, "competing claims");
                var holder = a.ok ? a : b; var other = a.ok ? b : a;
                var c = Join("Maria"); Check(Wait(() => c.N(MsgType.ItemHeld) == 1), "late join holder");
                Join("Four", true);
                for (int j = 0; j < 5; j++) { a.State(); b.State(); c.State(); Pause(32); }
                Check(c.N(MsgType.UdpPlayerState) > 0 && b.N(MsgType.UdpPlayerState) > 0 && a.N(MsgType.UdpPlayerState) > 0, "three UDP endpoints");
                other.Send(MsgType.ItemTransform, Pose); other.c.SendUdp(MsgType.UdpItemState, Pose); other.Send(MsgType.ItemRelease, Pose);
                Pause(); Check(world.IsItemHolder(key, holder.id) && c.N(MsgType.ItemTransform) == 0 && c.N(MsgType.UdpItemState) == 0, "non-owner ignored");
                holder.Send(MsgType.ItemTransform, Pose); holder.c.SendUdp(MsgType.UdpItemState, Pose); Check(Wait(() => c.N(MsgType.ItemTransform) == 1 && c.N(MsgType.UdpItemState) == 1), "owner TCP UDP");
                holder.Send(MsgType.ItemRelease, Pose); Check(Wait(() => c.N(MsgType.ItemRelease) == 1), "final release");
                c.Dispose(); Wait(() => world.PlayerCount == 2); clients.Remove(c);
                c = Join("Maria"); Pause(); Check(c.N(MsgType.ItemRelease) + c.N(MsgType.ItemTransform) > 0, "late join receives last dropped pose before new snapshot");
                for (int v = 0; v < (int)VehicleId.Count; v++)
                {
                    bool d = Enter(a, v, SeatKind.Driver), dd = Enter(b, v, SeatKind.Driver), p = Enter(b, v, SeatKind.Passenger), pp = Enter(c, v, SeatKind.Passenger);
                    bool good = d && !dd && p && !pp;
                    if (!good) Console.WriteLine("seat mismatch " + v + " " + d + " " + dd + " " + p + " " + pp);
                    var vs = new VehicleNetState { Vehicle = (byte)v, Position = new NetVector3(10, 11, 12), Sequence = 5, Rotation = NetQuaternion.Identity };
                    a.c.SendUdp(MsgType.UdpVehicleState, w => w.WriteRaw(vs.SerializePayload()));
                    good &= Wait(() => c.vehicle[v] > 0, 300);
                    b.Send(MsgType.ExitVehicle, w => w.WriteInt32(v)); Pause(40);
                    good &= world.GetVehicleOwner(v) == a.id;
                    a.Send(MsgType.ExitVehicle, w => w.WriteInt32(v));
                    good &= Wait(() => world.GetVehicleOwner(v) < 0);
                    Check(good, "vehicle " + (VehicleId)v);
                }
                c.Dispose(); clients.Remove(c); Wait(() => world.PlayerCount == 2);
                int released = b.released;
                Claim(a); Wait(() => world.IsItemHolder(key, a.id)); Enter(a, 0, SeatKind.Driver);
                a.Send(MsgType.Clock, w => w.WriteSingle(840)); Wait(() => b.c.ServerClock == 840);
                b.Send(MsgType.SleepRequest); Wait(() => world.GetPlayer(b.id).Sleeping);
                a.Dispose(); clients.Remove(a);
                Check(Wait(() => world.PlayerCount == 1 && world.ClockAuthorityId == b.id && world.NpcAuthorityId == b.id && world.GetVehicleOwner(0) < 0 && b.released > released), "release on disconnect");
                Check(Wait(() => b.c.ServerClock == 420 && !world.GetPlayer(b.id).Sleeping), "last awake leaves");
                Claim(b); Check(Wait(() => world.IsItemHolder(key, b.id)), "reclaim after disconnect");
                bool stable = true;
                for (int i = 0; i < 20; i++) { var x = Join("Коля"); stable &= x.c.Slot == 0 && world.GetPlayer(x.id).Wallet == 2734; x.Dispose(); clients.Remove(x); stable &= Wait(() => world.PlayerCount == 1); }
                Check(stable, "20 reconnects");
                var open = Join("Коля");
                open.Send(MsgType.Vitals, w => w.WriteSingle(1).WriteSingle(2).WriteSingle(38).WriteSingle(4).WriteSingle(5).WriteSingle(6));
                Wait(() => world.GetPlayer(open.id).Vitals.Hunger == 38); server.Stop();
                Check(Wait(() => !b.c.IsConnected && !open.c.IsConnected) && world.PlayerCount == 0, "shutdown with two live peers");
            }
            finally { foreach (var p in clients) p.Dispose(); Wait(() => world.PlayerCount == 0); server.Stop(); }
        }
        Environment.ExitCode = bad;
    }
}
