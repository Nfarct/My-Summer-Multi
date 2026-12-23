using System;
using System.Collections.Generic;
using MscMp.Client.Net;
using MscMp.Server;
using MscMp.Shared;

partial class Review
{
    static void CheckMaintenance(int tcp, int udp, MpConnection host, MpConnection guest, WorldState world)
    {
        Check(MscMp.Client.Game.ItemSync.PartIndex("crankshaft(Clone)", 0) == 85 &&
              MscMp.Client.Game.ItemSync.PartIndex("headers(Clone)", 7) == 99 &&
              MscMp.Client.Game.ItemSync.PartIndex("carburator(Clone)", 40) == 80 &&
              MscMp.Client.Game.ItemSync.PartIndex("door left(Clone)", 19) == 3,
              "Частично собранная машина сохраняет ключи двигателя и кузова");
        Check(MscMp.Client.Game.ItemSync.PartIndex("disc brake(Clone)", 32) == 32 &&
              MscMp.Client.Game.ItemSync.PartIndex("battery(Clone)", -1) == -1 &&
              MscMp.Client.Game.ItemSync.PartIndex("custom(Clone)", -1) == -1,
              "Одинаковые и неизвестные детали не получают чужой ключ");
        ProductState Product(string kind, byte socket, float tightness, float resource)
        {
            using var buffer = new PacketWriter();
            new ProductState { Key = "mp/" + Guid.NewGuid().ToString("N"), Kind = kind,
                Socket = socket, Rotation = NetQuaternion.Identity, Tightness = tightness, Resource = resource }.Write(buffer);
            var bytes = buffer.ToRawArray();
            using var reader = new PacketReader(bytes, 0, bytes.Length);
            return ProductState.Read(reader);
        }
        Check(Product("Sparkplug", 5, 8, 92)?.Resource == 92 &&
            Product("Oilfilter", 6, 4, 1)?.Tightness == 4 &&
            Product("Alternatorbelt", 7, 0, 50)?.Socket == 7 &&
            Product("Battery", 1, 0, 145)?.Resource == 145 &&
            Product("Milk", 0, 0, 0)?.Socket == 0,
            "Передача крепления, затяжки и состояния расходников, совместимость с обычным товаром");
        Check(Product("Sparkplug", 6, 8, 92) == null && Product("Milk", 1, 0, 0) == null &&
            Product("Battery", 1, 0, float.NaN) == null && Product("Sparkplug", 2, 9, 87) == null &&
            Product("Oilfilter", 6, -1, 0) == null && Product("Alternatorbelt", 7, 0, 101) == null,
            "Чужие крепления и недопустимые параметры расходников отклоняются");
        var oil = new ServiceValue { Key = "Fluid/Motor/Oilpan/Oil", Value = 2.75f };
        var dial = new ServiceValue { Vehicle = ServiceValue.World, Key = "Stove/Power1", Value = 51.4f };
        var engine = new ServiceValue { Key = "Engine/Key", Value = 2 };
        var patch = new BodyPatch { Page = 2, Offset = new short[BodyPatch.Block * 3] };
        patch.Offset[7] = -45;
        var link = new TowLink { A = 1, B = 10 };
        var towed = new VehicleNetState { Vehicle = 5, Position = new NetVector3(19, 0, 3), Rotation = NetQuaternion.Identity, Sequence = 42 };
        var seen = new Dictionary<string, float>();
        int pulled = 0, responses = 0, depth = 0;
        bool parked = false;
        TowLink rope = TowLink.Empty;
        void Observe(MsgType type, PacketReader packet)
        {
            if (type == MsgType.ExitVehicle && packet.ReadInt32() == 5 && packet.ReadInt32() == -1)
                parked = VehicleNetState.Deserialize(packet).Position.X == 19;
            if (type == MsgType.Tow) { rope = TowLink.Read(packet); responses++; }
            if (type == MsgType.Service)
            {
                var value = ServiceValue.Read(packet, true);
                seen[value.Id] = value.Value;
            }
            if (type == MsgType.BodyPatch) depth = BodyPatch.Read(packet).Offset[7];
            if (type == MsgType.UdpTowed && packet.ReadInt32() == guest.PlayerId &&
                VehicleNetState.Deserialize(packet).Vehicle == 5) pulled++;
        }
        host.OnMessage += Observe;
        try
        {
            guest.SendTcp(MsgType.Service, engine.Write);
            guest.SendTcp(MsgType.BodyPatch, patch.Write);
            guest.SendTcp(MsgType.Service, dial.Write);
            guest.SendTcp(MsgType.Service, oil.Write);
            Await(() => seen.ContainsKey(oil.Id), host, guest);
            Check(seen.TryGetValue(dial.Id, out float power) && power == dial.Value &&
                new ServiceValue { Vehicle = ServiceValue.World, Key = "Well/5", Value = 4.91f }.Valid() &&
                !new ServiceValue { Vehicle = ServiceValue.World, Key = "Well/5", Value = 6 }.Valid() &&
                !new ServiceValue { Vehicle = ServiceValue.World, Key = "Well/6", Value = 2 }.Valid() &&
                !new ServiceValue { Vehicle = ServiceValue.World, Key = "Stove/Power5", Value = 1 }.Valid() &&
                !new ServiceValue { Vehicle = ServiceValue.World, Key = "Sauna/Timer", Value = 400 }.Valid() &&
                !new ServiceValue { Vehicle = ServiceValue.World, Key = "Sauna/Timer", Value = float.NaN }.Valid() &&
                !new ServiceValue { Vehicle = 0, Key = "Stove/Power1", Value = 1 }.Valid(),
                "Настройки дома передаются только для известных регуляторов и допустимых углов");
            Check(seen[oil.Id] == oil.Value && depth == 0 && !seen.ContainsKey(engine.Id),
                "Второй механик доливает масло, но не подменяет зажигание или вмятины чужой симуляции");
            guest.SendTcp(MsgType.EnterVehicle, w => w.WriteInt32(0).WriteByte((byte)SeatKind.Driver));
            guest.SendTcp(MsgType.Service, engine.Write);
            guest.SendTcp(MsgType.BodyPatch, patch.Write);
            guest.SendTcp(MsgType.Tow, link.Write);
            Await(() => rope.Attached, host, guest);
            Check(seen.TryGetValue(engine.Id, out float key) && key == 2 && depth == -45 && rope.Other(0) == 5,
                "Водитель передаёт зажигание, вмятину и сцепку");
            guest.SendUdp(MsgType.UdpTowed, towed.WriteTo);
            Await(() => pulled > 0, host, guest);
            Check(pulled == 1, "Поза буксируемой машины передаётся от тягача");
            var previous = responses;
            host.SendTcp(MsgType.Tow, TowLink.Empty.Write);
            Await(() => responses > previous, host, guest);
            Check(rope.Attached && rope.Revision == 1, "Устаревший запрос не срывает трос");
            host.OnMessage -= Observe;
            var extra = new MpConnection();
            try
            {
                seen.Clear();
                depth = 0;
                rope = TowLink.Empty;
                extra.OnMessage += Observe;
                extra.Connect("127.0.0.1", tcp, udp, "Mechanic", "");
                Await(() => rope.Attached, host, guest, extra);
                Check(seen.TryGetValue(dial.Id, out float replay) && replay == dial.Value,
                    "Поздний вход получает положение регулятора плиты");
                Check(parked, "После буксировки поздний игрок получает новую стоянку");
                Check(depth == -45 && seen[oil.Id] == oil.Value && seen[engine.Id] == 2,
                    "Поздний вход получает жидкости, зажигание, трос и вмятину");
            }
            finally { extra.Disconnect(); }
            Await(() => world.PlayerCount == 2, host, guest);
            host.OnMessage += Observe;
            var detach = TowLink.Empty;
            detach.Revision = rope.Revision;
            guest.SendTcp(MsgType.Tow, detach.Write);
            guest.SendTcp(MsgType.ExitVehicle, w => w.WriteInt32(0));
            Await(() => !rope.Attached && world.GetVehicleOwner(0) < 0, host, guest);
            Check(rope.Revision == 2 && rope.Other(0) == -1, "После снятия троса буксировка прекращается");
            Check(new ServiceValue { Key = "Timing/Distributor", Value = 14.5f }.Valid() &&
                !new ServiceValue { Key = "Timing/Distributor", Value = -1 }.Valid() &&
                !new ServiceValue { Key = "Timing/Distributor", Value = 21 }.Valid() &&
                !new ServiceValue { Vehicle = 1, Key = "Timing/Distributor", Value = 7 }.Valid(),
                "Угол зажигания ограничен диапазоном штатного трамблёра");
            Check(new ServiceValue { Key = "Timing/CamshaftGear", Value = 355 }.Valid() &&
                new ServiceValue { Key = "Timing/GearMesh", Value = 180 }.Valid() &&
                !new ServiceValue { Key = "Timing/GearMesh", Value = -1 }.Valid() &&
                !new ServiceValue { Key = "Timing/CamshaftGear", Value = 365 }.Valid() &&
                !new ServiceValue { Vehicle = 1, Key = "Timing/CamshaftGear", Value = 90 }.Valid(),
                "Угол шестерни распредвала ограничен оборотом и общей базой деталей");
            Check(new ServiceValue { Key = "Terminal/Starter", Value = 8 }.Valid() &&
                !new ServiceValue { Key = "Terminal/Starter", Value = 9 }.Valid() &&
                !new ServiceValue { Key = "Terminal/Positive", Value = 4.5f }.Valid(),
                "Затяжка провода ограничена восемью целыми шагами");
            using (var buffer = new PacketWriter())
            {
                patch.Offset[7] = 501;
                patch.Write(buffer);
                byte[] bytes = buffer.ToRawArray();
                using var bad = new PacketReader(bytes, 0, bytes.Length);
                using var shortBlock = new PacketReader(bytes, 0, bytes.Length - 1);
                Check(BodyPatch.Read(bad) == null && BodyPatch.Read(shortBlock) == null,
                    "Отброшены слишком глубокая вмятина и обрезанный блок");
            }
            Check(!new ServiceValue { Key = oil.Key, Value = float.NaN }.Valid() &&
                !new ServiceValue { Key = "Wire/unknown", Value = 3 }.Valid() &&
                !new TowLink { A = 0, B = 1 }.Valid(), "Проверка диапазонов и запрет сцепки с собой");
        }
        finally { host.OnMessage -= Observe; }
    }
}
