using UnityEngine;
using HutongGames.PlayMaker;

namespace BetterRadio
{
    /// <summary>
    /// Одно найденное радио в машине: ручка частоты, ручка громкости и наш источник звука.
    /// </summary>
    public class RadioInstance
    {
        public PlayMakerFSM TunerFsm;
        public PlayMakerFSM VolumeFsm;
        public Transform Root;
        public string CurrentService = "";
        public float LastTune = -1f;

        public float ReadTune()
        {
            if (TunerFsm == null) return -1f;
            var v = TunerFsm.FsmVariables.GetFsmFloat("Tune");
            return v != null ? v.Value : -1f;
        }

        public float ReadVolume()
        {
            if (VolumeFsm == null) return 1f;
            var v = VolumeFsm.FsmVariables.GetFsmFloat("Volume");
            return v != null ? Mathf.Clamp01(v.Value) : 1f;
        }
    }
}
