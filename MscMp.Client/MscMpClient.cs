using System;
using System.IO;
using UnityEngine;
using MSCLoader;
using MscMp.Shared;
using MscMp.Client.Net;
using MscMp.Client.Game;
using MscMp.Client.Save;
using MscMp.Client.Ui;

namespace MscMp.Client
{
    /// <summary>
    /// Точка входа мода (MSCLoader). Оркестрирует сеть, синхронизацию и UI.
    /// </summary>
    public class MscMpClient : Mod
    {
        public override string ID => "MscMpClient";
        public override string Name => "My Summer Multi";
        public override string Author => "MysumerMulti";
        public override string Version => "0.3.0";
        public override string Description =>
            "Мультиплеер через выделенный сервер: 2 сатсумы, раздельные кошельки/виталсы, пассажирские места.";

        // Хуки регистрируются через SetupFunction (формат MSCLoader 1.4+)
        public override void ModSetup()
        {
            SetupFunction(Setup.OnMenuLoad, MenuLoad);
            SetupFunction(Setup.OnLoad, GameLoad);
            SetupFunction(Setup.OnNewGame, NewGameStarted);
            SetupFunction(Setup.OnSave, GameSaved);
            SetupFunction(Setup.Update, Tick);
            SetupFunction(Setup.OnGUI, DrawUi);
        }

        // ---------- настройки ----------
        private MpConnection _conn;
        private VehicleSync _vehicles;
        private RemotePlayerManager _remotes;
        private PassengerController _passenger;
        private WalletController _wallet;
        private VitalsController _vitals;
        private ClockSync _clock;
        private ItemSync _items;
        private NpcSync _npcs;
        private readonly SaveTransfer _saveTransfer = new SaveTransfer();

        private readonly MpMenu _menu = new MpMenu();
        private readonly ChatOverlay _chat = new ChatOverlay();

        private KeyCode _chatKey = KeyCode.T;
        private KeyCode _passengerKey = KeyCode.F;
        private KeyCode _sleepKey = KeyCode.F5;
        private KeyCode _menuKey = KeyCode.F4;

        private bool _gameLoaded;
        private bool _emptyWorld;
        private bool _pendingSaveRequest;
        private bool _saveApplied;
        private bool _reloadForSave;
        private bool _worldSetupDone;
        /// <summary>Скачанный мир, полученный в игре: пишем на диск только в главном меню,
        /// иначе сохранение игры при выходе в меню затирает его старым состоянием.</summary>
        private System.Collections.Generic.List<SaveIo.SaveFile> _deferredSave;
        private bool CanUploadSave => _gameLoaded && _conn.IsConnected && _conn.IsClockAuthority && (_saveApplied || _emptyWorld) && !_pendingSaveRequest && !_reloadForSave;
        private string _status = "не подключено";
        private float _stateTimer;
        private ushort _seq;
        private Vector3 _lastPos;
        private int _lastDrivenVehicle = -1;
        private float _saveUploadTimer;

        private static string _logPrefix = "[MscMp] ";

        public static void LogLine(string msg)
        {
            try { ModConsole.Log(_logPrefix + msg); }
            catch { Debug.Log(_logPrefix + msg); }
        }

        // ---------- lifecycle ----------

        private void MenuLoad()
        {
            _gameLoaded = false;
            _worldSetupDone = false;
            // Статические флаги клонов — сброс, иначе после «выйти и зайти заново» (шаг 5 README)
            // второй сатсумы и двойных запчастей уже не будет.
            PartsDoubler.Reset();
            SecondSatsuma.Reset();
            LoadConfig();
            InitComponents();
            // Вышли из игры в меню за рулём — отпускаем технику, иначе у остальных она застынет.
            if (_conn.IsConnected && _lastDrivenVehicle >= 0)
                _vehicles.NotifyExit(_lastDrivenVehicle);
            _lastDrivenVehicle = -1;
            _passenger.Exit();
            ApplyDeferredSave();
            LogLine("Мод загружен (меню). Настройте сервер и подключитесь. F4 — окно.");
        }

        private void GameLoad()
        {
            _gameLoaded = true;
            _reloadForSave = false;
            _saveUploadTimer = 120f;
            GameAccess.Probe();
            _wallet.OnGameLoaded();
            LogLine("Доступ к игре: " + GameAccess.ProbeReport());

            VehicleRegistry.Scan();
            _items.Clear();
            PlayerEquipment.Bind();
            _npcs.Reset();
            _remotes.OnSceneReload();
            _vehicles.OnSceneReload();
            _lastDrivenVehicle = -1;
            EnsureWorldSetup();

            DevAudit.Run(); // глубокий дамп игровых объектов в Mods\MscMpAudit.txt

            LogLine("Техника найдена: " + VehicleRegistryReport());
        }

        /// <summary>
        /// Вторая сатсума и двойные запчасти зависят от флагов из Welcome. Раньше они
        /// проверялись только при загрузке сцены, и при подключении уже в игре не создавались.
        /// Вызывается и из GameLoad, и из Welcome — срабатывает, когда есть и сцена, и флаги.
        /// </summary>
        private void EnsureWorldSetup()
        {
            if (_worldSetupDone || !_gameLoaded || !_conn.IsConnected) return;
            _worldSetupDone = true;
            try
            {
                if (_conn.HasFeature(0) && SecondSatsuma.EnsureCreated())
                    LogLine("Вторая сатсума создана.");
                if (_conn.HasFeature(1))
                    PartsDoubler.Run();
                _items.RegisterScene();
            }
            catch (Exception e)
            {
                LogLine("Ошибка подготовки мира: " + e);
            }
        }

        private void ApplyDeferredSave()
        {
            if (_deferredSave == null) return;
            var files = _deferredSave;
            try
            {
                SaveIo.WriteAll(files);
                _deferredSave = null;
                _saveApplied = true;
                _status = "сейв мира применён — нажмите Continue";
                LogLine("Сейв мира записан (" + files.Count + " файлов). Резервная копия своего сейва: " + SaveIo.BackupRoot);
            }
            catch (Exception e)
            {
                _status = "не удалось записать сейв мира: " + e.Message;
                LogLine(_status);
            }
        }

        private void NewGameStarted()
        {
            // Новая игра — запчасти ещё не разложены; повторим после загрузки сцены.
        }

        private void GameSaved()
        {
            if (_conn != null && CanUploadSave)
            {
                _saveTransfer.Upload(_conn);
            }
        }

        // ---------- init ----------

        private void InitComponents()
        {
            if (_conn != null) return;
            _conn = new MpConnection();
            _conn.Log = LogLine;
            _conn.OnMessage += HandleMessage;
            _conn.OnDisconnected += ResetSession;

            _vehicles = new VehicleSync(_conn);
            _remotes = new RemotePlayerManager();
            _wallet = new WalletController(_conn);
            _vitals = new VitalsController(_conn);
            _clock = new ClockSync(_conn);
            _items = new ItemSync(_conn);
            _npcs = new NpcSync(_conn);
            _passenger = new PassengerController(_vehicles);

            _chat.OnSend += text =>
            {
                _conn.SendTcp(MsgType.Chat, w => w.WriteString(text));
            };
        }

        private static string VehicleRegistryReport()
        {
            var found = new System.Text.StringBuilder();
            for (int i = 0; i < 11; i++)
            {
                var go = VehicleRegistry.Get(i);
                if (go != null) found.Append(((VehicleId)i).ToString()).Append(" ");
            }
            return found.ToString().TrimEnd();
        }

        // ---------- per-frame ----------

        private void ResetSession(string reason)
        {
            _passenger.Exit();
            _vehicles.Reset();
            _remotes.Reset();
            _items.Reset();
            _npcs.Reset();
            _wallet.Reset();
            _vitals.Reset();
            _chat.CloseInput();
            _saveTransfer.Reset();
            _deferredSave = null;
            _saveApplied = _emptyWorld = _reloadForSave = false;
            _pendingSaveRequest = false;
            _lastDrivenVehicle = -1;
            _status = reason;
            LogLine(reason);
        }

        private void Tick()
        {
            if (_conn == null) return;
            _conn.Pump();

            if (_menu.DisconnectOnNextFrame)
            {
                _menu.DisconnectOnNextFrame = false;
                _conn.Disconnect();
                ResetSession("не подключено");
            }
            if (_menu.StopHost)
            {
                _menu.StopHost = false;
                _menu.Local.Stop();
            }
            if (_menu.StartHost)
            {
                _menu.StartHost = false;
                try
                {
                    _menu.Local.Start(ModLoader.GetModAssetsFolder(this),
                        Path.Combine(Application.persistentDataPath, "MscMpServer"), _menu.Password);
                }
                catch (Exception e) { _status = "Ошибка запуска: " + e.Message; }
            }
            if (_menu.Local.Poll()) DoConnect();

            // Подключение запрошено в меню
            if (_menu.ConnectOnNextFrame)
            {
                _menu.ConnectOnNextFrame = false;
                DoConnect();
            }

            if (Input.GetKeyDown(_menuKey)) _menu.Visible = !_menu.Visible;
            if (_chat.Typing)
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                    _chat.CloseInput();
                else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                    _chat.SubmitInput();
            }
            else if (_gameLoaded && _conn.IsConnected && !_menu.Visible && Input.GetKeyDown(_chatKey))
            {
                _chat.OpenInput();
            }

            if (!_gameLoaded || !_conn.IsConnected) return;

            float dt = Time.deltaTime;

            if (_pendingSaveRequest || _reloadForSave || (!_saveApplied && !_emptyWorld))
            {
                if (_reloadForSave) _status = "Сейв получен — выйдите в меню и нажмите Continue";
                return;
            }

            // Кто ведёт технику, в которой сидим мы
            UpdateDriverState();

            // Пассажир
            if (!_chat.Typing && Input.GetKeyDown(_passengerKey))
            {
                if (_passenger.IsPassenger) _passenger.Exit();
                else
                {
                    int offer = _passenger.GetOffer();
                    if (offer >= 0) _passenger.EnterAsPassenger(offer);
                }
            }

            if (!_chat.Typing && Input.GetKeyDown(_sleepKey))
            {
                _conn.SendTcp(MsgType.SleepRequest, w => { });
                LogLine("SleepRequest отправлен.");
            }

            // Шлём своё состояние
            PlayerEquipment.Poll();
            _stateTimer -= dt;
            if (_stateTimer <= 0f)
            {
                _stateTimer = 1f / 15f;
                SendPlayerState();
            }

            // Контроллеры
            _wallet.Update(dt);
            _vitals.Update(dt);
            _clock.Update(dt);
            _vehicles.Update(dt);
            _passenger.Update();
            _remotes.Update(dt);
            _items.Update(dt);
            _npcs.Update(dt);

            // Периодический аплоад сейва (подстраховка)
            _saveUploadTimer -= dt;
            if (_saveUploadTimer <= 0f)
            {
                _saveUploadTimer = 120f;
                if (CanUploadSave) _saveTransfer.Upload(_conn);
            }

            // Статус HUD
            _status = string.Format("{0}{1} | id={2} slot={3} | часы: {4} | кошелёк: {5:0} mk | игроков онлайн: {6}",
                _conn.IsConnected ? "онлайн" : "оффлайн",
                _reloadForSave ? " | СЕЙВ МИРА ПОЛУЧЕН: выйдите в меню → Continue" : "",
                _conn.PlayerId,
                _conn.Slot,
                FormatClock(_conn.ServerClock),
                _wallet.Balance,
                _remotes.Count + 1);
        }

        private string FormatClock(float minutes)
        {
            int h = ((int)(minutes / 60f)) % 24;
            int m = ((int)minutes) % 60;
            return string.Format("{0:00}:{1:00}", h, m);
        }

        private void UpdateDriverState()
        {
            var player = GameAccess.Player;
            if (player == null) return;

            if (_passenger.IsPassenger) return;
            int driven = -1;
            for (int id = 0; id < 16; id++)
            {
                var go = VehicleRegistry.Get(id);
                if (go == null) continue;
                if (player.transform.IsChildOf(go.transform))
                {
                    driven = id;
                    break;
                }
            }

            if (driven != _lastDrivenVehicle)
            {
                if (_lastDrivenVehicle >= 0)
                    _vehicles.NotifyExit(_lastDrivenVehicle);
                if (driven >= 0)
                    _vehicles.NotifyEnter(driven, SeatKind.Driver);
                _lastDrivenVehicle = driven;
            }
        }

        private void SendPlayerState()
        {
            var player = GameAccess.Player;
            if (player == null) return;

            Vector3 pos = player.transform.position;
            Vector3 vel = (pos - _lastPos) * 15f;
            _lastPos = pos;

            var flags = PlayerFlags.None;
            if (_vehicles.LocalVehicleId >= 0) flags |= PlayerFlags.InVehicle;
            if (_passenger.IsPassenger) flags |= PlayerFlags.Sit;

            var st = PlayerNetState.Create();
            st.Position = new NetVector3(pos.x, pos.y, pos.z);
            st.Rotation = new NetQuaternion(
                player.transform.rotation.x, player.transform.rotation.y,
                player.transform.rotation.z, player.transform.rotation.w);
            st.Speed = new Vector3(vel.x, 0, vel.z).magnitude;
            st.AnimationId = PlayerEquipment.ToolCode();
            if (st.AnimationId != 0 || PlayerEquipment.HeldObject() != null) flags |= PlayerFlags.Carrying;
            st.Flags = flags;
            st.Sequence = _seq++;

            _conn.SendUdp(MsgType.UdpPlayerState, w => w.WriteRaw(st.SerializePayload()));
        }

        // ---------- connect ----------

        private static int ParsePort(string text)
        {
            int value;
            if (!int.TryParse(text, out value) || value < 1 || value > 65535)
                throw new FormatException("Порт должен быть от 1 до 65535");
            return value;
        }

        private void DoConnect()
        {
            if (_conn.IsConnected || _conn.IsConnecting)
            {
                _status = _conn.IsConnected ? "уже подключено" : "подключение уже выполняется...";
                return;
            }
            try
            {
                bool local = _menu.PortholeMode;
                int tcpPort = local && _menu.Local.Active ? Protocol.DefaultTcpPort : ParsePort(local ? _menu.GuestTcp : _menu.TcpPort);
                int udpPort = local && _menu.Local.Active ? Protocol.DefaultUdpPort : ParsePort(local ? _menu.GuestUdp : _menu.UdpPort);
                SaveConfig();
                _status = "подключаюсь...";
                _conn.Connect(local ? "127.0.0.1" : _menu.Host, tcpPort, udpPort, _menu.PlayerName, _menu.Password);
            }
            catch (Exception e)
            {
                _status = "ошибка подключения: " + e.Message;
                LogLine(_status);
            }
        }

        // ---------- message router ----------

        private void SetDriver(int vehicle, int driver)
        {
            int old = _vehicles.Driver(vehicle);
            if (old == driver) return;
            if (old >= 0 && old != _conn.PlayerId) _remotes.NotifyExitVehicle(old, vehicle);
            _vehicles.HandleOwnership(vehicle, driver);
            if (driver >= 0 && driver != _conn.PlayerId) _remotes.NotifyEnterVehicle(driver, vehicle);
            if (_passenger.CurrentVehicle == vehicle) _passenger.Exit();
        }

        private void HandleMessage(MsgType type, PacketReader r)
        {
            switch (type)
            {
                case MsgType.Welcome:
                    _status = "онлайн";
                    // Welcome уже разобран в MpConnection; здесь догружаем мир
                    LogLine(string.Format("Добро пожаловать! id={0} slot={1}", _conn.PlayerId, _conn.Slot));
                    _wallet.Welcome(_conn.WelcomeWallet);
                    _saveTransfer.Reset();
                    _deferredSave = null;
                    _saveApplied = _emptyWorld = _reloadForSave = false;
                    _pendingSaveRequest = true;
                    _conn.SendTcp(MsgType.SaveRequest, w => { });
                    EnsureWorldSetup();
                    break;

                case MsgType.PlayerJoined:
                {
                    int id = r.ReadInt32();
                    string name = r.ReadString();
                    r.ReadInt32(); // slot
                    _remotes.AddPlayer(id, name);
                    _chat.AddMessage("*", name + " подключился");
                    break;
                }

                case MsgType.PlayerLeft:
                {
                    int id = r.ReadInt32();
                    if (r.Remaining >= 8)
                        _conn.SetAuthorities(r.ReadInt32(), r.ReadInt32());
                    string leftName = _remotes.GetName(id) ?? ("игрок " + id);
                    _remotes.RemovePlayer(id);
                    _chat.AddMessage("*", leftName + " отключился");
                    break;
                }

                case MsgType.UdpPlayerState:
                {
                    int owner = r.ReadInt32();
                    var st = PlayerNetState.Deserialize(r);
                    _remotes.HandleState(owner, st);
                    break;
                }

                case MsgType.UdpVehicleState:
                {
                    int owner = r.ReadInt32();
                    var st = VehicleNetState.Deserialize(r);
                    _vehicles.HandleState(st.Vehicle, st, owner);
                    break;
                }

                case MsgType.UdpItemState:
                {
                    int owner = r.ReadInt32();
                    string key = r.ReadString();
                    var p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    var q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    _items.HandleRemoteTransform(key, p, q, owner);
                    break;
                }

                case MsgType.Chat:
                {
                    int id = r.ReadInt32();
                    string text = r.ReadString();
                    _chat.AddMessage(id == _conn.PlayerId ? _menu.PlayerName : (_remotes.GetName(id) ?? "игрок " + id), text);
                    break;
                }

                case MsgType.Vitals:
                {
                    int id = r.ReadInt32();
                    var v = VitalsState.Deserialize(r);
                    if (id == _conn.PlayerId) _vitals.Restore(v);
                    else _remotes.HandleVitals(id, v);
                    break;
                }

                case MsgType.WalletSet:
                {
                    int playerId = r.ReadInt32();
                    float balance = r.ReadSingle();
                    if (playerId == _conn.PlayerId)
                        _wallet.HandleWalletSet(balance);
                    break;
                }

                case MsgType.Clock:
                    // уже в _conn.ServerClock
                    break;

                case MsgType.WakeUp:
                    _clock.HandleWakeUp();
                    _chat.AddMessage("*", "наступило утро");
                    break;

                case MsgType.Death:
                {
                    int id = r.ReadInt32();
                    bool dead = r.ReadBool();
                    _remotes.HandleDeath(id, dead);
                    break;
                }

                case MsgType.EnterVehicle:
                {
                    int vehicleId = r.ReadInt32();
                    int playerId = r.ReadInt32();
                    var seat = (SeatKind)r.ReadByte();
                    bool accepted = r.ReadBool();
                    if (seat == SeatKind.Passenger) _passenger.Confirm(vehicleId, accepted);
                    else if (seat == SeatKind.Driver)
                    {
                        if (!accepted) _vehicles.HandleOwnership(vehicleId, playerId);
                        else SetDriver(vehicleId, playerId);
                    }
                    break;
                }

                case MsgType.ExitVehicle:
                {
                    int vehicleId = r.ReadInt32();
                    int driver = r.ReadInt32();
                    if (_vehicles.Driver(vehicleId) == driver) SetDriver(vehicleId, -1);
                    break;
                }

                case MsgType.VehicleOwnership:
                    SetDriver(r.ReadInt32(), r.ReadInt32());
                    break;

                case MsgType.ItemClaim:
                {
                    string key = r.ReadString();
                    bool ok = r.ReadBool();
                    _items.HandleClaim(key, ok, _conn.PlayerId);
                    break;
                }

                case MsgType.ItemHeld:
                {
                    string key = r.ReadString();
                    int holder = r.ReadInt32();
                    if (holder < 0) _items.HandleRemoteRelease(key);
                    else if (holder != _conn.PlayerId) _items.HandleRemoteClaim(key, holder);
                    break;
                }

                case MsgType.ItemRelease:
                {
                    string key = r.ReadString();
                    _items.HandleRemoteRelease(key);
                    if (r.Remaining >= 28)
                    {
                        var p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        var q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        _items.HandleRemoteTransform(key, p, q);
                    }
                    break;
                }

                case MsgType.ItemTransform:
                {
                    string key = r.ReadString();
                    var p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    var q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    if (r.Remaining > 0) _items.HandleMount(key, r);
                    else _items.HandleRemoteTransform(key, p, q);
                    break;
                }

                case MsgType.SaveError:
                    _status = r.ReadString() + ". Переподключитесь";
                    LogLine(_status);
                    break;

                case MsgType.SaveResult:
                    bool stored = r.ReadBool();
                    string result = r.ReadString();
                    LogLine(result);
                    if (!stored) _chat.AddMessage("*", result);
                    break;

                case MsgType.SaveBegin: _saveTransfer.HandleSaveBegin(r); break;
                case MsgType.SaveChunk: _saveTransfer.HandleSaveChunk(r); break;
                case MsgType.SaveEnd:
                    _saveTransfer.HandleSaveEnd(r);
                    _pendingSaveRequest = !_saveTransfer.IsComplete;
                    if (_pendingSaveRequest)
                    {
                        _status = "Сейв повреждён. Переподключитесь";
                        LogLine(_status);
                        break;
                    }
                    _emptyWorld = _saveTransfer.ReceivedFiles.Count == 0;
                    if (_saveTransfer.IsComplete && _saveTransfer.ReceivedFiles != null
                        && _saveTransfer.ReceivedFiles.Count > 0)
                    {
                        _deferredSave = _saveTransfer.ReceivedFiles;
                        if (_gameLoaded)
                        {
                            // В игре файлы не трогаем: запишем в главном меню (MenuLoad).
                            _reloadForSave = true;
                            _status = "получен сейв мира — выйдите в меню и нажмите Continue";
                            LogLine(_status);
                        }
                        else
                        {
                            ApplyDeferredSave();
                        }
                    }
                    break;

                case MsgType.NpcBatch:
                    _npcs.HandleBatch(r);
                    break;

                case MsgType.Pong:
                    break;
            }
        }

        // ---------- GUI ----------

        private void DrawUi()
        {
            if (_menu.Visible)
            {
                _menu.Connected = _conn.IsConnected;
                _menu.Connecting = _conn.IsConnecting;
                _menu.Status = _status == "подключаюсь..." && _conn != null
                    ? (_conn.HandshakeStatus ?? _status) : _status;
                GUILayout.Window(424242, new Rect(20, 20, 370, 0), _menu.DrawWindow, "My Summer Multi");
            }

            if (_gameLoaded)
            {
                MpMenu.DrawStatus(new Rect(10, 10, 560, 24),
                    _status + (_passenger.IsPassenger ? " | пассажир" : ""));
                _chat.Draw();

                int offer = _passenger.GetOffer();
                if (offer >= 0 && !_passenger.IsPassenger)
                {
                    GUI.Label(new Rect(Screen.width / 2f - 150, Screen.height * 0.6f, 400, 24),
                        "[F] Сесть пассажиром в " + ((VehicleId)offer));
                }
            }
        }

        // ---------- config ----------

        private string ConfigPath
        {
            get
            {
                try
                {
                    // рядом с папкой Mods — куда угодно внутри игры; безопасный путь:
                    return Path.Combine(Application.persistentDataPath, "mscmp_client.cfg");
                }
                catch
                {
                    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mscmp_client.cfg");
                }
            }
        }

        private void LoadConfig()
        {
            try
            {
                if (!File.Exists(ConfigPath)) return;
                int configVersion = 0;
                foreach (var line in File.ReadAllLines(ConfigPath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    switch (k)
                    {
                        case "host": _menu.Host = v; break;
                        case "tcp": _menu.TcpPort = v; break;
                        case "udp": _menu.UdpPort = v; break;
                        case "name": _menu.PlayerName = v; break;
                        case "config": int.TryParse(v, out configVersion); break;
                    }
                }
                if (configVersion < 2)
                {
                    if (_menu.TcpPort == "7777") _menu.TcpPort = Protocol.DefaultTcpPort.ToString();
                    if (_menu.UdpPort == "7778") _menu.UdpPort = Protocol.DefaultUdpPort.ToString();
                }
            }
            catch { }
        }

        private void SaveConfig()
        {
            try
            {
                File.WriteAllLines(ConfigPath, new[]
                {
                    "config=2",
                    "host=" + _menu.Host,
                    "tcp=" + _menu.TcpPort,
                    "udp=" + _menu.UdpPort,
                    "name=" + _menu.PlayerName,
                });
            }
            catch { }
        }
    }
}
