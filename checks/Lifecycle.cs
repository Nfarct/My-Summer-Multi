using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using MscMp.Client;
using MscMp.Client.Game;
using MscMp.Client.Net;
using MscMp.Server;
using MscMp.Shared;
using UnityEngine;

partial class Review
{
    static void CheckLifecycle(string directory)
    {
        var server = new GameServer(new ServerOptions { LocalHost = true, DataDir = Path.Combine(directory, "life"), TcpPort = 0, UdpPort = 0 });
        server.Start();
        int tcp = ((IPEndPoint)Field<TcpListener>(server, "_tcpListener").LocalEndpoint).Port;
        int udp = ((IPEndPoint)Field<UdpClient>(server, "_udp").Client.LocalEndPoint).Port;
        var world = Field<WorldState>(server, "_world");
        var first = new MpConnection();
        var mod = new MscMpClient();
        Call(mod, "InitComponents");
        var second = Field<MpConnection>(mod, "_conn");
        var systems = new GameObject("Systems");
        var death = new GameObject("Death");
        systems.transform.Children["Death"] = death.transform;
        GameObject.scene["/Systems"] = systems;
        death.SetActive(false);
        var late = new MpConnection();
        const string tool = "items/test-spanner";
        int deaths = 0, wake = 0;
        bool lateDeath = false, release = false, empty = false;
        first.OnMessage += (kind, r) =>
        {
            if (kind == MsgType.Death && r.ReadInt32() == second.PlayerId && r.ReadBool()) deaths++;
            if (kind == MsgType.WakeUp) wake++;
            if (kind == MsgType.ItemHeld && r.ReadString() == tool && r.ReadInt32() < 0) release = true;
            if (kind == MsgType.VehicleOwnership && r.ReadInt32() == Boat && r.ReadInt32() < 0) empty = true;
        };
        late.OnMessage += (kind, r) =>
        {
            if (kind == MsgType.Death && r.ReadInt32() == second.PlayerId) lateDeath = r.ReadBool();
        };
        try
        {
            first.Connect("127.0.0.1", tcp, udp, "Morning", "");
            Await(() => first.IsConnected, first);
            second.Connect("127.0.0.1", tcp, udp, "Driver", "");
            Await(() => second.IsConnected && first.IsClockAuthority, first, second);
            Await(() => !Field<bool>(mod, "_pendingSaveRequest"), first, second);
            Call(mod, "GameLoad");
            Call(mod, "UpdateLife");
            Check(!Field<bool>(mod, "_dead"), "Неактивный экран смерти не меняет состояние игрока");
            first.SendTcp(MsgType.Clock, w => w.WriteSingle(1430).WriteByte(7));
            first.SendTcp(MsgType.SleepRequest, w => {});
            second.SendTcp(MsgType.EnterVehicle, w => w.WriteInt32(Boat).WriteByte((byte)SeatKind.Driver));
            second.SendTcp(MsgType.ItemClaim, w => w.WriteString(tool));
            Await(() => world.GetVehicleOwner(Boat) == second.PlayerId && world.IsItemHolder(tool, second.PlayerId) &&
                world.GetPlayer(first.PlayerId).Sleeping && first.ServerDay == 7, first, second);
            Check(wake == 0 && first.ServerClock == 1430, "Один спящий не меняет время для второго игрока");
            empty = false;
            death.SetActive(true);
            Call(mod, "UpdateLife");
            Call(mod, "UpdateLife");
            Await(() => deaths == 1, first, second);
            void Barrier(MpConnection conn)
            {
                bool got = false;
                void Pong(MsgType type, PacketReader r) { if (type == MsgType.Pong && r.ReadInt64() == 7575) got = true; }
                conn.OnMessage += Pong;
                conn.SendTcp(MsgType.Ping, w => w.WriteInt64(7575));
                Await(() => got, first, second, conn);
                conn.OnMessage -= Pong;
            }
            Barrier(first);
            Check(world.GetVehicleOwner(Boat) == -1 && empty, "Смерть водителя освобождает транспорт для второго игрока");
            Check(!world.HasItemHolder(tool) && release, "После смерти инструмент отпущен на обоих клиентах");
            Check(wake == 1 && first.ServerClock == 420 && first.ServerDay == 1,
                "Смерть последнего бодрствующего завершает сон с воскресенья на понедельник");
            late.Connect("127.0.0.1", tcp, udp, "Observer", "");
            Await(() => late.IsConnected, first, second, late);
            Barrier(late);
            Check(lateDeath, "Поздний вход получает статус погибшего игрока");
            second.SendTcp(MsgType.Death, w => w.WriteBool(true));
            second.SendTcp(MsgType.ItemClaim, w => w.WriteString(tool));
            second.SendTcp(MsgType.EnterVehicle, w => w.WriteInt32(Boat).WriteByte((byte)SeatKind.Driver));
            Barrier(second);
            Barrier(first);
            Check(deaths == 1 && world.GetVehicleOwner(Boat) < 0 && !world.HasItemHolder(tool),
                "Повторная смерть и запоздалый захват предмета или места не меняют мир");
            death.SetActive(false);
            Call(mod, "UpdateLife");
            second.SendTcp(MsgType.EnterVehicle, w => w.WriteInt32(Boat).WriteByte((byte)SeatKind.Driver));
            second.SendTcp(MsgType.ItemClaim, w => w.WriteString(tool));
            Barrier(second);
            Barrier(late);
            Check(!lateDeath && !world.GetPlayer(second.PlayerId).Dead &&
                world.GetVehicleOwner(Boat) == second.PlayerId && world.IsItemHolder(tool, second.PlayerId),
                "После возрождения игрок снова занимает место и берёт инструмент");
        }
        finally { GameObject.scene.Remove("/Systems"); first.Disconnect(); second.Disconnect(); late.Disconnect(); server.Stop(); }
    }
}
