// Minimal compile-time reference stubs for PlayMaker APIs used by BetterRadio.
using System.Collections.Generic;
using UnityEngine;

namespace HutongGames.PlayMaker
{
    public class FsmFloat
    {
        public float Value { get; set; }
    }

    public class FsmInt
    {
        public int Value { get; set; }
    }

    public class FsmBool
    {
        public bool Value { get; set; }
    }

    public class FsmGameObject
    {
        public GameObject Value { get; set; }
    }

    public class FsmVariables
    {
        public static FsmVariables GlobalVariables { get { return new FsmVariables(); } }
        public FsmFloat GetFsmFloat(string name) { return null; }
        public FsmInt GetFsmInt(string name) { return null; }
        public FsmBool GetFsmBool(string name) { return null; }
        public FsmGameObject GetFsmGameObject(string name) { return null; }
        public FsmFloat FindFsmFloat(string name) { return null; }
        public FsmInt FindFsmInt(string name) { return null; }
        public FsmBool FindFsmBool(string name) { return null; }
        public FsmGameObject FindFsmGameObject(string name) { return null; }
    }

    public class PlayMakerGUI : MonoBehaviour
    {
        public static bool LockCursor { get; set; }
        public static bool HideCursor { get; set; }
    }

    public class PlayMakerFSM : MonoBehaviour
    {
        public static List<PlayMakerFSM> FsmList { get { return new List<PlayMakerFSM>(); } }
        public string FsmName { get { return ""; } }
        public string ActiveStateName { get { return ""; } }
        public FsmVariables FsmVariables { get { return new FsmVariables(); } }
        public void SendEvent(string eventName) { }
    }
}
