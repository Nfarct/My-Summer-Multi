using System;
using System.Collections.Generic;
using MscMp.Shared;
using UnityEngine;

// Только заменители игровых объектов для проверки ветвлений. Физики и рендеринга здесь нет.
public class PlayMakerFSM { }
namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => default;
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator *(Vector3 a, float f) => new Vector3(a.x * f, a.y * f, a.z * f);
        public float magnitude => MathF.Sqrt(x * x + y * y + z * z);
        public static float Distance(Vector3 a, Vector3 b) => (a - b).magnitude;
    }
    public struct Quaternion
    {
        public float x, y, z, w;
        public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public static Quaternion Euler(float x,float y,float z) => new Quaternion(x,y,z,1);
        public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => b;
    }
    public static class Mathf
    {
        public static float Sin(float x) => MathF.Sin(x);
        public static float Clamp01(float x) => Math.Clamp(x, 0, 1);
        public static float Max(float x, float y) => Math.Max(x, y);
        public static float Abs(float x) => Math.Abs(x);
    }
    public class Time { public static float time, deltaTime = 0.1f; }
    public class Transform
    {
        public Vector3 position;
        public Quaternion rotation;
        public GameObject gameObject;
        public Transform parent, root;
        public Vector3 localScale, localPosition;
        public Quaternion localRotation;
        public Dictionary<string, Transform> Children = new();
        public int childCount => Children.Count;
        public Transform GetChild(int i) => new List<Transform>(Children.Values)[i];
        public Transform Find(string path) => Children.GetValueOrDefault(path);
        public void SetParent(Transform t, bool keep) { parent = t; }
        public bool IsChildOf(Transform t) => parent == t;
    }
    public class Rigidbody
    {
        public int moves;
        public bool isKinematic;
        public Vector3 position, velocity, angularVelocity;
        public Quaternion rotation;
        public void MovePosition(Vector3 v) { moves++; position = v; }
        public void MoveRotation(Quaternion q) { rotation = q; }
    }
    public class GameObject
    {
        public static Dictionary<string, GameObject> scene = new();
        public static GameObject Find(string name) => scene.GetValueOrDefault(name);
        public Transform transform = new();
        public string name;
        public GameObject(string n = "") { name = n; transform.gameObject = this; }
        public bool activeSelf = true;
        public bool activeInHierarchy => activeSelf;
        public Rigidbody Body;
        public static GameObject CreatePrimitive(PrimitiveType type) => new GameObject("Marker");
        public T GetComponent<T>() => typeof(T) == typeof(Rigidbody) ? (T)(object)Body : typeof(T) == typeof(Collider) ? (T)(object)new Collider() : default;
        public T[] GetComponentsInChildren<T>(bool all) => Array.Empty<T>();
        public T AddComponent<T>() where T : new() => new T();
        public void SetActive(bool a) { activeSelf = a; }
    }
    public class Object
    {
        public static GameObject LastSource, LastClone;
        public static GameObject Instantiate(GameObject x)
        {
            LastSource = x;
            return LastClone = new GameObject();
        }
        public static void Destroy(object x) { }
        public static void DontDestroyOnLoad(object x) { }
    }
    public class Behaviour { public bool enabled; public GameObject gameObject; }
    public class MonoBehaviour : Behaviour { }
    public class Camera : Behaviour { }
    public class AudioListener : Behaviour { }
    public class Collider : Behaviour { }
    public enum PrimitiveType { Capsule }
    public class Animation : Behaviour
    {
        public object GetClip(string name) => null;
        public void CrossFade(string name, float fade) { }
    }
    public class SkinnedMeshRenderer { public bool enabled; public GameObject gameObject; }
    public class Animator : Behaviour { public void SetBool(string p, bool v) { } public void SetFloat(string p, float v) { } }
    public enum KeyCode { Return, F, F5, F4, Escape, KeypadEnter, T }
    public static class Debug { public static void Log(string s) { } }
    public static class Input
    {
        public static KeyCode? Pressed;
        public static bool GetKeyDown(KeyCode k) => Pressed == k;
    }
    public static class Application { public static string persistentDataPath => Environment.GetEnvironmentVariable("USERPROFILE"); }
    public struct Rect { public Rect(float x, float y, float w, float h) { } }
    public class Screen { public static int width, height; }
    public static class GUI { public static void Label(Rect r, string s) { } }
    public static class GUILayout { public static void Window(int n, Rect r, Action<int> a, string title) { } }
}
namespace MSCLoader
{
    public enum Setup { OnMenuLoad, OnLoad, OnNewGame, OnSave, Update, OnGUI }
    public abstract class Mod
    {
        public abstract string ID { get; }
        public abstract string Name { get; }
        public abstract string Author { get; }
        public abstract string Version { get; }
        public abstract string Description { get; }
        public abstract void ModSetup();
        public void SetupFunction(Setup key, Action a) { }
    }
    public static class ModLoader { public static string GetModAssetsFolder(Mod m) => ""; }
    public static class ModConsole { public static void Log(string x) => Console.WriteLine(x); }
}
namespace MscMp.Client.Ui
{
    public class ChatOverlay
    {
        public Action<string> OnSend; public bool Typing;
        public void CloseInput() => Typing = false;
        public void OpenInput() => Typing = true;
        public void SubmitInput() { Submissions++; CloseInput(); }
        public int Submissions;
        public void Draw() { }
        public void AddMessage(string a, string b) { }
    }
    public class DummyHost
    {
        public bool Active;
        public void Start(string x, string y, string z) { }
        public void Stop() { }
        public bool Poll() => false;
    }
    public class MpMenu
    {
        public bool DisconnectOnNextFrame, ConnectOnNextFrame, StopHost, StartHost, PortholeMode, Connected, Connecting, Visible;
        public string Host, PlayerName, TcpPort, UdpPort, GuestTcp, GuestUdp, Password, Status;
        public DummyHost Local = new();
        public void DrawWindow(int i) { }
        public static void DrawStatus(Rect r, string s) { }
    }
}
namespace MscMp.Client.Game
{
    public static class VehicleRegistry
    {
        public static GameObject Boat = new();
        public static Rigidbody Body = new();
        public static GameObject Get(int id) => id == (int)VehicleId.Boat ? Boat : null;
        public static Rigidbody GetRigidbody(int id) => id == (int)VehicleId.Boat ? Body : null;
        public static void Scan() { }
    }
    public static class SeatData { public static bool GetPassengerSeat(int id, out Vector3 p) { p = default; return true; } }
    internal class PartMount
    {
        public void RestoreJoint() { }
        public bool Dirty => false;
        public bool Installed => false;
        public void Poll() { }
        public void Apply(PacketReader reader) { }
        public void Write(PacketWriter writer) { }
        public static Dictionary<GameObject, PartMount> Scan(IEnumerable<GameObject> items) => new();
    }
    internal static class PlayerEquipment
    {
        public static GameObject Held;
        public static GameObject HeldObject() => Held;
        public static void Bind() { }
        public static byte ToolCode() => 0;
        public static void Poll() { }
        public static GameObject ShowTool(Transform hand, int id) => null;
    }
    public static class GameAccess
    {
        public static GameObject Player;
        public static bool MoneyFound, VitalsFound; public static float Cash;
        public static float GetMoney() => Cash;
        public static void SetMoney(float m) { Cash = m; }
        public static bool GetClock(out float t) { t = 0; return false; }
        public static void SetClock(float t) { }
        public static void Probe() { }
        public static string ProbeReport() => "test";
        public static bool GetVitals(out float a, out float b, out float c, out float d, out float e, out float f) { a = b = c = d = e = f = 0; return false; }
        public static void SetVitals(params float[] v) { }
    }
    public static class Compat { public static T GetComponentInChildren<T>(GameObject g, bool b) => default; }
    public static class SecondSatsuma { public static void Reset() { } public static bool EnsureCreated() => false; }
    public static class PartsDoubler { public static void Reset() { } public static void Run() { } public static Dictionary<string, GameObject> Clones = new(), Originals = new(); }
    public static class DevAudit { public static void Run() { } }
}
