// Minimal compile-time reference stubs for PlayMaker APIs used by BetterRadio.
using System.Collections.Generic;
using UnityEngine;

namespace HutongGames.PlayMaker
{
    public class FsmFloat
    {
        public float Value { get; set; }
    }

    public class FsmGameObject
    {
        public GameObject Value { get; set; }
    }

    public class FsmVariables
    {
        public FsmFloat GetFsmFloat(string name) { return null; }
        public FsmGameObject GetFsmGameObject(string name) { return null; }
    }

    public class PlayMakerFSM : MonoBehaviour
    {
        public static List<PlayMakerFSM> FsmList { get { return new List<PlayMakerFSM>(); } }
        public string FsmName { get { return ""; } }
        public FsmVariables FsmVariables { get { return new FsmVariables(); } }
    }
}
