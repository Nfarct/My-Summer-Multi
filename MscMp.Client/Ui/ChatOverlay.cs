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
        private int _openedFrame = -1;

        private bool _releaseFocus;
        private int _closedFrame = -1;
        public event Action<string> OnSend;

        public void AddMessage(string from, string text)
        {
            _messages.Add(new Message { From = from, Text = text, Time = Time.time });
            if (_messages.Count > MaxMessages * 3) _messages.RemoveRange(0, MaxMessages);
        }

        /// <summary>Открыть поле ввода чата.</summary>
        public void OpenInput()
        {
            if (_closedFrame == Time.frameCount) return;
            Typing = true;
            _input = string.Empty;
            _openedFrame = Time.frameCount;
        }

        public void CloseInput()
        {
            _closedFrame = Time.frameCount;
            _releaseFocus = true;
            Typing = false;
            _input = string.Empty;
        }

        public void SubmitInput()
        {
            if (!Typing) return;
            string text = _input.Trim();
            CloseInput();
            if (!string.IsNullOrEmpty(text) && OnSend != null)
                OnSend(text);
        }

        public void PollInput()
        {
            if (!Typing) return;
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                CloseInput();
                return;
            }
            string typed = Input.inputString;
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) ||
                (!string.IsNullOrEmpty(typed) && (typed.IndexOf('\r') >= 0 || typed.IndexOf('\n') >= 0)))
                SubmitInput();
        }

        public void Draw()
        {
            // A focused IMGUI field can consume KeyDown. Handle chat commands
            // before drawing it, including character-only events on older Unity.
            var e = Event.current;
            if (Typing && e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Escape)
                {
                    e.Use();
                    CloseInput();
                }
                else if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter ||
                         e.character == '\r' || e.character == '\n')
                {
                    e.Use();
                    SubmitInput();
                }
            }
            if (_releaseFocus)
            {
                if (GUI.GetNameOfFocusedControl() == "mscmp_chat")
                    GUI.FocusControl(null);
                _releaseFocus = false;
            }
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

            // Пропускаем кадр открытия, чтобы клавиша чата не попала в текст.
            if (Typing && Time.frameCount != _openedFrame)
            {
                float width = Mathf.Min(500f, Screen.width - 180f);
                if (GUI.Button(new Rect(14 + width, Screen.height - 32, 82, 24), "Отправить"))
                {
                    SubmitInput();
                    return;
                }
                if (GUI.Button(new Rect(100 + width, Screen.height - 32, 72, 24), "Закрыть"))
                {
                    CloseInput();
                    return;
                }
                GUI.SetNextControlName("mscmp_chat");
                _input = GUI.TextField(new Rect(10, Screen.height - 32, width, 24), _input, 300);
                GUI.FocusControl("mscmp_chat");
            }
            GUI.color = Color.white;
        }
    }
}
