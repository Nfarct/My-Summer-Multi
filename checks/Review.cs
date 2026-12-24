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

partial class Review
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
        Check(players.DescribePeers().Contains("ждём координаты"), "F8 отличает загружающегося игрока от игрока рядом");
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
        Check(root.activeSelf, "Водитель остаётся виден в транспорте");
        Check(players.DescribePeers().Contains("водитель Boat"), "F8 показывает водителя лодки");
        players.NotifyExitVehicle(10, Boat);
        players.Update(0.1f);
        Check(root.activeSelf, "После выхода из транспорта игрок снова виден");
        float now = Time.time;
        Time.time += 2;
        Check(players.DescribePeers().Contains("нет новых координат"), "F8 предупреждает об остановке сетевых координат");
        state.Sequence++;
        state.Position = new NetVector3(10, 0, 7);
        players.HandleState(10, state);
        Time.time += .08f;
        state.Sequence++;
        state.Position = new NetVector3(500, 0, 7);
        players.HandleState(10, state);
        players.Update(.08f);
        Check(root.transform.position.x == 500 && !players.DescribePeers().Contains("нет новых координат"),
            "После телепорта нет перелёта аватара через карту, координаты восстановились");
        Time.time += 2;
        state.Sequence = 0;
        state.Position = new NetVector3(14, 0, 7);
        players.HandleState(10, state);
        players.Update(.08f);
        Check(root.transform.position.x == 14, "После долгой паузы аватар принимает новую нумерацию поз");
        players.HandleDeath(10, true);
        state.Sequence = 3;
        players.HandleState(10, state);
        players.HandleDeath(10, false);
        players.Update(.08f);
        Check(!root.activeSelf, "Старая поза не появляется после возрождения до новых координат");
        state.Sequence = 4;
        state.Position = new NetVector3(15, 0, 7);
        players.HandleState(10, state);
        players.Update(.08f);
        Check(root.activeSelf && root.transform.position.x == 15, "Первая свежая поза после возрождения применяется сразу");
        Time.time = now;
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
        local.transform.rotation = new Quaternion(0,0,0,1);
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
                receiver.Update(.016f);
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
        float oldTime = Time.time;
        receiver.HandleRemoteTransform(key, new Vector3(12, 0, 0), default, a.PlayerId, 120);
        Time.time += 2;
        receiver.HandleRemoteTransform(key, new Vector3(13, 0, 0), default, a.PlayerId, 0);
        Check(remote.Body.position.x == 13, "Предмет обновляет позицию после паузы и сброса нумерации пакетов");
        Time.time = oldTime;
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

    static void CheckLateJoin(int tcp, int udp, MpConnection sender, MpConnection observer, WorldState world)
    {
        const string key = "items/spanner set(itemx)#0";
        const string seat = "seat driver(Clone)_MP2#10";
        void Mount(PacketWriter w)
        {
            w.WriteString(seat);
            for (int i = 0; i < 7; i++) w.WriteSingle(i == 6 ? 1f : 0f);
            w.WriteByte(1).WriteByte(2).WriteByte(1).WriteByte(3);
        }
        sender.SendTcp(MsgType.ItemClaim, w => w.WriteString(seat));
        Await(() => world.IsItemHolder(seat, sender.PlayerId), sender, observer);
        sender.SendTcp(MsgType.ItemTransform, Mount);
        sender.SendTcp(MsgType.ItemRelease, w => w.WriteString(seat));
        Await(() => !world.HasItemHolder(seat), sender, observer);
        // An update from a non-holder must not replace the last settled position.
        observer.SendTcp(MsgType.ItemRelease, w => {
            w.WriteString(key).WriteSingle(99);
            for (int i = 0; i < 6; i++) w.WriteSingle(0);
        });
        var late = new MscMpClient();
        Call(late, "InitComponents");
        var conn = Field<MpConnection>(late, "_conn");
        try
        {
            conn.Connect("127.0.0.1", tcp, udp, "Late", "");
            Await(() => conn.IsConnected && !Field<bool>(late, "_pendingSaveRequest"), sender, observer, conn);
            var items = Field<ItemSync>(late, "_items");
            var remote = new GameObject("spanner set(itemx)") { Body = new Rigidbody() };
            // GameLoad clears references to the previous scene before registration.
            items.Clear();
            items.Register(remote, key);
            items.Update(0.1f);
            Check(remote.Body.position.x == 16 && !remote.Body.isKinematic,
                "Поздний вход до сохранения восстанавливает последнюю позу после загрузки сцены");
            remote.Body.position = new Vector3(18, 0, 0);
            items.Update(0.1f);
            Check(remote.Body.position.x == 18, "Повторный кадр не возвращает предмет к старой позиции");
        }
        finally { conn.Disconnect(); }
        Await(() => world.PlayerCount == 2, sender, observer);

        var raw = new MpConnection();
        bool mounted = false;
        raw.OnMessage += (type, r) =>
        {
            if (type != MsgType.ItemTransform || r.ReadString() != seat) return;
            for (int i = 0; i < 7; i++) r.ReadSingle();
            mounted = r.ReadByte() == 1 && r.ReadByte() == 2 && r.ReadByte() == 1 && r.ReadByte() == 3;
        };
        try
        {
            raw.Connect("127.0.0.1", tcp, udp, "Late", "");
            Await(() => mounted, sender, observer, raw);
            Check(!world.HasItemHolder(seat), "Стадия болта и вторая машина переданы без фиктивного захвата");
        }
        finally { raw.Disconnect(); }
        Await(() => world.PlayerCount == 2, sender, observer);
        // Detach, then drop elsewhere. A joining client may still have the
        // installed part from an older base save.
        sender.SendTcp(MsgType.ItemClaim, w => w.WriteString(seat));
        sender.SendTcp(MsgType.ItemTransform, w =>
        {
            w.WriteString(seat);
            for (int i = 0; i < 7; i++) w.WriteSingle(i == 6 ? 1f : 0f);
            w.WriteByte(1).WriteByte(0).WriteByte(1).WriteByte(0);
        });
        sender.SendTcp(MsgType.ItemRelease, w =>
        {
            w.WriteString(seat).WriteSingle(23);
            for (int i = 1; i < 7; i++) w.WriteSingle(i == 6 ? 1f : 0f);
        });
        bool ordered = false;
        void Sync(MsgType type, PacketReader packet) { if (type == MsgType.Pong) ordered = true; }
        sender.OnMessage += Sync;
        sender.SendTcp(MsgType.Ping, w => w.WriteInt64(901));
        Await(() => ordered, sender, observer);
        sender.OnMessage -= Sync;
        var post = new MscMpClient();
        Call(post, "InitComponents");
        var again = Field<MpConnection>(post, "_conn");
        try
        {
            again.Connect("127.0.0.1", tcp, udp, "Late", "");
            Await(() => again.IsConnected && !Field<bool>(post, "_pendingSaveRequest"), sender, observer, again);
            var items = Field<ItemSync>(post, "_items");
            var remote = new GameObject("seat driver") { Body = new Rigidbody() };
            items.Register(remote, seat);
            var index = Field<System.Collections.IDictionary>(items, "_items");
            var entry = index[seat];
            var mount = new PartMount { Installed = true };
            entry.GetType().GetField("Mount").SetValue(entry, mount);
            items.Update(.1f);
            Check(!mount.Installed, "При входе старая копия сиденья снимается с машины");
            Check(remote.Body.position.x == 23, "Снятое сиденье появляется там, где его оставили после переноса");
            mount.Pending = true;
            items.HandleRemoteTransform(seat, new Vector3(88, 0, 0), new Quaternion());
            Check(remote.Body.position.x == 23, "Запоздалая позиция руки не сдвигает деталь во время установки");
            remote.transform.parent = GameAccess.Player.transform;
            items.Update(.1f);
            Check(!(bool)entry.GetType().GetField("ClaimPending").GetValue(entry), "Ожидающая крепления деталь не требует владения");
            mount.Installed = true;
            mount.Pending = false;
            items.Update(.1f);
            Check(!(bool)entry.GetType().GetField("ClaimPending").GetValue(entry), "Перенос узла не запрашивает владение каждой установленной деталью");
            remote.transform.parent = null;
            mount.Installed = false;
            items.HandleRemoteTransform(seat, new Vector3(29, 0, 0), new Quaternion());
            Check(remote.Body.position.x == 29, "После отмены установки свободная деталь снова перемещается");
        }
        finally { again.Disconnect(); }
        Await(() => world.PlayerCount == 2, sender, observer);
    }

    static int Main()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mscmp-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("USERPROFILE", dir, EnvironmentVariableTarget.Process);
        if (!Path.GetFullPath(SaveIo.SaveDir).StartsWith(dir + Path.DirectorySeparatorChar))
            throw new Exception("Проверка изоляции сейвов не прошла");
        CheckPersistence(dir);
        CheckLifecycle(dir);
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
            // Frequent polling used to mistake newly arrived bytes for EOF.
            int pongs = 0;
            void OnPong(MsgType type, PacketReader reader)
            {
                if (type == MsgType.Pong && reader.ReadInt64() == pongs) pongs++;
            }
            a.OnMessage += OnPong;
            var timer = Stopwatch.StartNew();
            int sent = 0;
            while (a.IsConnected && pongs < 512 && timer.ElapsedMilliseconds < 5000)
            {
                if (pongs == sent) a.SendTcp(MsgType.Ping, w => w.WriteInt64(sent++));
                a.Pump();
                Thread.Yield();
            }
            a.OnMessage -= OnPong;
            Check(a.IsConnected && pongs == 512, "Ответы TCP при частом опросе не разрывают соединение");

            bool dead = false;
            void OnDeath(MsgType type, PacketReader reader)
            {
                if (type == MsgType.Death && reader.ReadInt32() == b.PlayerId) dead = reader.ReadBool();
            }
            a.OnMessage += OnDeath;
            b.SendTcp(MsgType.Death, w => w.WriteBool(true));
            Await(() => dead, a, b);
            b.SendTcp(MsgType.Respawn, w => { });
            Await(() => !dead, a, b);
            Check(!world.GetPlayer(b.PlayerId).Dead, "Второй клиент получает возрождение игрока");
            a.OnMessage -= OnDeath;
            GameAccess.Player = new GameObject();
            CheckAvatar();
            CheckNewEvents(tcp,udp,a,b,world);
            CheckNetworkMatrix(a);
            Call(mod, "GameLoad");
            CheckItems(a, b, Field<ItemSync>(mod, "_items"), world);
            CheckLateJoin(tcp, udp, a, b, world);
            var chat = Field<MscMp.Client.Ui.ChatOverlay>(mod, "_chat");
            int submissions = 0, received = 0;
            string chatText = null;
            chat.OnSend += text => { submissions++; chatText = text; };
            void ReceiveChat(MsgType type, PacketReader packet)
            {
                if (type == MsgType.Chat && packet.ReadInt32() == b.PlayerId && packet.ReadString() == "Привет")
                    received++;
            }
            a.OnMessage += ReceiveChat;
            void Press(KeyCode key)
            {
                Time.frameCount++;
                Input.Pressed = key;
                try { Call(mod, "Tick"); }
                finally { Input.Pressed = null; }
            }
            void DrawKey(KeyCode key, char character = '\0')
            {
                Event.current = new Event { type = EventType.KeyDown, keyCode = key, character = character };
                chat.Draw();
            }
            void TypeText(string text)
            {
                if (chat.Typing) chat.CloseInput();
                Press(KeyCode.T);
                Time.frameCount++;
                GUI.Typed = text;
                Event.current = new Event();
                chat.Draw();
            }
            Press(KeyCode.Return);
            DrawKey(KeyCode.Return);
            Check(!chat.Typing && Event.current.type == EventType.KeyDown, "Enter оставляет чат закрытым для входа в режим вождения");
            Press(KeyCode.KeypadEnter);
            Check(!chat.Typing, "Num Enter не открывает чат");
            TypeText(" Привет ");
            Check(chat.Typing, "T открывает чат");
            Press(KeyCode.Return);
            DrawKey(KeyCode.Return);
            Check(!chat.Typing && submissions == 1 && chatText == "Привет", "Enter в Update и OnGUI отправляет сообщение один раз");
            Await(() => received == 1, a, b);
            Check(received == 1, "Второй клиент получил сообщение из открытого поля");
            foreach (var key in new[] { KeyCode.Return, KeyCode.KeypadEnter })
            {
                TypeText("Тест");
                int prev = submissions;
                DrawKey(key);
                Check(!chat.Typing && chatText == "Тест" && submissions == prev + 1 &&
                    Event.current.type == EventType.Used && GUI.Focus != "mscmp_chat",
                    "IMGUI обрабатывает " + key + " до поля и снимает фокус");
            }
            foreach (char ch in new[] { '\r', '\n' })
            {
                TypeText("Символ");
                int prev = submissions;
                DrawKey(KeyCode.None, ch);
                Check(!chat.Typing && submissions == prev + 1, "Перенос строки без KeyCode " + (int)ch);
            }
            TypeText("   ");
            int oldCount = submissions;
            DrawKey(KeyCode.Return);
            Check(!chat.Typing && submissions == oldCount, "Пустой Enter закрывает поле без отправки");
            TypeText("Отменить");
            DrawKey(KeyCode.Escape);
            Check(!chat.Typing && submissions == oldCount, "Esc в OnGUI закрывает чат без отправки");
            TypeText("Отменить");
            Press(KeyCode.Escape);
            Check(!chat.Typing && submissions == oldCount, "Esc в Update закрывает чат без отправки");
            TypeText("Резерв");
            Input.inputString = "\r";
            Press(KeyCode.None);
            Input.inputString = "";
            Check(!chat.Typing && submissions == oldCount + 1, "Перенос строки из Input.inputString закрывает чат");
            if (chat.Typing) chat.CloseInput();
            a.OnMessage -= ReceiveChat;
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
            GameObject.scene.Add("TRAFFIC/Police/Checkpoints/Cops/POLICECAR1", police);
            npc.Update(0.1f);
            bool batch = false;
            b.OnMessage += (t, r) => { if (t == MsgType.NpcBatch) batch = true; };
            var teimo = new GameObject("Teimo");
            teimo.transform.position = new Vector3(15, 0, 0);
            GameObject.scene.Add("STORE/TeimoInShop", teimo);
            var audio = new GameObject("Teimo");
            GameObject.scene.Add("Teimo", audio);
            new NpcSync(a).Update(0.1f);
            Await(() => batch, a, b);
            npc.Update(0.1f);
            Check(police.transform.position.x == 0, "Если у гостя нет Teimo, Police остаётся в X=0. Получено X=" + police.transform.position.x);

            npc.Update(2.1f);
            Check(teimo.transform.position.x == 15 && audio.transform.position.x == 0 &&
                Field<Transform[]>(npc, "_npcs")[13] == teimo.transform &&
                Field<Transform[]>(npc, "_npcs")[0] == null,
                "Продавец привязан к магазину, одноимённый источник звука исключён");
            const string eastName = "TRAIN/SpawnEast/TRAIN", westName = "TRAIN/SpawnWest/TRAIN";
            var east = new GameObject("TRAIN");
            var west = new GameObject("TRAIN");
            east.transform.position = new Vector3(15, 0, 0);
            west.transform.position = new Vector3(27, 0, 0);
            GameObject.scene[eastName] = east;
            npc.Update(2.1f);
            GameObject.scene.Remove(eastName);
            east.SetActive(false);
            GameObject.scene[westName] = west;
            var trainPacket = new PacketWriter();
            trainPacket.WriteByte(1).WriteByte(12).WriteSingle(42).WriteSingle(0).WriteSingle(0)
                .WriteSingle(0).WriteSingle(0).WriteSingle(0).WriteSingle(1).WriteSingle(0);
            var trainBytes = trainPacket.ToRawArray();
            using (var tr = new PacketReader(trainBytes, 0, trainBytes.Length)) npc.HandleBatch(tr);
            npc.Update(2.1f);
            Check(east.transform.position.x == 15 && west.transform.position.x == 42,
                "После смены направления координаты получает только активный поезд");
            var currentTime = Time.time;
            Time.time += 3;
            west.transform.position = new Vector3(52, 0, 0);
            npc.Update(.1f);
            Check(west.transform.position.x == 52, "Старые пакеты не удерживают поезд после потери связи");
            Time.time = currentTime;
            GameObject.scene.Remove(westName);
            GameObject.scene.Remove("STORE/TeimoInShop");
            GameObject.scene.Remove("TRAFFIC/Police/Checkpoints/Cops/POLICECAR1");
            GameObject.scene.Remove("Teimo");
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
            bad.SendTcp(MsgType.Vitals, w => w.WriteSingle(1).WriteSingle(2).WriteSingle(37)
                .WriteSingle(4).WriteSingle(5).WriteSingle(6));
            Await(() => world.GetPlayer(bad.PlayerId)?.Vitals.Hunger == 37, bad, b);
            server.Stop();
            var restored = new GameServer(options);
            Check(Field<System.Collections.Generic.Dictionary<string,byte[]>>(restored,"_maintenance").ContainsKey("0:Fluid/Motor/Oilpan/Oil") &&
                Field<System.Collections.Generic.Dictionary<int,byte[]>>(restored,"_body").ContainsKey(2) &&
                Field<System.Collections.Generic.Dictionary<string,byte[]>>(restored,"_ignition").Count == 0 &&
                !Field<TowLink>(restored,"_tow").Attached, "После перезапуска сохранены масло и кузов, трос и зажигание сброшены");
            Check(Field<System.Collections.Generic.Dictionary<string,byte[]>>(restored,"_doors").ContainsKey("yard/front"),
                "После перезапуска восстановлено последнее положение двери");
            Check(Field<System.Collections.Generic.Dictionary<string,ProductState>>(restored,"_products").Count == 1,
                "Снимок мира сохраняет неиспользованные покупки");
            Check(world.PlayerCount == 0, "При остановке сервера завершены обе сессии");
            Check(Field<System.Collections.Generic.Dictionary<string,int>>(restored,"_stock")["Milk"]==2,
                "При перезапуске сохранена полка магазина");
            var snapshotFile=Path.Combine(dir,"world","network.v1");
            var bytes=File.ReadAllBytes(snapshotFile);
            bytes[bytes.Length-1]^=1;
            File.WriteAllBytes(snapshotFile,bytes);
            var damaged=new GameServer(options);
            Check(Field<System.Collections.Generic.Dictionary<string,byte[]>>(damaged,"_doors").Count==0 &&
                new SaveManager(dir,"world").LoadAll().Count>0, "Повреждённый сетевой снимок не портит базовый мир");
            var restarted = new WorldState(options);
            var restoredPlayer = restarted.AddPlayer("Test", null, out _);
            Check(restoredPlayer != null && restoredPlayer.Vitals.Hunger == 37,
                "Сразу после остановки восстановлен последний профиль");
            bad.Disconnect();
        }
        finally
        {
            a.Disconnect(); b.Disconnect();
            server.Stop();
            if (failures == 0 && world.PlayerCount == 0 && Directory.Exists(dir))
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }
        Console.WriteLine("Нарушено ожиданий: " + failures);
        return failures == 0 ? 0 : 1;
    }
}
