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
        public string TcpPort = "7777";
        public string UdpPort = "7778";
        public string PlayerName = "Player";
        public string Password = string.Empty;
        public bool ConnectOnNextFrame;

        public bool Visible = true;

        public void DrawWindow(int id)
        {
            GUILayout.Label("Сервер:");
            Host = GUILayout.TextField(Host, 64);
            GUILayout.BeginHorizontal();
            TcpPort = GUILayout.TextField(TcpPort, 6);
            UdpPort = GUILayout.TextField(UdpPort, 6);
            GUILayout.EndHorizontal();

            GUILayout.Label("Имя:");
            PlayerName = GUILayout.TextField(PlayerName, 24);

            GUILayout.Label("Пароль (если есть):");
            Password = GUILayout.PasswordField(Password, '*', 24);

            GUILayout.Space(6);
            if (GUILayout.Button("Подключиться"))
                ConnectOnNextFrame = true;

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
