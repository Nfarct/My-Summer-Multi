using System;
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
        private float _reconcileTimer;

        public float Balance { get { return _serverBalance; } }
        public bool Ready { get { return _haveBalance && GameAccess.MoneyFound; } }

        public WalletController(MpConnection conn)
        {
            _conn = conn;
        }

        public void Reset()
        {
            _haveBalance = false;
            _haveLocal = false;
        }

        /// <summary>WalletSet от сервера (твой баланс).</summary>
        public void HandleWalletSet(float balance)
        {
            _serverBalance = balance;
            _haveBalance = true;
            ApplyToGame();
        }

        private void ApplyToGame()
        {
            if (!GameAccess.MoneyFound) return;
            float local = GameAccess.GetMoney();
            if (Mathf.Abs(local - _serverBalance) > 0.5f)
                GameAccess.SetMoney(_serverBalance);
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
                _lastLocal = local;
                _haveLocal = true;
                return;
            }

            float delta = local - _lastLocal;
            _lastLocal = local;

            if (Mathf.Abs(delta) > 0.01f && _haveBalance)
            {
                // Локальные деньги изменились (мы что-то купили/продали/получили).
                // Дельта уходит ТОЛЬКО на наш кошелёк на сервере.
                float newBalance = _serverBalance + delta;
                _conn.SendTcp(MsgType.WalletDelta, w =>
                {
                    w.WriteSingle(delta);
                    w.WriteByte(0); // причина: 0 = общая (аудит: расширить причинами)
                });
                // Локально уже «применили» — сервер пришлёт подтверждение WalletSet.
                _serverBalance = newBalance;
                ApplyToGame();
            }
            else if (_haveBalance)
            {
                // Подтягиваем отображение к серверу (на случай рассинхрона)
                ApplyToGame();
            }
        }
    }
}
