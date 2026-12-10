using System;
using UnityEngine;

namespace MscMp.Client.Ui
{
    /// <summary>
    /// Окно подключения (в главном меню и в игре) и HUD статуса мультиплеера.
    /// </summary>
    public sealed class MpMenu
    {
        public string Host = "127.0.0.1";
        public string TcpPort = "17877";
        public string UdpPort = "17878";
        public string PlayerName = "Player";
        public string Password = string.Empty;
        public bool ConnectOnNextFrame;
        public bool DisconnectOnNextFrame;
        public bool Connected;
        public bool Connecting;
        public bool StartHost;
        public bool StopHost;
        public bool PortholeMode;
        public string GuestTcp = "17877";
        public string GuestUdp = "17878";
        internal readonly Net.LocalServer Local = new Net.LocalServer();
        public string Status;

        public bool Visible = true;

        public void DrawWindow(int id)
        {
            GUI.enabled = !Local.Starting;
            PortholeMode = GUILayout.Toolbar(PortholeMode ? 1 : 0, new[] { "По IP / VPS", "Через Porthole" }) == 1;
            if (!PortholeMode)
            {
                GUILayout.Label("Сервер:");
                Host = GUILayout.TextField(Host, 64);
                GUILayout.BeginHorizontal();
                TcpPort = GUILayout.TextField(TcpPort, 6);
                UdpPort = GUILayout.TextField(UdpPort, 6);
                GUILayout.EndHorizontal();
            }

            GUILayout.Label("Имя:");
            PlayerName = GUILayout.TextField(PlayerName, 24);

            GUILayout.Label("Пароль (если есть):");
            Password = GUILayout.PasswordField(Password, '*', 24);

            GUILayout.Space(6);
            if (PortholeMode)
            {
                GUI.enabled = true;
                if (GUILayout.Button("Открыть Porthole в Steam"))
                    Application.OpenURL("steam://rungameid/4963920");
                GUILayout.Label("Лобби создаётся автоматически, окно Porthole не нужно.");
                GUILayout.Label("Друг в Steam вводит код и принимает TCP 17877 / UDP 17878.");
                if (Local.Active)
                {
                    GUI.enabled = !Local.Stopping;
                    if (GUILayout.Button("Остановить домашний сервер")) StopHost = true;
                }
                else if (GUILayout.Button("Запустить сервер на моём ПК")) StartHost = true;
                GUILayout.Label(Local.Status ?? "");
                if (Local.Active && !Local.Stopping) GUILayout.TextField(Local.Lobby ?? "");
                GUI.enabled = !Local.Starting && !Local.Stopping;
                if (!Local.Active)
                {
                    GUILayout.Label("Порты, принятые у друга (TCP / UDP):");
                    GUILayout.BeginHorizontal();
                    GuestTcp = GUILayout.TextField(GuestTcp, 5);
                    GuestUdp = GUILayout.TextField(GuestUdp, 5);
                    GUILayout.EndHorizontal();
                }
                if (Connected)
                {
                    GUI.enabled = true;
                    if (GUILayout.Button("Отключиться")) DisconnectOnNextFrame = true;
                }
                else
                {
                    GUI.enabled = !Connecting && !Local.Starting && !Local.Stopping;
                    if (GUILayout.Button(Local.Active ? "Подключиться к своему серверу" : "Подключиться к другу"))
                        ConnectOnNextFrame = true;
                }
            }
            else if (Connected)
            {
                GUI.enabled = true;
                if (GUILayout.Button("Отключиться")) DisconnectOnNextFrame = true;
            }
            else
            {
                GUI.enabled = !Connecting;
                if (GUILayout.Button(Connecting ? "Подключение…" : "Подключиться")) ConnectOnNextFrame = true;
            }
            GUI.enabled = true;
            GUILayout.Label(Status ?? "");

            if (GUILayout.Button("Скрыть"))
                Visible = false;
        }

        public static void DrawStatus(Rect r, string status)
        {
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(r.x + 6, r.y + 3, r.width - 12, r.height - 6), status);
        }
    }
}
