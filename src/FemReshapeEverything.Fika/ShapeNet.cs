using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Comfort.Common;
using EFT;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using UnityEngine;

namespace FemReshapeEverything.Fika
{
    /// <summary>
    /// Sends this player's shape to the others and takes in theirs. Clients send to the host, which keeps every shape,
    /// passes each on to the other clients and gives a player who joins late all of them.
    /// </summary>
    internal sealed class ShapeNet : MonoBehaviour
    {
        public ShapeNet(System.IntPtr pointer) : base(pointer) { }

        // Settings move in small steps while a slider is dragged: send once it rests.
        private const float Debounce = 0.5f;
        // Sent again now and then, in case a packet came before the other side was listening.
        private const float ResendInterval = 30f;

        private static ShapeNet _instance;

        private IFikaNetworkManager _manager;
        private float _sendAt = -1f;
        private float _nextResend;
        private bool _loggedSend;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Init(GameObject host)
        {
            _instance = host.AddComponent<ShapeNet>();
            FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(e => _instance.OnManager(e.Manager));
            FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerDestroyedEvent>(e => _instance.OnManagerGone());
            FikaEventDispatcher.SubscribeEvent<PeerConnectedEvent>(e => _instance.OnPeer(e.Peer));
            FikaEventDispatcher.SubscribeEvent<FikaRaidStartedEvent>(e => _instance.Dirty());
            FikaEventDispatcher.SubscribeEvent<FikaGameEndedEvent>(e => SharedShapes.Clear());
            SharedShapes.LocalChanged += () => _instance.Dirty();
        }

        private void OnManager(IFikaNetworkManager manager)
        {
            _manager = manager;
            if (FikaBackendUtils.IsServer)
            {
                manager.RegisterPacket<FemShapePacket, NetPeer>(OnPacketFromClient);
            }
            else
            {
                manager.RegisterPacket<FemShapePacket>(OnPacket);
            }
            Dirty();
        }

        private void OnManagerGone()
        {
            _manager = null;
            _sendAt = -1f;
            _nextResend = 0f;
            SharedShapes.Clear();
        }

        private void OnPeer(NetPeer peer)
        {
            if (_manager == null)
            {
                return;
            }
            if (FikaBackendUtils.IsServer)
            {
                // A player joined: give them everyone's shape, the host's own included.
                string me = MyProfileId();
                if (me != null && Plugin.ShareMyShape.Value)
                {
                    var own = FemShapePacket.From(me, SharedShapes.Local());
                    _manager.SendDataToPeer(ref own, DeliveryMethod.ReliableOrdered, peer);
                }
                foreach (var kv in new List<KeyValuePair<string, SharedShape>>(SharedShapes.All()))
                {
                    var packet = FemShapePacket.From(kv.Key, kv.Value);
                    _manager.SendDataToPeer(ref packet, DeliveryMethod.ReliableOrdered, peer);
                }
            }
            else
            {
                Dirty();
            }
        }

        private void Dirty()
        {
            _sendAt = Time.realtimeSinceStartup + Debounce;
        }

        private void Update()
        {
            if (_manager == null)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            bool due = (_sendAt >= 0f && now >= _sendAt) || (_nextResend > 0f && now >= _nextResend);
            if (!due || !Plugin.ShareMyShape.Value)
            {
                return;
            }
            string me = MyProfileId();
            if (me == null)
            {
                return;
            }
            try
            {
                var packet = FemShapePacket.From(me, SharedShapes.Local());
                _manager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
                _sendAt = -1f;
                _nextResend = now + ResendInterval;
                if (!_loggedSend)
                {
                    _loggedSend = true;
                    Plugin.Log.LogInfo("Shape sent to the other Fika players");
                }
            }
            catch (Exception ex)
            {
                // Not connected yet: try again shortly.
                _sendAt = now + 2f;
                Plugin.Log.LogDebug($"Shape not sent yet: {ex.Message}");
            }
        }

        private static string MyProfileId()
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var id = world != null && world.MainPlayer != null ? world.MainPlayer.ProfileId : FikaBackendUtils.Profile?.ProfileId;
            return string.IsNullOrEmpty(id) ? null : id;
        }

        private void OnPacket(FemShapePacket packet)
        {
            if (string.IsNullOrEmpty(packet.ProfileId) || packet.ProfileId == MyProfileId())
            {
                return;
            }
            SharedShapes.Set(packet.ProfileId, packet.ToShape());
        }

        private void OnPacketFromClient(FemShapePacket packet, NetPeer sender)
        {
            OnPacket(packet);
            if (_manager != null && !string.IsNullOrEmpty(packet.ProfileId))
            {
                // The host does not pass packets on by itself.
                _manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, sender);
            }
        }
    }
}
