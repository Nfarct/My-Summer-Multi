using System;
using System.Collections.Generic;
using UnityEngine;
using MscMp.Shared;
using MscMp.Client.Net;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Раздельный кошелёк. Сервер хранит баланс каждого игрока; мы:
    /// 1) при WalletSet принудительно ставим локальные деньги = нашему балансу;
    /// 2) раз в 0.5 с сравниваем локальные деньги с последним известным балансом
    ///    и уходящую дельту отправляем на сервер (покупка/зарплата и т.п.).
    /// Так чужие траты не трогают наш баланс — чего нет в OSC (там деньги общие).
    /// </summary>
    public sealed class WalletController
    {
        private readonly MpConnection _conn;

        private float _serverBalance = 0f;
        private bool _haveBalance = false;
        private float _lastLocal = 0f;
        private bool _haveLocal = false;
        private bool _firstBalance = true;
        private float _reconcileTimer;
        private readonly Queue<float> _pending = new Queue<float>();

        public float Balance { get { return _serverBalance; } }
        public bool Ready { get { return _haveBalance && GameAccess.MoneyFound; } }

        public WalletController(MpConnection conn)
        {
            _conn = conn;
        }

        public void Reset()
        {
            _serverBalance = 0f;
            _haveBalance = false;
            _firstBalance = true;
            _pending.Clear();
            _haveLocal = false;
            _reconcileTimer = 0f;
        }

        public void OnGameLoaded()
        {
            _haveLocal = false;
            _reconcileTimer = 0f;
        }

        // Menu globals may still point at an earlier world. Wait for the loaded scene.
        public void Welcome(float balance)
        {
            Reset();
            _serverBalance = Math.Max(0f, balance);
            _haveBalance = true;
        }

        /// <summary>WalletSet от сервера (твой баланс).</summary>
        public void HandleWalletSet(float balance)
        {
            float unsent = _haveLocal && GameAccess.MoneyFound ? GameAccess.GetMoney() - _lastLocal : 0f;
            if (_pending.Count > 0) _pending.Dequeue();
            _serverBalance = Math.Max(0f, balance);
            foreach (float delta in _pending)
                _serverBalance = Math.Max(0f, _serverBalance + delta);
            if (Mathf.Abs(unsent) > 0.01f)
            {
                SendDelta(unsent);
                _serverBalance = Math.Max(0f, _serverBalance + unsent);
            }
            _haveBalance = true;
            if (!GameAccess.MoneyFound)
            {
                _haveLocal = false;
                return;
            }
            InitializeOrApply();
        }

        private void InitializeOrApply()
        {
            if (_firstBalance)
            {
                _firstBalance = false;
                float initial = GameAccess.GetMoney();
                // Засеваем кошелёк локальными деньгами только для нового игрока. Если сервер
                // восстановил профиль (bit2), локальные деньги — это деньги хоста из скачанного
                // сейва, и засев клонировал бы их каждому при переподключении.
                if (!_conn.HasFeature(2) && _serverBalance == 0f && initial >= 0f)
                {
                    _serverBalance = initial;
                    SendDelta(initial);
                }
            }
            ApplyToGame();
        }

        private void ApplyToGame()
        {
            if (!GameAccess.MoneyFound) return;
            float local = GameAccess.GetMoney();
            if (Mathf.Abs(local - _serverBalance) > 0.5f)
                GameAccess.SetMoney(_serverBalance);
            _lastLocal = GameAccess.GetMoney();
            _haveLocal = true;
        }

        public void Update(float dt)
        {
            if (!_conn.IsConnected || !GameAccess.MoneyFound) return;

            _reconcileTimer -= dt;
            if (_reconcileTimer > 0f) return;
            _reconcileTimer = 0.5f;

            float local = GameAccess.GetMoney();
            if (!_haveLocal)
            {
                if (_haveBalance)
                {
                    InitializeOrApply();
                }
                else
                {
                    _lastLocal = local;
                    _haveLocal = true;
                }
                return;
            }

            float delta = local - _lastLocal;
            _lastLocal = local;

            if (Mathf.Abs(delta) > 0.01f && _haveBalance)
            {
                // Локальные деньги изменились (мы что-то купили/продали/получили).
                // Дельта уходит ТОЛЬКО на наш кошелёк на сервере.
                SendDelta(delta);
                _serverBalance = Math.Max(0f, _serverBalance + delta);
                ApplyToGame();
            }
            else if (_haveBalance)
            {
                // Подтягиваем отображение к серверу (на случай рассинхрона)
                ApplyToGame();
            }
        }

        private void SendDelta(float delta)
        {
            _pending.Enqueue(delta);
            _conn.SendTcp(MsgType.WalletDelta, w =>
            {
                w.WriteSingle(delta);
                w.WriteByte(0);
            });
        }
    }
}
