using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using MscMp.Client.Net;
using MscMp.Server;
using MscMp.Shared;

partial class Review
{
    static void CheckPersistence(string dir)
    {
        var options = new ServerOptions { LocalHost = true, DataDir = Path.Combine(dir, "checkpoints"), TcpPort = 0, UdpPort = 0 };
        var server = new GameServer(options);
        void Join(MpConnection client, string name)
        {
            int tcp = ((IPEndPoint)Field<TcpListener>(server, "_tcpListener").LocalEndpoint).Port;
            int udp = ((IPEndPoint)Field<UdpClient>(server, "_udp").Client.LocalEndPoint).Port;
            client.Connect("127.0.0.1", tcp, udp, name, "");
            Await(() => client.IsConnected, client);
        }

        var first = new MpConnection();
        var second = new MpConnection();
        var milk = new ProductState { Key = "mp/" + new string('a',32), Kind = "Milk", Rotation = NetQuaternion.Identity };
        var cargo = new CargoState { Key = milk.Key, Vehicle = Boat, Position = new NetVector3(1, .2f, 0), Rotation = NetQuaternion.Identity };
        server.Start();
        try
        {
            Join(first, "North");
            Join(second, "South");
            var world = Field<WorldState>(server, "_world");
            var saves = Field<SaveManager>(server, "_saves");
            var pos = PlayerNetState.Create();
            pos.Position = new NetVector3(20, 1, 50);
            pos.Sequence = 65535;
            first.SendTcp(MsgType.Resume, pos.WriteTo);
            pos.Position = new NetVector3(-15, 2, 70);
            second.SendTcp(MsgType.Resume, pos.WriteTo);
            for (byte id = 0; id < (byte)VehicleId.Count; id++)
            {
                var vehicle = new VehicleNetState { Vehicle = id, Position = new NetVector3(id + 1, 0, 0), Rotation = NetQuaternion.Identity };
                first.SendTcp(MsgType.Parking, vehicle.WriteTo);
            }
            first.SendTcp(MsgType.Product, milk.Write);
            first.SendTcp(MsgType.Cargo, cargo.Write);
            second.SendTcp(MsgType.EnterVehicle, w => w.WriteInt32(Boat).WriteByte((byte)SeatKind.Driver));
            Await(() => world.GetVehicleOwner(Boat) == second.PlayerId, first, second);
            var drive = new VehicleNetState { Vehicle = Boat, Rotation = NetQuaternion.Identity,
                Position = new NetVector3(31, -4, 170), Velocity = new NetVector3(9, 0, 0), Sequence = 42 };
            second.SendTcp(MsgType.Parking, drive.WriteTo);
            second.SendTcp(MsgType.Cargo, cargo.Write);
            drive.Position = new NetVector3(555, 0, 0);
            drive.Sequence = 41;
            second.SendTcp(MsgType.Parking, drive.WriteTo);
            first.SendTcp(MsgType.Parking, drive.WriteTo);
            var profile = Path.Combine(options.DataDir, "world.players.json");
            Check(SpinWait.SpinUntil(() => saves.ReadNetworkState()?.Length > 600 &&
                File.ReadAllText(profile).Contains("[20,1,50"), 8000), "Таймер записывает мир и координаты до выхода обоих клиентов");
            Check(!saves.HasSave() && saves.LoadAll().Count == 0, "Сетевой снимок без игры не выдаётся за базовый сейв");
            bool sawCarry = false;
            first.OnMessage += (kind, r) => { if (kind == MsgType.UdpItemState) sawCarry = true; };
            second.SendTcp(MsgType.ItemClaim, w => w.WriteString("loose/seat"));
            Await(() => world.IsItemHolder("loose/seat", second.PlayerId) &&
                world.GetPlayer(second.PlayerId).UdpEndPoint != null, first, second);
            second.SendUdp(MsgType.UdpItemState, w => w.WriteString("loose/seat")
                .WriteSingle(34).WriteSingle(2).WriteSingle(170)
                .WriteSingle(0).WriteSingle(0).WriteSingle(0).WriteSingle(1).WriteUInt16(7));
            Await(() => sawCarry, first, second);
            second.Disconnect(); // No ExitVehicle, ItemRelease or save transfer.
            Await(() => world.PlayerCount == 1, first);
            pos.Position = new NetVector3(77, 3, 80);
            pos.Sequence = 0;
            first.SendTcp(MsgType.Resume, pos.WriteTo);
            pos.Position = new NetVector3(888, 0, 0);
            pos.Sequence = 65535;
            first.SendTcp(MsgType.Resume, pos.WriteTo);
            var before = saves.ReadNetworkState();
            var dropped = new VehicleNetState { Vehicle = 0, Rotation = NetQuaternion.Identity, Position = new NetVector3(409, 0, 0) };
            first.SendTcp(MsgType.Parking, dropped.WriteTo);
            first.Disconnect();
            Check(SpinWait.SpinUntil(() => world.PlayerCount == 0 &&
                !before.AsSpan().SequenceEqual(saves.ReadNetworkState()) &&
                File.ReadAllText(profile).Contains("[77,3,80"), 3000), "Последний выход сохраняет изменения без ожидания таймера и Stop");
        }
        finally { first.Disconnect(); second.Disconnect(); server.Stop(); }

        server = new GameServer(options);
        server.Start();
        try
        {
            var a = new MpConnection();
            var b = new MpConnection();
            var fleet = new VehicleNetState?[(int)VehicleId.Count];
            int products = 0, boxes = 0;
            float north = 0, south = 0, seat = 0;
            b.OnMessage += (kind, r) =>
            {
                if (kind == MsgType.Resume) south = PlayerNetState.Deserialize(r).Position.X;
                if (kind == MsgType.ExitVehicle)
                {
                    int id = r.ReadInt32();
                    if (r.ReadInt32() == -1) fleet[id] = VehicleNetState.Deserialize(r);
                }
                if (kind == MsgType.Product && ProductState.Read(r)?.Key == milk.Key) products++;
                if (kind == MsgType.ItemRelease && r.ReadString() == "loose/seat") seat = r.ReadSingle();
                if (kind == MsgType.Cargo)
                {
                    var item = CargoState.Read(r);
                    if (item?.Key == milk.Key && item.Vehicle == Boat && item.Position.X == 1) boxes++;
                }
            };
            a.OnMessage += (kind, r) => { if (kind == MsgType.Resume) north = PlayerNetState.Deserialize(r).Position.X; };
            Join(b, "South");
            Join(a, "North");
            Await(() => north != 0 && boxes != 0, a, b);
            Check(north == 77 && south == -15, "Разные точки входа после рестарта и входа в обратном порядке");
            Check(Array.TrueForAll(fleet, x => x.HasValue) && fleet[0].Value.Position.X == 409 &&
                fleet[Boat].Value.Position.X == 31 && fleet[Boat].Value.Velocity.X == 0,
                "Весь транспорт восстановлен, после обрыва водителя лодка без скорости и устаревших координат");
            Check(seat == 34 && !Field<WorldState>(server, "_world").HasItemHolder("loose/seat"),
                "При вылете с предметом в руках осталась позиция из UDP без владельца");
            Check(products == 1 && boxes == 1, "Одна покупка с положением относительно лодки");
            milk.Kind = "";
            b.SendTcp(MsgType.Product, milk.Write);
            b.SendTcp(MsgType.Cargo, cargo.Write);
            bool confirmed = false;
            a.OnMessage += (kind, r) => { if (kind == MsgType.Product) confirmed = true; };
            Await(() => confirmed, a, b);
            b.Disconnect();
            a.Disconnect();
        }
        finally { server.Stop(); }
        server = new GameServer(options);
        server.Start();
        try
        {
            Check(Field<System.Collections.IDictionary>(server, "_cargo").Count == 0 &&
                Field<System.Collections.IDictionary>(server, "_products").Count == 0,
                "Съеденный продукт и его крепление не возвращаются после перезапуска");
        }
        finally { server.Stop(); }
    }
}
