// Minimal compile-time reference stubs for Unity 5.0 APIs used by BetterRadio.
// They are only used for GitHub Actions compile checks (real game DLLs are not redistributable).
using System;
using System.Collections;
using System.Collections.Generic;

namespace UnityEngine
{
    public enum HideFlags { None = 0 }

    public class Object
    {
        public string name;
        public HideFlags hideFlags;
        public static void Destroy(Object obj) { }
        public static void DontDestroyOnLoad(Object target) { }
    }

    public class Component : Object
    {
        public GameObject gameObject { get { return null; } }
        public Transform transform { get { return null; } }
        public T GetComponent<T>() { return default(T); }
        public T[] GetComponentsInChildren<T>(bool includeInactive = false) { return new T[0]; }
    }

    public class Behaviour : Component
    {
        public bool enabled { get; set; }
    }

    public class MonoBehaviour : Behaviour { }

    public class GameObject : Object
    {
        public GameObject() { }
        public GameObject(string name) { this.name = name; }
        public Transform transform { get { return null; } }
        public bool activeInHierarchy { get { return true; } }
        public bool activeSelf { get { return true; } }
        public void SetActive(bool value) { }
        public T AddComponent<T>() where T : Component, new() { return new T(); }
        public T GetComponent<T>() { return default(T); }
        public T[] GetComponentsInChildren<T>(bool includeInactive = false) { return new T[0]; }
        public static GameObject Find(string name) { return null; }
        public static T[] FindObjectsOfType<T>() { return new T[0]; }
    }

    public class Transform : Component, IEnumerable
    {
        public Transform parent { get { return null; } }
        public Transform root { get { return this; } }
        public Vector3 position { get; set; }
        public Vector3 localPosition { get; set; }
        public Transform Find(string name) { return null; }
        public void SetParent(Transform parent, bool worldPositionStays) { }
        public IEnumerator GetEnumerator() { return new List<Transform>().GetEnumerator(); }
    }

    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z = 0f) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero { get { return new Vector3(); } }
        public float sqrMagnitude { get { return x * x + y * y + z * z; } }
        public float magnitude { get { return (float)Math.Sqrt(sqrMagnitude); } }
        public static Vector3 operator -(Vector3 a, Vector3 b) { return new Vector3 { x = a.x - b.x, y = a.y - b.y, z = a.z - b.z }; }
        public static float Distance(Vector3 a, Vector3 b) { return (a - b).magnitude; }
    }

    public struct Ray { }

    public class Collider : Component { }

    public struct RaycastHit
    {
        public Collider collider { get { return null; } }
    }

    public static class Physics
    {
        public static bool Raycast(Ray ray, out RaycastHit hitInfo, float maxDistance)
        {
            hitInfo = new RaycastHit();
            return false;
        }
    }

    public static class Input
    {
        public static Vector3 mousePosition { get { return new Vector3(); } }
        public static bool GetMouseButtonDown(int button) { return false; }
        public static bool GetKeyDown(KeyCode key) { return false; }
    }

    public class TextMesh : Component
    {
        public string text { get; set; }
    }

    public static class Mathf
    {
        public static float Abs(float f) { return Math.Abs(f); }
        public static float Max(float a, float b) { return a > b ? a : b; }
        public static float Min(float a, float b) { return a < b ? a : b; }
        public static float Clamp01(float f) { return f < 0f ? 0f : (f > 1f ? 1f : f); }
        public static float Clamp(float f, float min, float max) { return f < min ? min : (f > max ? max : f); }
    }

    public static class Time
    {
        public static float time { get { return 0f; } }
        public static float realtimeSinceStartup { get { return 0f; } }
    }

    public static class Screen
    {
        public static bool fullScreen { get; set; }
        public static int width { get { return 1920; } }
        public static int height { get { return 1080; } }
        public static void SetResolution(int width, int height, bool fullscreen) { }
    }

    public class AudioClip : Object
    {
        public delegate void PCMReaderCallback(float[] data);
        public static AudioClip Create(string name, int lengthSamples, int channels, int frequency, bool stream, PCMReaderCallback callback)
        {
            return new AudioClip();
        }
    }

    public class AudioSource : Behaviour
    {
        public AudioClip clip { get; set; }
        public bool playOnAwake { get; set; }
        public bool loop { get; set; }
        public bool mute { get; set; }
        public bool isPlaying { get { return false; } }
        public float spatialBlend { get; set; }
        public float dopplerLevel { get; set; }
        public float volume { get; set; }
        public float minDistance { get; set; }
        public float maxDistance { get; set; }
        public float panStereo { get; set; }
        public float time { get; set; }
        public void Play() { }
        public void Stop() { }
    }

    public class AudioHighPassFilter : Behaviour
    {
        public float cutoffFrequency { get; set; }
    }

    public class Camera : Behaviour
    {
        public static Camera main { get { return null; } }
        public Ray ScreenPointToRay(Vector3 position) { return new Ray(); }
    }

    public enum SystemLanguage
    {
        English = 0,
        Russian = 14
    }

    public static class Application
    {
        public static string persistentDataPath { get { return System.IO.Path.GetTempPath(); } }
        public static SystemLanguage systemLanguage { get { return SystemLanguage.English; } }
        public static void OpenURL(string url) { }
    }

    public enum KeyCode { None = 0, Escape = 27, F6 = 289, F7 = 290, F8 = 291 }

    public struct Rect
    {
        public float x, y, width, height;
        public float xMax { get { return x + width; } }
        public float yMax { get { return y + height; } }
        public Rect(float x, float y, float width, float height)
        {
            this.x = x; this.y = y; this.width = width; this.height = height;
        }
    }

    public struct Vector2
    {
        public float x, y;
        public static Vector2 zero { get { return new Vector2(); } }
        public Vector2(float x, float y) { this.x = x; this.y = y; }
    }

    public struct Color
    {
        public float r, g, b, a;
        public Color(float r, float g, float b, float a = 1f)
        {
            this.r = r; this.g = g; this.b = b; this.a = a;
        }
        public static Color white { get { return new Color(1f, 1f, 1f, 1f); } }
        public static Color black { get { return new Color(0f, 0f, 0f, 1f); } }
        public static Color red { get { return new Color(1f, 0f, 0f, 1f); } }
        public static Color cyan { get { return new Color(0f, 1f, 1f, 1f); } }
    }

    public struct Quaternion
    {
        public static Quaternion identity { get { return new Quaternion(); } }
    }

    public struct Matrix4x4
    {
        public static Matrix4x4 identity { get { return new Matrix4x4(); } }
        public static Matrix4x4 TRS(Vector3 pos, Quaternion q, Vector3 s) { return new Matrix4x4(); }
    }

    public class RectOffset
    {
        public int left, right, top, bottom;
        public RectOffset(int left, int right, int top, int bottom)
        {
            this.left = left; this.right = right; this.top = top; this.bottom = bottom;
        }
    }

    public enum FontStyle { Normal = 0, Bold = 1, Italic = 2, BoldAndItalic = 3 }
    public enum TextAnchor
    {
        UpperLeft = 0, UpperCenter = 1, UpperRight = 2,
        MiddleLeft = 3, MiddleCenter = 4, MiddleRight = 5,
        LowerLeft = 6, LowerCenter = 7, LowerRight = 8
    }
    public enum TextClipping { Overflow = 0, Clip = 1, Ellipsis = 2 }

    public class Texture2D : Object
    {
        public Texture2D(int width, int height) { }
        public void SetPixel(int x, int y, Color color) { }
        public void Apply() { }
    }

    public class Font : Object
    {
        public static Font CreateDynamicFontFromOSFont(string fontname, int size) { return new Font(); }
    }

    public class GUIStyleState
    {
        public Texture2D background;
        public Color textColor;
    }

    public class GUIStyle
    {
        private GUIStyleState _normal = new GUIStyleState();
        private GUIStyleState _hover = new GUIStyleState();
        private GUIStyleState _active = new GUIStyleState();
        private GUIStyleState _focused = new GUIStyleState();
        public Font font;
        public int fontSize;
        public FontStyle fontStyle;
        public TextAnchor alignment;
        public bool wordWrap;
        public bool richText;
        public TextClipping clipping;
        public RectOffset border;
        public RectOffset padding;
        public RectOffset margin;
        public float fixedHeight;
        public GUIStyleState normal { get { return _normal; } set { _normal = value ?? new GUIStyleState(); } }
        public GUIStyleState hover { get { return _hover; } set { _hover = value ?? new GUIStyleState(); } }
        public GUIStyleState active { get { return _active; } set { _active = value ?? new GUIStyleState(); } }
        public GUIStyleState focused { get { return _focused; } set { _focused = value ?? new GUIStyleState(); } }
        public GUIStyle() { }
        public GUIStyle(GUIStyle other) { }
    }

    public class GUISkin : Object
    {
        public GUIStyle label = new GUIStyle();
        public GUIStyle button = new GUIStyle();
        public GUIStyle textField = new GUIStyle();
        public GUIStyle box = new GUIStyle();
        public GUIStyle toggle = new GUIStyle();
    }

    public class GUILayoutOption { }

    public enum EventType { Layout = 8, Repaint = 7, MouseDown = 0, MouseUp = 1, MouseDrag = 3, KeyDown = 4, KeyUp = 5 }

    public class Event
    {
        public static Event current { get { return new Event(); } }
        public EventType type;
        public Vector2 mousePosition;
        public int button;
    }

    public static class GUI
    {
        public static Matrix4x4 matrix { get; set; }
        public static GUISkin skin { get { return new GUISkin(); } }
        public static Color color { get; set; }
        public static Color backgroundColor { get; set; }
        public static void Box(Rect position, string text) { }
        public static void Box(Rect position, string text, GUIStyle style) { }
        public static void Label(Rect position, string text, GUIStyle style) { }
        public static bool Button(Rect position, string text, GUIStyle style) { return false; }
        public static string TextField(Rect position, string text, int maxLength, GUIStyle style) { return text; }
    }

    public static class GUILayout
    {
        public static void BeginArea(Rect screenRect) { }
        public static void EndArea() { }
        public static void BeginHorizontal(params GUILayoutOption[] options) { }
        public static void BeginHorizontal(GUIStyle style, params GUILayoutOption[] options) { }
        public static void EndHorizontal() { }
        public static void BeginVertical(params GUILayoutOption[] options) { }
        public static void BeginVertical(GUIStyle style, params GUILayoutOption[] options) { }
        public static void EndVertical() { }
        public static Vector2 BeginScrollView(Vector2 scrollPosition, params GUILayoutOption[] options) { return scrollPosition; }
        public static void EndScrollView() { }
        public static void Label(string text, GUIStyle style, params GUILayoutOption[] options) { }
        public static bool Button(string text, GUIStyle style, params GUILayoutOption[] options) { return false; }
        public static string TextField(string text, GUIStyle style, params GUILayoutOption[] options) { return text; }
        public static bool Toggle(bool value, string text, GUIStyle style, params GUILayoutOption[] options) { return value; }
        public static void Space(float pixels) { }
        public static void FlexibleSpace() { }
        public static GUILayoutOption Width(float width) { return new GUILayoutOption(); }
        public static GUILayoutOption Height(float height) { return new GUILayoutOption(); }
        public static GUILayoutOption ExpandWidth(bool expand) { return new GUILayoutOption(); }
        public static GUILayoutOption ExpandHeight(bool expand) { return new GUILayoutOption(); }
    }

    public enum CursorLockMode { None = 0, Locked = 1, Confined = 2 }

    public static class Cursor
    {
        public static bool visible { get; set; }
        public static CursorLockMode lockState { get; set; }
    }
}
