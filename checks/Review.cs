using System;
using System.IO;
using System.Threading;
using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using MscMp.Shared;
using MscMp.Server;
using MscMp.Client;
using MscMp.Client.Net;
using MscMp.Client.Save;
using MscMp.Client.Game;
using UnityEngine;

class Review
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    const int Boat = (int)VehicleId.Boat;
    static int failures;
    static T Field<T>(object o, string key) => (T)o.GetType().GetField(key, Private).GetValue(o);
    static void Call(object o, string method) => o.GetType().GetMethod(method, Private).Invoke(o, null);
    static void Check(bool ok, string description)
    {
        if (!ok) failures++;
        Console.WriteLine((ok ? "PASS " : "FAIL ") + description);
    }
    static void Await(Func<bool> done, params MpConnection[] clients)
    {
        var sw = Stopwatch.StartNew();
        do
        {
            foreach (var c in clients) { c.Pump(); if (!c.IsConnected && !c.IsConnecting) throw new Exception("Connection failed"); }
            if (done()) return;
            Thread.Sleep(5);
        } while (sw.ElapsedMilliseconds < 3500);
        throw new TimeoutException("Ожидание события на loopback");
    }
    static void CheckAvatar()
    {
        var humans = new GameObject("HUMANS");
        var walkers = new GameObject("Walkers");
        var npc = new GameObject("Walker");
        var model = new GameObject("Char");
        GameObject.scene.Add("HUMANS", humans);
        humans.transform.Children["Randomizer/Walkers"] = walkers.transform;
        walkers.transform.Children["Walker"] = npc.transform;
        npc.transform.Children["Pivot/Char"] = model.transform;
        model.transform.Children["bodymesh"] = new GameObject("bodymesh").transform;
        var players = new RemotePlayerManager();
        UnityEngine.Object.LastSource = null;
        players.AddPlayer(10, "Other");
        players.Update(0.1f);
        Check(UnityEngine.Object.LastSource == null, "Аватар ждёт первого пакета с координатами");
        var state = PlayerNetState.Create();
        state.Position = new NetVector3(3, 0, 7);
        players.HandleState(10, state);
        players.Update(0.1f);
        Check(UnityEngine.Object.LastSource == model, "Аватар использует тело пешехода без инструментов PLAYER");
        var root = UnityEngine.Object.LastClone.transform.parent.gameObject;
        Check(root.activeSelf && root.transform.position.x == 3 && root.transform.position.z == 7,
            "Аватар активен в полученной позиции");
        players.NotifyEnterVehicle(10, Boat);
        players.Update(0.1f);
        Check(!root.activeSelf, "Водитель скрыт в транспорте");
        players.NotifyExitVehicle(10, Boat);
        players.Update(0.1f);
        Check(root.activeSelf, "После выхода из транспорта игрок снова виден");
        players.RemovePlayer(10);
        Check(!root.activeSelf && players.Count == 0, "После выхода с сервера аватар исчезает");
        GameObject.scene.Remove("HUMANS");
    }

    static void CheckItems(MpConnection a, MpConnection b, ItemSync receiver, WorldState world)
    {
        const string key = "items/spanner set(itemx)#0";
        var sender = new ItemSync(a);
        var local = new GameObject("spanner set(itemx)") { Body = new Rigidbody() };
        var remote = new GameObject(local.name) { Body = new Rigidbody() };
        var items = new GameObject("ITEMS");
        items.transform.Children.Add(local.name, local.transform);
        GameObject.scene.Add("ITEMS", items);
        sender.RegisterScene();
        GameObject.scene.Remove("ITEMS");
        receiver.Register(remote, key);
        bool granted = false;
        ServerMessageHandler ack = (t, r) =>
        {
            if (t != MsgType.ItemClaim) return;
            var id = r.ReadString();
            granted = r.ReadBool();
            sender.HandleClaim(id, granted, a.PlayerId);
        };
        a.OnMessage += ack;
        PlayerEquipment.Held = local;
        local.transform.position = new Vector3(7, 2, 1);
        sender.Update(0.1f);
        Await(() => granted && world.IsItemHolder(key, a.PlayerId), a, b);
        Check(!world.TryClaimItem(key, b.PlayerId), "Одновременно держать ящик может один игрок");
        void SendUntil(float x)
        {
            var next = Stopwatch.StartNew();
            sender.Update(0.1f);
            Await(() => {
                if (next.ElapsedMilliseconds > 80) { sender.Update(0.1f); next.Restart(); }
                return remote.Body.position.x == x;
            }, a, b);
        }
        SendUntil(7);
        Check(remote.Body.isKinematic, "Второй клиент получает ящик в руке без переподчинения PLAYER");
        PlayerEquipment.Held = null;
        local.Body.velocity = new Vector3(4, 0, 0);
        local.transform.position = new Vector3(9, 2, 1);
        SendUntil(9);
        Check(world.IsItemHolder(key, a.PlayerId), "Клиенты видят полёт брошенного предмета");
        local.Body.velocity = Vector3.zero;
        local.transform.position = new Vector3(11, 0, 1);
        sender.Update(0.1f);
        Await(() => remote.Body.position.x == 11 && !remote.Body.isKinematic, a, b);
        receiver.HandleRemoteTransform(key, new Vector3(55,0,0), default, a.PlayerId);
        Check(!world.IsItemHolder(key, a.PlayerId) && remote.Body.position.x == 11,
            "Конечная позиция доставлена по TCP, запоздалый UDP игнорируется");
        receiver.HandleRemoteClaim(key, a.PlayerId);
        receiver.HandleRemoteTransform(key, new Vector3(12,0,0), default, a.PlayerId);
        receiver.Reset();
        Check(!remote.Body.isKinematic, "При разрыве связи физика предмета восстанавливается");
        remote.Body.isKinematic = true;
        receiver.HandleRemoteClaim(key, a.PlayerId);
        receiver.HandleRemoteTransform(key, new Vector3(14,0,0), default, a.PlayerId);
        receiver.HandleRemoteRelease(key);
        Check(remote.Body.isKinematic, "Отпускание сохраняет штатную фиксацию предмета");
        remote.Body.isKinematic = false;
        local.transform.parent = GameAccess.Player.transform;
        local.transform.position = new Vector3(16, 0, 0);
        granted = false;
        sender.Update(0.1f);
        local.transform.parent = null;
        Await(() => granted, a, b);
        sender.Update(0.1f);
        Await(() => remote.Body.position.x == 16 && !world.IsItemHolder(key, a.PlayerId), a, b);
        Check(!remote.Body.isKinematic, "Предмет отпущен до ответа сервера без зависания захвата");
        a.OnMessage -= ack;
    }

    static int Main()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mscmp-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("USERPROFILE", dir, EnvironmentVariableTarget.Process);
        if (!Path.GetFullPath(SaveIo.SaveDir).StartsWith(dir + Path.DirectorySeparatorChar))
            throw new Exception("Проверка изоляции сейвов не прошла");
        var options = new ServerOptions { LocalHost = true, DataDir = dir, TcpPort = 0, UdpPort = 0 };
        var server = new GameServer(options);
        server.Start();
        int tcp = ((IPEndPoint)Field<TcpListener>(server, "_tcpListener").LocalEndpoint).Port;
        int udp = ((IPEndPoint)Field<UdpClient>(server, "_udp").Client.LocalEndPoint).Port;
        var world = Field<WorldState>(server, "_world");
        var a = new MpConnection(); a.OnDisconnected += Console.WriteLine;
        var mod = new MscMpClient();
        Call(mod, "InitComponents");
        var b = Field<MpConnection>(mod, "_conn");
        var vehicles = Field<VehicleSync>(mod, "_vehicles");
        var passenger = Field<PassengerController>(mod, "_passenger");
        try
        {
            a.Connect("127.0.0.1", tcp, udp, "Alice", "");
            Await(() => a.IsConnected, a);
            a.SendTcp(MsgType.EnterVehicle, w => w.WriteInt32(Boat).WriteByte((byte)SeatKind.Driver));
            Await(() => world.GetVehicleOwner(Boat) == a.PlayerId, a);
            bool snapshot = false, udpReceived = false;
            b.OnMessage += (type, r) =>
            {
                if (type == MsgType.VehicleOwnership) snapshot = true;
                if (type == MsgType.UdpPlayerState) udpReceived = true;
            };
            b.Connect("127.0.0.1", tcp, udp, "Bob", "");
            Await(() => snapshot && !Field<bool>(mod, "_pendingSaveRequest"), a, b);
            Check(b.IsConnected && a.PlayerId != b.PlayerId && snapshot, "Два клиента, поздний вход, получен VehicleOwnership");
            Await(() => world.GetPlayer(a.PlayerId)?.UdpEndPoint != null && world.GetPlayer(b.PlayerId)?.UdpEndPoint != null, a, b);
            a.SendUdp(MsgType.UdpPlayerState, w => w.WriteRaw(PlayerNetState.Create().SerializePayload()));
            Await(() => udpReceived, a, b);
            Check(udpReceived, "Состояние игрока прошло через UDP сервера");
            GameAccess.Player = new GameObject();
            CheckAvatar();
            Call(mod, "GameLoad");
            CheckItems(a, b, Field<ItemSync>(mod, "_items"), world);
            var chat = Field<MscMp.Client.Ui.ChatOverlay>(mod, "_chat");
            void Press(KeyCode key)
            {
                Input.Pressed = key;
                try { Call(mod, "Tick"); }
                finally { Input.Pressed = null; }
            }
            Press(KeyCode.Return);
            Check(!chat.Typing, "Enter оставляет чат закрытым для входа в режим вождения");
            Press(KeyCode.KeypadEnter);
            Check(!chat.Typing, "Num Enter не открывает чат");
            Press(KeyCode.T);
            Check(chat.Typing, "T открывает чат");
            Press(KeyCode.Return);
            Check(!chat.Typing && chat.Submissions == 1, "Enter отправляет сообщение в открытом чате");
            Press(KeyCode.T);
            Press(KeyCode.Escape);
            Check(!chat.Typing && chat.Submissions == 1, "Esc закрывает чат без отправки");
            Press(KeyCode.F4);
            Press(KeyCode.T);
            Check(!chat.Typing, "Ввод в меню подключения не открывает чат");
            Press(KeyCode.F4);
            Check(passenger.GetOffer() == Boat, "Водитель уже в лодке при подключении, после загрузки предлагается место. Получено " + passenger.GetOffer());
            a.SendTcp(MsgType.ExitVehicle, w => w.WriteInt32(Boat));
            Await(() => vehicles.Driver(Boat) == -1, a, b);
            a.SendTcp(MsgType.EnterVehicle, w => w.WriteInt32(Boat).WriteByte((byte)SeatKind.Driver));
            Await(() => passenger.GetOffer() == Boat, a, b);
            Check(vehicles.Driver(Boat) == a.PlayerId, "После повторной посадки водителя предложение появляется");
            void Move(ushort seq, float time)
            {
                Time.time = time;
                var st = new VehicleNetState { Vehicle = Boat, Position = new NetVector3(seq, 0, 0), Sequence = seq, Rotation = NetQuaternion.Identity };
                vehicles.HandleState(Boat, st, a.PlayerId);
                vehicles.Update(0.1f);
            }
            Move(1, 1f); Move(2, 1.1f);
            int before = VehicleRegistry.Body.moves;
            Check(before > 0, "До посадки вызывался MovePosition");
            passenger.EnterAsPassenger(Boat);
            Await(() => passenger.IsPassenger, a, b);
            Move(3, 1.2f); Move(4, 1.3f);
            Check(VehicleRegistry.Body.moves == before + 2, "После посадки применяются два новых состояния лодки. Вызовов MovePosition " + (VehicleRegistry.Body.moves - before));
            Check(!world.TrySetVehicleOwner(Boat, 100, SeatKind.Passenger, out _),
                "Второй пассажир не может занять то же место");
            passenger.Exit();
            Check(world.GetVehicleOwner(Boat) == a.PlayerId, "Водитель сохраняет владение лодкой");

            var npc = Field<NpcSync>(mod, "_npcs");
            var police = new GameObject("Police");
            GameObject.scene.Add("Police", police);
            npc.Update(0.1f);
            bool batch = false;
            b.OnMessage += (t, r) => { if (t == MsgType.NpcBatch) batch = true; };
            var teimo = new GameObject("Teimo");
            teimo.transform.position = new Vector3(15, 0, 0);
            GameObject.scene.Add("Teimo", teimo);
            new NpcSync(a).Update(0.1f);
            Await(() => batch, a, b);
            npc.Update(0.1f);
            Check(police.transform.position.x == 0, "Если у гостя нет Teimo, Police остаётся в X=0. Получено X=" + police.transform.position.x);

            int formerDriver = a.PlayerId;
            a.Disconnect();
            Await(() => world.PlayerCount == 1 && b.IsClockAuthority && vehicles.Driver(Boat) == -1, b);
            int moves = VehicleRegistry.Body.moves;
            for (ushort i = 1; i <= 2; i++)
                vehicles.HandleState(Boat, new VehicleNetState { Vehicle = Boat, Sequence = i }, formerDriver);
            vehicles.Update(0.1f);
            Check(moves == VehicleRegistry.Body.moves, "Пакеты прежнего водителя не двигают свободную лодку");
            Check(world.GetVehicleOwner(Boat) == -1 && b.IsNpcAuthority, "После отключения водителя лодка свободна, полномочия переданы");
            a.Connect("127.0.0.1", tcp, udp, "Alice", "");
            Await(() => a.IsConnected, a, b);
            Check(!a.HasFeature(2), "Без единой операции с деньгами кошелёк ещё не инициализирован. WalletKnown=" + a.HasFeature(2));
            GameAccess.MoneyFound = true;
            GameAccess.Cash = 3000;
            var wallet = new WalletController(a);
            wallet.Welcome(a.WelcomeWallet);
            wallet.OnGameLoaded();
            wallet.Update(0.1f);
            Check(GameAccess.Cash == 3000, "После повторного входа стартовые деньги сохраняются. Баланс " + GameAccess.Cash);
            Await(() => world.GetPlayer(a.PlayerId).Wallet == 3000, a, b);
            a.SendTcp(MsgType.WalletDelta, w => w.WriteSingle(-3000).WriteByte(0));
            a.SendTcp(MsgType.Vitals, w => w.WriteRaw(new VitalsState { Hunger = 23, Stress = 12 }.SerializePayload()));
            Await(() => world.GetPlayer(a.PlayerId).VitalsKnown && world.GetPlayer(a.PlayerId).Wallet == 0, a, b);
            a.Disconnect();
            Await(() => world.PlayerCount == 1, b);
            a.Connect("127.0.0.1", tcp, udp, "Alice", "");
            Await(() => a.IsConnected, a, b);
            Check(a.HasFeature(2) && a.WelcomeWallet == 0, "Реальный нулевой баланс не пополняется при входе");
            Check(world.GetPlayer(a.PlayerId).Vitals.Hunger == 23 && world.GetPlayer(a.PlayerId).Vitals.Stress == 12,
                "Свой голод и стресс восстанавливаются при входе");
            a.Disconnect();
            Await(() => world.PlayerCount == 1, b);
            var midway = RemotePlayerManager.Sample(new() {
                new RemotePlayerManager.SamplePoint { Time=1, State=PlayerNetState.Create() },
                new RemotePlayerManager.SamplePoint { Time=2, State=new PlayerNetState { Position=new NetVector3(10,0,0) } }
            }, 1.5f);
            Check(midway?.Position.X == 5, "Позиция аватара интерполируется по времени");

            Directory.CreateDirectory(SaveIo.SaveDir);
            string main = Path.Combine(SaveIo.SaveDir, "defaultES2File.txt");
            string items = Path.Combine(SaveIo.SaveDir, "items.txt");
            File.WriteAllText(main, "initial");
            File.WriteAllText(items, "old items");
            var saves = Field<SaveManager>(server, "_saves");
            saves.StoreAll(new() {
                new SaveManager.SaveFile {Name="defaultES2File.txt",Data=new byte[]{1}},
                new SaveManager.SaveFile {Name="items.txt",Data=new byte[]{2}}
            });
            Check(!saves.StoreAll(new() { new SaveManager.SaveFile { Name = "items.txt", Data = new byte[] { 3 } } }),
                "Сервер отклоняет снимок без основного файла");
            string optionsPath = Path.Combine(SaveIo.SaveDir, "options.txt");
            File.WriteAllText(optionsPath, "personal");
            using (var file = File.Open(main, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var transfer = Field<SaveTransfer>(mod, "_saveTransfer");
                Call(mod, "GameSaved");
                Await(() => !Field<bool>(transfer, "_uploading"), b);
                bool pong = false;
                b.OnMessage += (t, r) => { if (t == MsgType.Pong) pong = true; };
                b.SendTcp(MsgType.Ping, w => w.WriteInt64(123));
                Await(() => pong, b);
                Check(File.Exists(Path.Combine(dir, "world", "defaultES2File.txt")), "Если основной файл занят, сервер сохраняет прежний полный набор. Файлов сейчас " + saves.LoadAll().Count);
            }
            SaveIo.WriteAll(new() { new SaveIo.SaveFile { Name = "defaultES2File.txt", Data = new byte[] { 9 } } });
            Check(!File.Exists(items), "В установленном мире без items.txt отсутствуют старые локальные предметы");

            Check(File.ReadAllText(optionsPath) == "personal", "Личные настройки не затронуты");
            Check(File.ReadAllText(Path.Combine(Directory.GetDirectories(SaveIo.BackupRoot)[0], "items.txt")) == "old items",
                "Старые предметы перенесены в резервную копию");

            // Новый вход в меню. Локальный файл занят другой программой, резервная копия невозможна.
            b.Disconnect();
            Await(() => world.PlayerCount == 0);
            saves.StoreAll(new() { new SaveManager.SaveFile { Name = "defaultES2File.txt", Data = new byte[] { 42 } } });
            var fresh = new MscMpClient();
            Call(fresh, "InitComponents");
            b = Field<MpConnection>(fresh, "_conn");
            using (var file = File.Open(main, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                b.Connect("127.0.0.1", tcp, udp, "Bob", "");
                Await(() => b.IsConnected && Field<SaveTransfer>(fresh, "_saveTransfer").IsComplete, b);
            }
            Check(!Field<bool>(fresh, "_saveApplied") && File.ReadAllBytes(main)[0] == 9, "Ошибка установки воспроизведена, прежний локальный файл сохранился");
            Call(fresh, "GameLoad");
            bool allowed = (bool)typeof(MscMpClient).GetProperty("CanUploadSave", Private).GetValue(fresh);
            Check(!allowed, "После сбоя установки отправка старого мира заблокирована. CanUploadSave=" + allowed);
            Call(fresh, "GameSaved");
            Await(() => !Field<bool>(Field<SaveTransfer>(fresh, "_saveTransfer"), "_uploading"), b);
            bool confirmed = false;
            b.OnMessage += (t, r) => { if (t == MsgType.Pong) confirmed = true; };
            b.SendTcp(MsgType.Ping, w => w.WriteInt64(456));
            Await(() => confirmed, b);
            byte stored = File.ReadAllBytes(Path.Combine(dir, "world", "defaultES2File.txt"))[0];
            Check(stored == 42, "После сбоя установки в серверном файле остаётся 42. Прочитано " + stored);
            Call(fresh, "MenuLoad");
            Check(Field<bool>(fresh, "_saveApplied") && File.ReadAllBytes(main)[0] == 42,
                "Возврат в меню повторяет установку после снятия блокировки");
            Call(fresh, "GameLoad");
            var large = new byte[Protocol.SaveChunkSize + 3];
            large[large.Length - 1] = 88;
            File.WriteAllBytes(main, large);
            bool result = false;
            b.OnMessage += (t, r) => { if (t == MsgType.SaveResult) result = true; };
            Call(fresh, "GameSaved");
            Await(() => result, b);
            var persisted = File.ReadAllBytes(Path.Combine(dir, "world", "defaultES2File.txt"));
            Check(persisted.Length == large.Length && persisted[^1] == 88,
                "После повтора многоблочный снимок подтверждён сервером и записан целиком");
            var bad = new MpConnection();
            try { bad.Connect("127.0.0.1", 99999, udp, "Test", ""); } catch (ArgumentOutOfRangeException) { }
            bad.Pump();
            Check(!bad.IsConnecting, "После неверного TCP-порта доступно новое подключение. IsConnecting=" + bad.IsConnecting);
            bad.Connect("127.0.0.1", tcp, udp, "Test", "");
            Await(() => bad.IsConnected, bad, b);
            Check(bad.IsConnected, "С тем же экземпляром клиента удалось подключиться после ошибки");
            bad.Disconnect();
        }
        finally
        {
            a.Disconnect(); b.Disconnect();
            server.Stop();
            // The profile writer can still be finishing a disconnect on a reader thread.
            if (failures == 0 && world.PlayerCount == 0 && Directory.Exists(dir))
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }
        Console.WriteLine("Нарушено ожиданий: " + failures);
        return failures == 0 ? 0 : 1;
    }
}
