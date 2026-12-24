using System;
using System.Collections.Generic;
using MscMp.Client;
using MscMp.Client.Game;
using MscMp.Client.Net;
using MscMp.Server;
using MscMp.Shared;
using UnityEngine;

partial class Review
{
    static void CheckNewEvents(int tcp, int udp, MpConnection host, MpConnection guest, WorldState world)
    {
        var door = new InteractionState { Key = "yard/front", Open = true, Angle = true, Rotation = NetQuaternion.Identity };
        var bag = new ProductState
        {
            Key = "mp/" + Guid.NewGuid().ToString("N"),
            Kind = "ShoppingBag",
            Condition = 92,
            Items = new byte[] { 3, 0, 1 },
            Paint = new byte[] { 0, 2 },
            Rotation = NetQuaternion.Identity
        };
        var log = new List<bool>();
        var remote = new List<bool>();
        bool correctOrigins = true;
        var first = new ProductState { Key = "mp/" + Guid.NewGuid().ToString("N"),
            Kind = "Sparkplug", Socket = 3, Rotation = NetQuaternion.Identity, Tightness = 8, Resource = 96 };
        var second = new ProductState { Key = "mp/" + Guid.NewGuid().ToString("N"),
            Kind = "Sparkplug", Socket = 3, Rotation = NetQuaternion.Identity, Tightness = 8, Resource = 90 };
        var arrivals = new Dictionary<string, byte>();
        int delivered = 0, shelf = -1;
        string stockKey = "Milk";
        bool vehicle = false;
        void Observe(MsgType type, PacketReader r)
        {
            if (type == MsgType.Interaction)
            {
                var state = InteractionState.Read(r);
                remote.Add(state.Open);
                correctOrigins &= state.Origin == (state.Open ? host.PlayerId : guest.PlayerId);
            }
            if (type == MsgType.Stock && r.ReadString() == stockKey) shelf = r.ReadInt32();
            if (type == MsgType.Product)
            {
                var product = ProductState.Read(r);
                if (product.Key == bag.Key) delivered++;
                else if (product.Kind.Length == 0) arrivals.Remove(product.Key);
                else arrivals[product.Key] = product.Socket;
            }
            if (type == MsgType.UdpVehicleState && r.ReadInt32() == host.PlayerId)
            {
                var car = VehicleNetState.Deserialize(r);
                vehicle = car.HasDrive && car.Gear == 3 && car.Rpm == 2222 && car.Steering == .5f;
            }
        }
        void Echo(MsgType type, PacketReader r)
        {
            if (type == MsgType.Interaction) log.Add(InteractionState.Read(r).Open);
        }
        host.OnMessage += Echo;
        guest.OnMessage += Observe;
        try
        {
            Await(() => host.UdpHealthy && guest.UdpHealthy, host, guest);
            Check(host.UdpHealthy && guest.UdpHealthy, "UDP подтверждается без движения персонажей");
            host.SendTcp(MsgType.Interaction, w => { door.Write(w); w.WriteInt32(guest.PlayerId); });
            door.Open = false;
            guest.SendTcp(MsgType.Interaction, door.Write);
            host.SendTcp(MsgType.Product, bag.Write);
            host.SendTcp(MsgType.Stock, w => w.WriteString(stockKey).WriteInt32(0).WriteInt32(1));
            guest.SendTcp(MsgType.Stock, w => w.WriteString(stockKey).WriteInt32(0).WriteInt32(1));
            host.SendTcp(MsgType.Clock, w => new WeatherState { Type = 1, X = -100, Z = 2, Speed = -4, Rotation = 120 }.Write(w.WriteSingle(1439).WriteByte(7)));
            Await(() => shelf == 2 && remote.Count == 2 && log.Count == 2 && delivered == 1 && guest.ServerDay == 7, host, guest);
            Check(shelf == 2, "Два покупателя одновременно сняли с полки по одной упаковке");
            Check(remote[0] == log[0] && remote[1] == log[1], "Одновременные открытия и закрытия доставляются в одном порядке");
            Check(correctOrigins, "Сервер указывает реального отправителя двери даже при подмене поля в пакете");
            Check(guest.Weather?.Type == 1 && guest.Weather.X == -100, "Сервер передал тип и положение облаков");
            Check(guest.ServerClock == 1439, "Передача игрового времени и дня недели");
            guest.SendTcp(MsgType.Clock, w => w.WriteSingle(800).WriteByte(4));
            var state = new VehicleNetState
            {
                Vehicle = Boat,
                Rotation = NetQuaternion.Identity,
                HasDrive = true,
                Rpm = 2222,
                Gear = 3,
                Steering = .5f,
                Sequence = 1
            };
            host.SendUdp(MsgType.UdpVehicleState, w => w.WriteRaw(state.SerializePayload()));
            Await(() => vehicle, host, guest);
            Check(vehicle, "Передача оборотов, передачи и руля через UDP");
            host.SendTcp(MsgType.Product, first.Write);
            Await(() => arrivals.ContainsKey(first.Key), host, guest);
            guest.SendTcp(MsgType.Product, second.Write);
            Await(() => arrivals.ContainsKey(second.Key), host, guest);
            Check(arrivals[first.Key] == 3 && arrivals[second.Key] == 0,
                "В одно гнездо ставится одна свеча, второй покупатель получает исправление");
            first.Kind = "";
            host.SendTcp(MsgType.Product, first.Write);
            host.SendTcp(MsgType.Product, second.Write);
            Await(() => !arrivals.ContainsKey(first.Key) && arrivals[second.Key] == 3, host, guest);
            Check(arrivals[second.Key] == 3, "После снятия первой свечи гнездо снова доступно");
            second.Kind = "";
            host.SendTcp(MsgType.Product, second.Write);
            Await(() => arrivals.Count == 0, host, guest);
            CheckMaintenance(tcp, udp, host, guest, world);
            CheckParking(tcp, udp, host, guest, world);
            var duplicate = new MpConnection();
            try
            {
                string reason = null;
                duplicate.OnDisconnected += s => reason = s;
                duplicate.Connect("127.0.0.1", tcp, udp, "Alice", "");
                Await(() => { duplicate.Pump(); return reason != null; }, host, guest);
                Check(host.IsConnected && !duplicate.IsConnected && world.PlayerCount == 2, "Чужой вход под занятым именем не вытесняет игрока");
            }
            finally { duplicate.Disconnect(); }
            var late = new MpConnection();
            ProductState replay = null;
            bool? opened = null;
            int origin = 0;
            try
            {
                late.OnMessage += (type, r) =>
                {
                    if (type == MsgType.Product) replay = ProductState.Read(r);
                    if (type == MsgType.Interaction) { var d = InteractionState.Read(r); opened = d.Open; origin = d.Origin; }
                };
                late.Connect("127.0.0.1", tcp, udp, "Late", "");
                Await(() => replay != null && opened.HasValue, host, guest, late);
                Check(replay.Items[0] == 3 && replay.Paint[1] == 2 && replay.Key == bag.Key && opened == remote[1],
                    "Поздний вход получает содержимое пакета и актуальную дверь");
                Check(origin == -1, "Повтор начального состояния двери не считается подтверждением локального действия");
                Check(late.ServerDay == 7 && late.ServerClock == 1439, "Гость не меняет общее время");
            }
            finally { late.Disconnect(); }
            Await(() => world.PlayerCount == 2, host, guest);
            host.SendTcp(MsgType.ItemClaim, w => w.WriteString(bag.Key));
            Await(() => world.IsItemHolder(bag.Key, host.PlayerId), host, guest);
            bag.Kind = "";
            host.SendTcp(MsgType.Product, bag.Write);
            Await(() => delivered == 2, host, guest);
            Check(!Field<Dictionary<string, ProductState>>(Field<GameServer>(world.GetPlayer(host.PlayerId).Session, "_server"), "_products").ContainsKey(bag.Key),
                "Распакованный пакет исключён из начального снимка");
            Check(!world.HasItemHolder(bag.Key), "Удаление покупки освобождает захват даже без отдельного ItemRelease");
            bag.Kind = "ShoppingBag";
            guest.SendTcp(MsgType.Product, bag.Write);
            string consumedKey = bag.Key;
            bool? reclaimed = null;
            void Confirm(MsgType kind, PacketReader packet)
            {
                if (kind == MsgType.ItemClaim && packet.ReadString() == consumedKey) reclaimed = packet.ReadBool();
            }
            guest.OnMessage += Confirm;
            guest.SendTcp(MsgType.ItemClaim, w => w.WriteString(consumedKey));
            Await(() => reclaimed.HasValue, host, guest);
            guest.OnMessage -= Confirm;
            var server = Field<GameServer>(world.GetPlayer(host.PlayerId).Session, "_server");
            Check(reclaimed == false && !Field<Dictionary<string, ProductState>>(server, "_products").ContainsKey(consumedKey),
                "Запоздалый пакет не воскрешает распакованную покупку");
            const string badKey = "test/badPose";
            int releasedBytes = -1;
            bool badTransform = false;
            void ObserveBad(MsgType kind, PacketReader reader)
            {
                if (kind == MsgType.ItemRelease && reader.ReadString() == badKey) releasedBytes = reader.Remaining;
                if (kind == MsgType.ItemTransform && reader.ReadString() == badKey) badTransform = true;
            }
            guest.OnMessage += ObserveBad;
            host.SendTcp(MsgType.ItemClaim, w => w.WriteString(badKey));
            host.SendTcp(MsgType.ItemTransform, w =>
            {
                w.WriteString(badKey);
                for (int i = 0; i < 7; i++) w.WriteSingle(0);
            });
            host.SendTcp(MsgType.ItemRelease, w =>
            {
                w.WriteString(badKey).WriteSingle(1e30f);
                for (int i = 0; i < 6; i++) w.WriteSingle(i == 5 ? 1 : 0);
            });
            Await(() => releasedBytes >= 0, host, guest);
            guest.OnMessage -= ObserveBad;
            Check(!badTransform && releasedBytes == 0 && !world.HasItemHolder(badKey),
                "Некорректный поворот и координаты не переданы, предмет освобождён");
            bag.Kind = "Milk";
            bag.Key = "mp/" + Guid.NewGuid().ToString("N");
            host.SendTcp(MsgType.Product, bag.Write);
            Await(() => delivered == 3, host, guest);
            var menu = new MscMpClient();
            Call(menu, "InitComponents");
            var conn = Field<MpConnection>(menu, "_conn");
            try
            {
                conn.Connect("127.0.0.1", tcp, udp, "Return", "");
                Await(() => conn.IsConnected && !Field<bool>(menu, "_pendingSaveRequest"), host, guest, conn);
                Call(menu, "GameLoad"); Call(menu, "MenuLoad");
                Await(() => world.PlayerCount == 2, host, guest);
                Check(!conn.IsConnected, "Обычный выход в меню закрывает соединение");
                conn.Connect("127.0.0.1", tcp, udp, "Return", "");
                Await(() => conn.IsConnected, host, guest, conn);
                Check(conn.IsConnected, "Повторный вход с тем же ником после меню");
            }
            finally { conn.Disconnect(); }
            Await(() => world.PlayerCount == 2, host, guest);
        }
        finally { host.OnMessage -= Echo; guest.OnMessage -= Observe; }
    }

    static void CheckParking(int tcp, int udp, MpConnection host, MpConnection guest, WorldState world)
    {
        var sender = new VehicleSync(host);
        var boat = VehicleRegistry.Body;
        var old = boat.position;
        boat.position = new Vector3(14, 0, 7);
        boat.rotation = new Quaternion(0, 0, 0, 1);
        sender.HandleOwnership(Boat, host.PlayerId);
        sender.NotifyExit(Boat);
        Await(() => world.GetVehicleOwner(Boat) == -1, host, guest);
        var late = new MscMpClient();
        Call(late, "InitComponents");
        var conn = Field<MpConnection>(late, "_conn");
        var vehicles = Field<VehicleSync>(late, "_vehicles");
        try
        {
            conn.Connect("127.0.0.1", tcp, udp, "Marina", "");
            Await(() => conn.IsConnected && !Field<bool>(late, "_pendingSaveRequest"), host, guest, conn);
            boat.position = Vector3.zero;
            Call(late, "GameLoad");
            vehicles.Update(.1f);
            Check(boat.position.x == 14 && vehicles.Driver(Boat) == -1,
                "Поздний вход получает положение припаркованной лодки без водителя");
            boat.position = old;
            vehicles.Update(.1f);
            Check(boat.position.x == old.x, "После парковки лодку можно сдвинуть снова");
            host.SendTcp(MsgType.EnterVehicle, w => w.WriteInt32(Boat).WriteByte((byte)SeatKind.Driver));
            Await(() => vehicles.Driver(Boat) == host.PlayerId, host, guest, conn);
            var forged = new VehicleNetState { Vehicle = Boat, Rotation = NetQuaternion.Identity, Position = new NetVector3(77, 0, 0) };
            guest.SendTcp(MsgType.ExitVehicle, w => forged.WriteTo(w.WriteInt32(Boat)));
            bool answered = false;
            void Confirm(MsgType kind, PacketReader reader)
            {
                if (kind == MsgType.ItemClaim && reader.ReadString() == "parking/order") answered = true;
            }
            guest.OnMessage += Confirm;
            guest.SendTcp(MsgType.ItemClaim, w => w.WriteString("parking/order"));
            Await(() => answered, host, guest, conn);
            guest.OnMessage -= Confirm;
            guest.SendTcp(MsgType.ItemRelease, w => w.WriteString("parking/order"));
            Check(world.GetVehicleOwner(Boat) == host.PlayerId, "Чужой игрок не может припарковать лодку водителя");
            forged.Velocity = new NetVector3(3, 0, 0);
            host.SendTcp(MsgType.ExitVehicle, w => forged.WriteTo(w.WriteInt32(Boat)));
            Await(() => vehicles.Driver(Boat) < 0, host, guest, conn);
            vehicles.Update(.1f);
            Check(boat.position.x == old.x, "На ходу парковочная позиция не применяется");
            var server = Field<GameServer>(world.GetPlayer(host.PlayerId).Session, "_server");
            var latest = Field<Dictionary<int, VehicleNetState>>(server, "_parked")[Boat];
            Check(latest.Position.X == 77 && latest.Velocity.X == 0,
                "Повторная поездка заменяет прежнюю парковку последней позицией без скорости");
            host.SendTcp(MsgType.EnterVehicle, w => w.WriteInt32(Boat).WriteByte((byte)SeatKind.Driver));
            Await(() => vehicles.Driver(Boat) == host.PlayerId, host, guest, conn);
        }
        finally { conn.Disconnect(); }
        Await(() => world.PlayerCount == 2, host, guest);
    }

    // Deterministic virtual-time replay, independent of OS timer granularity.
    // These are receiver tests, not latency measurements of a real network.
    static void CheckNetworkMatrix(MpConnection conn)
    {
        var single = LocalServer.LaunchOptions("server", "qa", "", true);
        var dual = LocalServer.LaunchOptions("server", "qa", "", false);
        Check(single.Arguments.Contains("--shared-car") && !dual.Arguments.Contains("--shared-car") &&
            single.EnvironmentVariables["MSCMP_WORLD"] == "world-shared" &&
            dual.EnvironmentVariables["MSCMP_WORLD"] == "world", "Домашние режимы используют разные миры и профили");
        float oldTime = Time.time;
        var stream = new RemoteVehicleState { VehicleId = Boat };
        var boat = new VehicleNetState
        {
            Vehicle = Boat, Rotation = NetQuaternion.Identity, Flags = VehicleFlags.Anchored,
            Velocity = new NetVector3(10, 0, 0), Position = new NetVector3(33, 0, 0)
        };
        Time.time = 10;
        stream.Push(boat);
        Time.time += .1f;
        boat.Sequence++;
        stream.Push(boat);
        Check(stream.Sample(Time.time + .2f)?.Position.X == 33, "Лодка на якоре не продвигается по старой скорости");
        Time.time += 2;
        boat.Sequence++;
        stream.Push(boat);
        Check(!stream.Sample(Time.time).HasValue, "После обрыва не смешиваются старые и новые позиции транспорта");
        Time.time += 2;
        boat.Sequence = 0;
        stream.Push(boat);
        Time.time += .08f;
        boat.Sequence++;
        stream.Push(boat);
        Check(stream.Sample(Time.time).HasValue, "После паузы можно заново начать нумерацию пакетов");
        Time.time = oldTime;
        var sample = PlayerNetState.Create();
        sample.Flags = PlayerFlags.Crouch | PlayerFlags.Low | PlayerFlags.Smoking;
        sample.Model = 6; sample.Outfit = 11; sample.Tint = 18; sample.Look = 65;
        var data = sample.SerializePayload();
        using (var rd = new PacketReader(data, 0, data.Length))
        {
            var copy = PlayerNetState.Deserialize(rd);
            Check(copy.Flags == sample.Flags && copy.Look == 65 && copy.Tint == 18 && copy.Outfit == 11 && copy.Model == 6 && rd.Remaining == 0,
                "Позы и одежда проходят через пакет игрока");
        }
        bool rejected = false;
        using (var rd = new PacketReader(BitConverter.GetBytes(int.MaxValue), 0, 4))
            try { rd.ReadBytes(); } catch (System.IO.EndOfStreamException) { rejected = true; }
        Check(rejected, "Короткий пакет не вызывает выделения заявленного буфера");
        float saved = Time.time;
        int runs = 0, bad = 0;
        var random = new Random(412);
        foreach (int latency in new[] { 0, 30, 60, 100, 150, 250, 500 })
            foreach (int loss in new[] { 0, 1, 3, 5, 10 })
                foreach (int fps in new[] { 30, 60, 120, 144 })
                {
                    const string name = "chair";
                    var sync = new ItemSync(conn);
                    var chair = new GameObject(name) { Body = new Rigidbody() };
                    sync.Register(chair, name);
                    sync.HandleRemoteClaim(name, 141);
                    var packets = new List<(float arrival, int index)>();
                    for (int i = 1; i <= 180; i++)
                    {
                        if (random.Next(100) < loss) continue;
                        float at = i / 15f + latency * .0005f + random.Next(100) * .001f;
                        packets.Add((at, i));
                        if (i % 11 == 0) packets.Add((at + .11f, i));
                    }
                    packets.Sort();
                    float last = 0;
                    int k = 0;
                    bool valid = true;
                    for (int frame = 0; frame < 13 * fps; frame++)
                    {
                        Time.time = frame / (float)fps;
                        while (k < packets.Count && packets[k].arrival <= Time.time)
                        {
                            int i = packets[k++].index;
                            sync.HandleRemoteTransform(name, new Vector3(i * .01f, 0, 0), new Quaternion(0, 0, 0, 1), 141, (ushort)(65480 + i));
                        }
                        sync.Update(1f / fps);
                        if (chair.Body.position.x + .0001f < last || !float.IsFinite(chair.Body.position.x)) valid = false;
                        last = chair.Body.position.x;
                    }
                    int newest = 0;
                    foreach (var packet in packets) newest = Math.Max(newest, packet.index);
                    sync.HandleRemoteRelease(name);
                    if (!valid || Math.Abs(last - newest * .01f) > .001f || chair.Body.isKinematic) bad++;
                    runs++;
                }
        Time.time = saved;
        Check(bad == 0, "Виртуальная сеть: " + runs + " сочетаний RTT, потерь, jitter и FPS, с дубликатами и переходом 65535. Сбоев " + bad);
    }
}
