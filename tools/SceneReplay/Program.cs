using MscMp.Client.Net;
using MscMp.Server;
using MscMp.Shared;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

// Network-only replay of the IDs observed on two local game clients.
// No Unity runtime, Steam, game window or user's save directory is involved.
var rows = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "catalog.txt"));
string[] Keys(string group) => rows.Where(line => line.StartsWith(group + " ", StringComparison.Ordinal))
    .Select(line => line.Substring(group.Length + 1)).ToArray();
string[] items = Keys("item"), doors = Keys("interaction"), kinds = Keys("product"), mounts = Keys("mount");
var path = Directory.CreateTempSubdirectory("msc-scene-");
var server = new GameServer(new ServerOptions { LocalHost = true, TcpPort = 0, UdpPort = 0, DataDir = path.FullName });
server.Start();
T Get<T>(string field) => (T)typeof(GameServer).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(server);
int tcp = ((IPEndPoint)Get<TcpListener>("_tcpListener").LocalEndpoint).Port;
int udp = ((IPEndPoint)Get<UdpClient>("_udp").Client.LocalEndPoint).Port;
var a = new MpConnection();
var b = new MpConnection();
var released = new Dictionary<string, float>();
var mounted = new Dictionary<string, byte>();
var toggled = new Dictionary<string, bool>();
var products = new Dictionary<string, ProductState>();
var poses = new Dictionary<ushort, PlayerNetState>();
var claimed = new HashSet<string>();
var errors = new List<string>();
int held = 0, order = 0, seen = 0;
void Ensure(bool ok, string detail)
{
    if (!ok) throw new Exception(detail);
    Console.WriteLine("PASS " + detail);
}
void Pump(Func<bool> done)
{
    var timer = Stopwatch.StartNew();
    do
    {
        a.Pump(); b.Pump();
        if (errors.Count != 0) throw new Exception(errors[0]);
        if (done()) return;
        Thread.Sleep(2);
    } while (timer.ElapsedMilliseconds < 7000);
    throw new Exception($"timeout: claimed={claimed.Count} released={released.Count} doors={toggled.Count} products={products.Count} poses={poses.Count}");
}
void Barrier()
{
    int tag = ++order;
    a.SendTcp(MsgType.Chat, w => w.WriteString("sync-" + tag));
    Pump(() => seen == tag);
}
void Pose(PacketWriter w, int i) => w.WriteSingle(i).WriteSingle(1).WriteSingle(2)
    .WriteSingle(0).WriteSingle(0).WriteSingle(0).WriteSingle(1);
a.Log = b.Log = s => { if (s.Contains("ошибка обработчика")) errors.Add(s); };
a.OnMessage += (kind, r) =>
{
    if (kind == MsgType.ItemClaim)
    {
        string key = r.ReadString();
        if (r.ReadBool()) claimed.Add(key);
    }
};
b.OnMessage += (kind, r) =>
{
    if (kind == MsgType.Chat)
    {
        int from = r.ReadInt32();
        string text = r.ReadString();
        if (from == a.PlayerId && text.StartsWith("sync-")) seen = int.Parse(text.Substring(5));
    }
    if (kind == MsgType.ItemHeld)
    {
        r.ReadString();
        if (r.ReadInt32() == a.PlayerId) held++;
    }
    if (kind == MsgType.ItemRelease)
    {
        var key = r.ReadString();
        if (r.Remaining == 28) released[key] = r.ReadSingle();
    }
    if (kind == MsgType.ItemTransform)
    {
        var key = r.ReadString();
        for (int i = 0; i < 7; i++) r.ReadSingle();
        if (r.ReadByte() == 1)
        {
            byte vehicle = r.ReadByte();
            if (r.ReadByte() == 2 && r.ReadByte() == 4 && r.ReadByte() == 7) mounted[key] = vehicle;
        }
    }
    if (kind == MsgType.Interaction)
    {
        var state = InteractionState.Read(r);
        if (state.Angle && state.Rotation.W == 1) toggled[state.Key] = state.Open;
    }
    if (kind == MsgType.Product)
    {
        var product = ProductState.Read(r);
        if (product.Kind.Length == 0) products.Remove(product.Key);
        else products[product.Key] = product;
    }
    if (kind == MsgType.UdpPlayerState && r.ReadInt32() == a.PlayerId)
    {
        var state = PlayerNetState.Deserialize(r);
        poses[state.Sequence] = state;
    }
};
try
{
    a.Connect("127.0.0.1", tcp, udp, "First", "");
    Pump(() => a.IsConnected);
    b.Connect("127.0.0.1", tcp, udp, "Second", "");
    Pump(() => b.IsConnected && a.UdpHealthy && b.UdpHealthy);
    Ensure(a.PlayerId != b.PlayerId, "two distinct client sessions");
    foreach (var key in items) a.SendTcp(MsgType.ItemClaim, w => w.WriteString(key));
    Barrier();
    Pump(() => claimed.Count == items.Length);
    Ensure(items.Length == 293 && held == items.Length && claimed.SetEquals(items), "293 object claims and holder notifications");
    for (int i = 0; i < items.Length; i++)
        a.SendTcp(MsgType.ItemRelease, w => Pose(w.WriteString(items[i]), i));
    Barrier();
    Ensure(released.Count == items.Length && items.Select((k,i) => released[k] == i).All(x => x),
        "293 releases with exact positions");
    byte Car(string key) => (byte)(key.Contains("_MP2") ? 2 : 1);
    foreach (string key in mounts)
    {
        a.SendTcp(MsgType.ItemClaim, w => w.WriteString(key));
        a.SendTcp(MsgType.ItemTransform, w =>
        {
            Pose(w.WriteString(key), 0);
            w.WriteByte(1).WriteByte(Car(key)).WriteByte(2).WriteByte(4).WriteByte(7);
        });
        a.SendTcp(MsgType.ItemRelease, w => w.WriteString(key));
    }
    Barrier();
    Ensure(mounts.Length == 112 && mounts.All(k => mounted[k] == Car(k)), "112 part assignments and bolt records");
    foreach (bool open in new[]{true, false})
    {
        foreach (var key in doors)
            a.SendTcp(MsgType.Interaction, new InteractionState { Key = key, Open = open, Angle = true, Rotation = NetQuaternion.Identity }.Write);
        Barrier();
        Ensure(doors.Length == 91 && toggled.Count == doors.Length && doors.All(k => toggled[k] == open), "91 interactions " + open);
    }
    string Key(int id) => "mp/" + id.ToString("x32");
    for (int i = 0; i < kinds.Length; i++)
        a.SendTcp(MsgType.Product, new ProductState { Key = Key(i), Kind = kinds[i], Condition = 94,
            Rotation = NetQuaternion.Identity, Items = new byte[] { 1, 0, 3 }, Paint = new byte[] { 4 } }.Write);
    Barrier();
    Ensure(products.Count == 44 && kinds.Select((k,i) => products[Key(i)].Kind == k && products[Key(i)].Condition == 94).All(x=>x),
        "44 product types and condition");
    for (int i = 0; i < kinds.Length; i += 2)
        a.SendTcp(MsgType.Product, new ProductState { Key = Key(i), Kind = "" }.Write);
    Barrier();
    Ensure(products.Count == 22, "22 consumptions");
    var cases = new List<PlayerNetState>();
    for (byte model = 0; model < 7; model++)
        for (byte outfit = 0; outfit < 4; outfit++)
            for (byte tint = 0; tint < 8; tint++)
            {
                var s = PlayerNetState.Create();
                s.Sequence = (ushort)cases.Count;
                s.Model = model; s.Outfit = (byte)(outfit | ((3 - outfit) << 2));
                s.Tint = (byte)(tint | ((7 - tint) << 3));
                s.Flags = (PlayerFlags)(cases.Count % 128);
                s.Look = (byte)(1 + cases.Count % 179);
                s.Seat = (byte)(cases.Count % 10);
                s.AnimationId = (byte)(cases.Count % 27);
                cases.Add(s);
            }
    for (int i = 0; i < cases.Count; i++)
    {
        a.SendUdp(MsgType.UdpPlayerState, cases[i].WriteTo);
        if (i % 8 == 7) { a.Pump(); b.Pump(); Thread.Sleep(3); }
    }
    Pump(() => poses.Count == cases.Count);
    Ensure(cases.All(s => poses[s.Sequence].SerializePayload().SequenceEqual(s.SerializePayload())),
        "224 player appearance, animation, seat and pose packets");
    b.Disconnect();
    Pump(() => Get<WorldState>("_world").PlayerCount == 1);
    toggled.Clear(); products.Clear(); mounted.Clear(); released.Clear();
    b.Connect("127.0.0.1", tcp, udp, "Second", "");
    Pump(() => b.IsConnected && toggled.Count == doors.Length && mounted.Count == mounts.Length && products.Count == 22 &&
        released.Count == items.Length - mounts.Length);
    Barrier();
    Ensure(toggled.Values.All(open=>!open) && kinds.Select((k,i) => products.ContainsKey(Key(i)) == (i%2!=0)).All(x=>x),
        "rejoin preserves doors and excludes consumed items");
    Ensure(items.Select((k,i) => mounted.ContainsKey(k) ? mounted[k] == Car(k) && !released.ContainsKey(k) : released[k] == i).All(x=>x),
        "rejoin restores installed parts without old ground coordinates");
}
finally
{
    a.Disconnect(); b.Disconnect(); server.Stop();
    path.Delete(true);
}
