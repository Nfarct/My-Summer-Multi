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
        public static float Min(float x, float y) => Math.Min(x, y);
        public static float Max(float x, float y) => Math.Max(x, y);
        public static float Abs(float x) => Math.Abs(x);
    }
    public class Time { public static int frameCount; public static float time, deltaTime = 0.1f; }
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
        public float speed; public Animation this[string key] => this;
        public object GetClip(string name) => null;
        public void CrossFade(string name, float fade) { }
    }
    public class SkinnedMeshRenderer { public bool enabled; public GameObject gameObject; }
    public class Animator : Behaviour { public void SetBool(string p, bool v) { } public void SetFloat(string p, float v) { } }
    public enum KeyCode { None, Return, F, F5, F4, F8, Escape, KeypadEnter, T }
    public static class Debug { public static void Log(string s) { } }
    public static class Input
    {
        public static KeyCode? Pressed;
        public static string inputString = "";
        public static bool GetKeyDown(KeyCode k) => Pressed == k;
    }
    public static class Application { public static string persistentDataPath => Environment.GetEnvironmentVariable("USERPROFILE"); }
    public struct Rect { public Rect(float x, float y, float w, float h) { } }
    public class Screen { public static int width, height; }
    public enum EventType { Repaint, KeyDown, Used }
    public class Event
    {
        public static Event current = new Event();
        public EventType type;
        public KeyCode keyCode;
        public char character;
        public void Use() { type = EventType.Used; }
    }
    public struct Color
    {
        public static Color white;
        public Color(float r, float g, float b, float a) { }
    }
    public static class GUI
    {
        public static Color color;
        public static string Focus, Typed;
        public static void Label(Rect r, string s) { }
        public static bool Button(Rect r, string s) => false;
        public static void SetNextControlName(string name) { }
        public static void FocusControl(string name) => Focus = name;
        public static string GetNameOfFocusedControl() => Focus;
        public static string TextField(Rect r, string value, int length)
        {
            // Model a focused IMGUI field that consumes the event before returning.
            if (Event.current.type == EventType.KeyDown) Event.current.Use();
            string result = Typed ?? value;
            Typed = null;
            return result;
        }
    }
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
    public class DummyHost
    {
        public bool Active;
        public void Start(string x, string y, string z, bool sharedCar) { }
        public void Stop() { }
        public bool Poll() => false;
    }
    public class MpMenu
    {
        public bool DisconnectOnNextFrame, ConnectOnNextFrame, StopHost, StartHost, SharedCar, PortholeMode, Connected, Connecting, Visible;
        public void Preview(bool game,int id) {} public int Model, Outfit, Tint, Pants, Shoes; public bool Changed;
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
        public static IEnumerable<GameObject> DatabaseParts() => Array.Empty<GameObject>();
        public void RestoreJoint() { }
        public bool Dirty => false;
        public bool Pending { get; set; }
        public bool Installed { get; set; }
        public void Poll() { }
        public void Apply(PacketReader reader)
        {
            if (reader.Remaining >= 3 && reader.ReadByte() == 1) Installed = reader.ReadByte() != 0;
        }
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
    internal class WeatherSync
    {
        internal void Bind() {}
        internal void Write(MscMp.Shared.PacketWriter w) {}
        internal void Apply(MscMp.Shared.WeatherState s) {}
    }
    internal static class ChatMovement { internal static void Set(bool typing) {} }
    internal static class CheckpointScene
    {
        internal static void Menu() {}
        internal static bool RestorePlayer(PlayerNetState state) => true;
        internal static bool Place(CargoState state, Rigidbody body) => true;
        internal static bool Unchanged(CargoState a, CargoState b) => false;
        internal static CargoState Locate(string key, Rigidbody body) => new CargoState { Key=key, Vehicle=CargoState.World };
    }
    internal static class VehiclePlacement
    {
        internal static void Move(Rigidbody body, Vector3 position, Quaternion rotation)
        {
            body.position = position;
            body.rotation = rotation;
            body.velocity = body.angularVelocity = Vector3.zero;
        }
    }
    internal class VehicleControls
    {
        public void Capture(ref MscMp.Shared.VehicleNetState s) {}
        public void Apply(MscMp.Shared.VehicleNetState s) {}
    }
    public class AvatarPose : UnityEngine.MonoBehaviour
    {
        public void Bind(UnityEngine.GameObject v,byte o,byte t) {}
        public void Show(MscMp.Shared.PlayerNetState s,int id,bool passenger) {}
        public static void Read(ref MscMp.Shared.PlayerNetState s) {}
    }
    internal class ServiceSync
    {
        internal ServiceSync(MscMp.Client.Net.MpConnection net, VehicleSync vehicles) {}
        internal void Scan() {}
        internal void Reset() {}
        internal void Update(float dt) {}
        internal void Receive(MsgType type, PacketReader reader) {}
    }
    internal class SceneSync
    {
        internal SceneSync(MscMp.Client.Net.MpConnection net) {}
        public int Count => 0;
        internal void Reset() {}
        internal void Scan() {}
        internal void Update(float dt) {}
        internal void Receive(MscMp.Shared.PacketReader r) { MscMp.Shared.InteractionState.Read(r); }
    }
    internal class ProductSync
    {
        internal class StoreDouble
        {
            internal void Receive(MscMp.Shared.PacketReader r) { r.ReadString();r.ReadInt32(); }
        }
        internal StoreDouble Store = new StoreDouble();
        internal ProductSync(MscMp.Client.Net.MpConnection net,ItemSync items) {}
        internal void Reset() {}
        internal void Scan() {}
        internal void Update(bool leaving = false) {}
        internal void Receive(MscMp.Shared.PacketReader r) { MscMp.Shared.ProductState.Read(r); }
    }
    public static class GameAccess
    {
        public static GameObject Player;
        public static bool MoneyFound, VitalsFound; public static float Cash;
        public static float GetMoney() => Cash;
        public static void SetMoney(float m) { Cash = m; }
        public static int Day;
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
