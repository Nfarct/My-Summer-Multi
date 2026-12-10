using System;
using System.Collections.Generic;
using UnityEngine;

namespace MscMp.Client.Ui
{
    /// <summary>
    /// Оверлей чата и HUD статуса. IMGUI — чтобы не зависеть от версии API MSCLoader.
    /// </summary>
    public sealed class ChatOverlay
    {
        public struct Message
        {
            public string From;
            public string Text;
            public float Time;
        }

        private readonly List<Message> _messages = new List<Message>();
        private const int MaxMessages = 12;

        public bool Typing { get; private set; }
        private string _input = string.Empty;

        public event Action<string> OnSend;

        public void AddMessage(string from, string text)
        {
            _messages.Add(new Message { From = from, Text = text, Time = Time.time });
            if (_messages.Count > MaxMessages * 3) _messages.RemoveRange(0, MaxMessages);
        }

        /// <summary>Return нажат — начать печатать.</summary>
        public void OpenInput()
        {
            Typing = true;
            _input = string.Empty;
        }

        public void CloseInput()
        {
            Typing = false;
            _input = string.Empty;
        }

        public void Draw()
        {
            // История
            GUI.color = new Color(1f, 1f, 1f, 0.9f);
            float y = Screen.height - 120 - (Typing ? 30 : 0);
            for (int i = _messages.Count - 1; i >= 0 && i >= _messages.Count - MaxMessages; i--)
            {
                var m = _messages[i];
                if (Time.time - m.Time > 20 && !Typing) continue;
                GUI.Label(new Rect(10, y, 700, 22), m.From + ": " + m.Text);
                y -= 22;
            }

            // Поле ввода
            if (Typing)
            {
                GUI.SetNextControlName("mscmp_chat");
                _input = GUI.TextField(new Rect(10, Screen.height - 32, 500, 24), _input, 300);
                GUI.FocusControl("mscmp_chat");

                if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Return)
                {
                    string text = _input.Trim();
                    if (!string.IsNullOrEmpty(text) && OnSend != null)
                        OnSend(text);
                    CloseInput();
                    Event.current.Use();
                }
                else if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
                {
                    CloseInput();
                    Event.current.Use();
                }
            }
            GUI.color = Color.white;
        }
    }
}
