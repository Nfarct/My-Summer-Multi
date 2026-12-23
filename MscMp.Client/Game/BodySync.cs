using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using MscMp.Client.Net;
using MscMp.Shared;

namespace MscMp.Client.Game
{
    internal sealed class BodySync
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private static readonly FieldInfo Vertices = typeof(Deformable).GetField("vertices", Fields);
        private static readonly FieldInfo Base = typeof(Deformable).GetField("baseVertices", Fields);
        private static readonly MethodInfo Refresh = typeof(Deformable).GetMethod("UpdateMesh", Fields);

        private sealed class Panel
        {
            internal Deformable Source;
            internal byte Vehicle, Mesh;
            internal Vector3[] Original, Current, Last;
            internal bool Dirty;
        }

        private readonly List<Panel> _panels = new List<Panel>();

        internal void Scan(GameObject root, byte vehicle)
        {
            if (Vertices == null || Base == null || Refresh == null) return;
            var parts = root.GetComponents<Deformable>();
            for (byte i = 0; i < parts.Length && i < 2; i++)
            {
                var current = Vertices.GetValue(parts[i]) as Vector3[];
                var original = Base.GetValue(parts[i]) as Vector3[];
                if (current == null || original == null || original.Length != current.Length ||
                    current.Length > BodyPatch.Block * 96) continue;
                _panels.Add(new Panel { Source = parts[i], Vehicle = vehicle, Mesh = i, Current = current,
                    Original = original, Last = (Vector3[])original.Clone() });
            }
        }

        internal void Apply(BodyPatch p)
        {
            foreach (var panel in _panels)
            {
                if (panel.Vehicle != p.Vehicle || panel.Mesh != p.Mesh || panel.Source == null) continue;
                int start = p.Page * BodyPatch.Block;
                if (p.Offset.Length != 3 * Math.Min(BodyPatch.Block, panel.Current.Length - start)) return;
                for (int j = 0; j < p.Offset.Length; j += 3)
                {
                    int i = start + j / 3;
                    panel.Last[i] = panel.Current[i] = panel.Original[i] +
                        .001f * new Vector3(p.Offset[j], p.Offset[j + 1], p.Offset[j + 2]);
                }
                panel.Dirty = true;
            }
        }

        private static short Millimeters(float value)
        {
            return (short)Mathf.Clamp(Mathf.RoundToInt(value * 1000), -500, 500);
        }

        internal void Tick(MpConnection net, VehicleSync vehicles)
        {
            foreach (var panel in _panels)
            {
                if (panel.Source == null) continue;
                if (panel.Dirty)
                {
                    panel.Dirty = false;
                    Refresh.Invoke(panel.Source, null);
                }
                int driver = vehicles.Driver(panel.Vehicle);
                if (driver < 0 ? !net.IsClockAuthority : driver != net.PlayerId) continue;
                int budget = 8;
                for (int i = 0; i < panel.Current.Length && budget > 0; i++)
                {
                    if ((panel.Current[i] - panel.Last[i]).sqrMagnitude < .000001f) continue;
                    int page = i / BodyPatch.Block, start = page * BodyPatch.Block;
                    int count = Math.Min(BodyPatch.Block, panel.Current.Length - start);
                    var p = new BodyPatch { Vehicle = panel.Vehicle, Mesh = panel.Mesh, Page = (byte)page,
                        Offset = new short[3 * count] };
                    for (int j = 0; j < count; j++)
                    {
                        Vector3 current = panel.Current[start + j];
                        Vector3 d = current - panel.Original[start + j];
                        p.Offset[3 * j] = Millimeters(d.x);
                        p.Offset[3 * j + 1] = Millimeters(d.y);
                        p.Offset[3 * j + 2] = Millimeters(d.z);
                        panel.Last[start + j] = current;
                    }
                    net.SendTcp(MsgType.BodyPatch, p.Write);
                    budget--;
                    i = start + count - 1;
                }
            }
        }
    }
}
