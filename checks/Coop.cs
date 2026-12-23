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
            if (type == MsgType.Product && ProductState.Read(r).Key == bag.Key) delivered++;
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
            bag.Kind = "";
            host.SendTcp(MsgType.Product, bag.Write);
            Await(() => delivered == 2, host, guest);
            Check(!Field<Dictionary<string, ProductState>>(Field<GameServer>(world.GetPlayer(host.PlayerId).Session, "_server"), "_products").ContainsKey(bag.Key),
                "Распакованный пакет исключён из начального снимка");
            bag.Kind = "Milk"; bag.Key = "mp/" + Guid.NewGuid().ToString("N");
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

    // Deterministic virtual-time replay, independent of OS timer granularity.
    // These are receiver tests, not latency measurements of a real network.
    static void CheckNetworkMatrix(MpConnection conn)
    {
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
