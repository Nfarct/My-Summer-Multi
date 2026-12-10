using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using HutongGames.PlayMaker;

namespace MscMp.Client.Game
{
    /// <summary>
    /// Одноразовый глубокий аудит игровых объектов. Пишет Mods\MscMpAudit.txt —
    /// по нему калибруются GameAccess, SeatData, NpcSync и список запчастей.
    /// </summary>
    public static class DevAudit
    {
        public static void Run()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("=== MscMp DevAudit " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

                DumpPlayer(sb);
                DumpGlobals(sb);
                DumpMoney(sb);
                DumpClock(sb);
                DumpVehicles(sb);
                DumpBoat(sb);
                DumpNpcs(sb);
                DumpHumans(sb);
                DumpCarParts(sb);
                DumpRoots(sb);
                DumpSaveDir(sb);

                string dataPath = Application.dataPath; // ...\mysummercar_Data
                string modsDir = Directory.GetParent(dataPath).FullName;
                File.WriteAllText(Path.Combine(modsDir, "MscMpAudit.txt"), sb.ToString());
                MscMpClient.LogLine("DevAudit записан в Mods\\MscMpAudit.txt");
            }
            catch (Exception e)
            {
                MscMpClient.LogLine("DevAudit ошибка: " + e.Message);
            }
        }

        private static void DumpPlayer(StringBuilder sb)
        {
            sb.AppendLine("\n--- PLAYER ---");
            var player = GameObject.Find("PLAYER");
            if (player == null) { sb.AppendLine("PLAYER NOT FOUND"); return; }

            sb.AppendLine("active=" + player.activeInHierarchy + " pos=" + player.transform.position);
            foreach (var fsm in player.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                sb.AppendLine("FSM: " + fsm.gameObject.name + " / " + fsm.FsmName);
                try
                {
                    foreach (var v in fsm.Fsm.Variables.FloatVariables)
                        sb.AppendLine("   float " + v.Name + " = " + v.Value);
                    foreach (var v in fsm.Fsm.Variables.BoolVariables)
                        sb.AppendLine("   bool " + v.Name + " = " + v.Value);
                }
                catch (Exception e) { sb.AppendLine("   err: " + e.Message); }
            }

            var animator = Compat.GetComponentInChildren<Animator>(player, true);
            if (animator != null && animator.runtimeAnimatorController != null)
            {
                sb.AppendLine("Animator controller: " + animator.runtimeAnimatorController.name);
                foreach (var p in animator.parameters)
                    sb.AppendLine("   param " + p.type + " " + p.name);
            }
            else sb.AppendLine("Animator: none");
        }

        private static void DumpGlobals(StringBuilder sb)
        {
            sb.AppendLine("\n--- ГЛОБАЛЬНЫЕ переменные PlayMaker ---");
            try
            {
                var globals = PlayMakerGlobals.Instance.Variables;
                int n = 0;
                foreach (var v in globals.FloatVariables)
                {
                    bool hot = v.Name.StartsWith("Player") || v.Name.StartsWith("World")
                        || v.Name.IndexOf("Money", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (hot)
                        sb.AppendLine("   GLOBAL float " + v.Name + " = " + v.Value);
                    n++;
                }
                sb.AppendLine("   (всего float globals: " + n + ")");
                foreach (var name in new[] { "PlayerMoney", "PlayerFatigue", "PlayerStress",
                    "PlayerHunger", "PlayerThirst", "PlayerUrine", "PlayerDirtiness", "WorldTime", "WorldDay" })
                {
                    var f = globals.FindFsmFloat(name);
                    sb.AppendLine("   " + name + " = " + (f != null ? f.Value.ToString() : "NOT FOUND"));
                }
            }
            catch (Exception e) { sb.AppendLine("globals err: " + e.Message); }
        }

        private static void DumpHumans(StringBuilder sb)
        {
            sb.AppendLine("\n--- HUMANS (2 уровня) ---");
            var hum = GameObject.Find("HUMANS");
            if (hum == null) { sb.AppendLine("HUMANS NOT FOUND"); return; }
            foreach (Transform child in hum.transform)
            {
                sb.AppendLine("  " + child.name + " active=" + child.gameObject.activeSelf);
                int n = 0;
                foreach (Transform c2 in child)
                {
                    sb.AppendLine("     " + c2.name);
                    if (++n >= 15) break;
                }
            }
        }

        private static void DumpCarParts(StringBuilder sb)
        {
            sb.AppendLine("\n--- CARPARTS ---");
            var cp = GameObject.Find("CARPARTS");
            if (cp == null) { sb.AppendLine("CARPARTS NOT FOUND"); return; }
            sb.AppendLine("children=" + cp.transform.childCount);
            int n = 0;
            foreach (Transform child in cp.transform)
            {
                sb.AppendLine("  " + child.name + " pos=" + child.position);
                if (++n >= 40) break;
            }
        }

        private static void DumpMoney(StringBuilder sb)
        {
            sb.AppendLine("\n--- MONEY (FSM с переменной Money) ---");
            int n = 0;
            foreach (var fsm in UnityEngine.Object.FindObjectsOfType<PlayMakerFSM>())
            {
                try
                {
                    var f = fsm.Fsm.Variables.FindFsmFloat("Money");
                    if (f != null)
                    {
                        sb.AppendLine(GoPath(fsm.gameObject) + " | FSM=" + fsm.FsmName +
                                      " | Money=" + f.Value);
                        if (++n >= 20) break;
                    }
                }
                catch { }
            }
            if (n == 0) sb.AppendLine("НЕ НАЙДЕНО FSM с float 'Money'");
        }

        private static void DumpClock(StringBuilder sb)
        {
            sb.AppendLine("\n--- CLOCK (объекты Sun/SUN/Systems/CLOCK) ---");
            foreach (var name in new[] { "Sun", "SUN", "Systems", "CLOCK", "Clock" })
            {
                var go = GameObject.Find(name);
                if (go == null) continue;
                sb.AppendLine("OBJECT " + name + ":");
                int childs = Mathf.Min(go.transform.childCount, 40);
                for (int i = 0; i < childs; i++)
                    sb.AppendLine("   child: " + go.transform.GetChild(i).name);
                foreach (var fsm in go.GetComponentsInChildren<PlayMakerFSM>(true))
                {
                    sb.AppendLine("   FSM " + GoPath(fsm.gameObject) + " / " + fsm.FsmName);
                    try
                    {
                        foreach (var v in fsm.Fsm.Variables.FloatVariables)
                            sb.AppendLine("      float " + v.Name + " = " + v.Value);
                    }
                    catch { }
                }
            }
        }

        private static void DumpVehicles(StringBuilder sb)
        {
            sb.AppendLine("\n--- VEHICLES (полный список детей, 2 уровня) ---");
            string[] names =
            {
                "SATSUMA(557kg, 248)", "JONNEZ ES(Clone)", "KEKMET(350-400psi)", "GIFU(750/450psi)",
                "HAYOSIKO(1500kg, 250)", "FERNDALE(1630kg)", "RCO_RUSCKO12(270)", "BOAT", "FLATBED", "FITTAN"
            };
            foreach (var name in names)
            {
                var go = GameObject.Find(name);
                if (go == null) { sb.AppendLine(name + ": NOT FOUND"); continue; }
                var rb = go.GetComponent<Rigidbody>();
                sb.AppendLine("== " + name + ": pos=" + go.transform.position +
                              " rootRB=" + (rb != null) + " children=" + go.transform.childCount);
                int n = 0;
                foreach (Transform child in go.transform)
                {
                    sb.AppendLine("   " + child.name + " localPos=" + child.localPosition +
                                  (child.GetComponent<Rigidbody>() != null ? " [RB]" : ""));
                    if (++n >= 60) { sb.AppendLine("   ..."); break; }
                }
            }
        }

        private static void DumpSeatLike(StringBuilder sb, Transform t, string indent, int depth)
        {
            if (depth > 3) return;
            bool interesting = t.name.IndexOf("seat", StringComparison.OrdinalIgnoreCase) >= 0
                || t.name.IndexOf("anchor", StringComparison.OrdinalIgnoreCase) >= 0;
            if (interesting)
                sb.AppendLine(indent + t.name + " (localPos=" + t.localPosition + ")");
            for (int i = 0; i < t.childCount; i++)
                DumpSeatLike(sb, t.GetChild(i), indent, depth + 1);
        }

        private static void DumpBoat(StringBuilder sb)
        {
            sb.AppendLine("\n--- BOAT: все дочерние объекты (2 уровня) ---");
            var boat = GameObject.Find("BOAT");
            if (boat == null) { sb.AppendLine("BOAT NOT FOUND"); return; }
            foreach (Transform child in boat.transform)
            {
                sb.AppendLine("  " + child.name);
                foreach (Transform c2 in child)
                    sb.AppendLine("     " + c2.name);
            }
        }

        private static void DumpNpcs(StringBuilder sb)
        {
            sb.AppendLine("\n--- NPC (кандидаты) ---");
            string[] candidates =
            {
                "GRANMA", "Granma", "Teimo", "POLICE", "Police", "Suski", "WATCHER",
                "Sirkka", "Leif", "Tohvakka", "Kesseli", "Dancer", " Fighter",
                " DRIVER 1", " DRIVER 2", " DRIVER 3", " DRIVER 4", " DRIVER 5"
            };
            foreach (var name in candidates)
            {
                var go = GameObject.Find(name);
                if (go == null) continue;
                sb.AppendLine("NPC " + name + " pos=" + go.transform.position + " active=" + go.activeInHierarchy);
                foreach (var fsm in go.GetComponents<PlayMakerFSM>())
                    sb.AppendLine("   FSM " + fsm.FsmName);
            }
        }

        private static void DumpRoots(StringBuilder sb)
        {
            sb.AppendLine("\n--- Корневые объекты сцены (первые 80) ---");
            var objs = UnityEngine.Object.FindObjectsOfType<Transform>();
            var roots = new List<string>();
            foreach (var t in objs)
                if (t.parent == null) roots.Add(t.name);
            roots.Sort();
            int n = 0;
            foreach (var r in roots)
            {
                sb.AppendLine("  " + r);
                if (++n >= 80) break;
            }
        }

        private static void DumpSaveDir(StringBuilder sb)
        {
            sb.AppendLine("\n--- Папка сейва ---");
            try
            {
                string profile = Environment.GetEnvironmentVariable("USERPROFILE");
                if (string.IsNullOrEmpty(profile))
                    profile = Environment.GetFolderPath(Environment.SpecialFolder.Personal) + "\\..";
                string dir = Path.Combine(Path.Combine(Path.Combine(profile, "AppData"), "LocalLow"),
                    Path.Combine("Amistech", "My Summer Car"));
                sb.AppendLine("path=" + dir);
                if (Directory.Exists(dir))
                    foreach (var f in Directory.GetFiles(dir))
                        sb.AppendLine("  " + Path.GetFileName(f) + " (" + new FileInfo(f).Length + " байт)");
                else
                    sb.AppendLine("ПАПКА ОТСУТСТВУЕТ (сейв ещё не создан)");
            }
            catch (Exception e) { sb.AppendLine("err: " + e.Message); }
        }

        private static string GoPath(GameObject go)
        {
            string p = go.name;
            var t = go.transform.parent;
            int guard = 0;
            while (t != null && guard++ < 12)
            {
                p = t.name + "/" + p;
                t = t.parent;
            }
            return p;
        }
    }
}
