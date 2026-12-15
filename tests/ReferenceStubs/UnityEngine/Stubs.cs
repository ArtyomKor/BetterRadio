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
    }

    public class TextMesh : Component
    {
        public string text { get; set; }
    }

    public static class Mathf
    {
        public static float Abs(float f) { return Math.Abs(f); }
        public static float Max(float a, float b) { return a > b ? a : b; }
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

    public enum KeyCode { None = 0, F6 = 289 }
}
