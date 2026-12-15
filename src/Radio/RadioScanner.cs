using System.Collections.Generic;
using MSCLoader;
using UnityEngine;
using HutongGames.PlayMaker;

namespace BetterRadio
{
    /// <summary>
    /// Ищет PlayMaker FSM "Knob" на объектах RadioTuner у всех машин
    /// и создаёт для каждого найденного радио наш AudioSource.
    /// </summary>
    public static class RadioScanner
    {
        public static void Scan(List<RadioInstance> radios, RadioInstance activeRadio, out bool activeRemoved)
        {
            activeRemoved = false;

            for (int i = radios.Count - 1; i >= 0; i--)
            {
                var r = radios[i];
                if (r.TunerFsm == null || r.Root == null)
                {
                    if (activeRadio == r) activeRemoved = true;
                    radios.RemoveAt(i);
                }
            }

            // PlayMaker сам ведёт список всех FSM — без аллокаций Resources.FindObjectsOfTypeAll
            var allFsms = PlayMakerFSM.FsmList;
            if (allFsms == null) return;

            foreach (var fsm in allFsms)
            {
                if (fsm == null || fsm.gameObject == null) continue;
                if (fsm.gameObject.hideFlags != HideFlags.None) continue;
                if (fsm.FsmName != "Knob") continue;
                if (fsm.gameObject.name != "RadioTuner") continue;

                var tuneVar = fsm.FsmVariables.GetFsmFloat("Tune");
                if (tuneVar == null) continue;

                bool alreadyTracked = false;
                foreach (var r in radios)
                {
                    if (r.TunerFsm == fsm) { alreadyTracked = true; break; }
                }
                if (alreadyTracked) continue;

                Transform rootRadio = fsm.transform.root;
                if (rootRadio == null) continue;

                PlayMakerFSM volFsm = FindVolumeFsm(rootRadio);

                // Звук выводится через штатный радиотракт игры (RADIO/RadioChannels/Static),
                // поэтому свой AudioSource здесь больше не нужен.
                radios.Add(new RadioInstance
                {
                    TunerFsm = fsm,
                    VolumeFsm = volFsm,
                    Root = rootRadio
                });

                ModConsole.Print($"[BetterRadio] Найдено радио: {rootRadio.name} (громкость: {(volFsm != null ? volFsm.gameObject.name : "нет")})");
            }
        }

        private static PlayMakerFSM FindVolumeFsm(Transform rootRadio)
        {
            PlayMakerFSM[] rootFsms = rootRadio.GetComponentsInChildren<PlayMakerFSM>(true);
            foreach (var f in rootFsms)
            {
                if (f == null || f.FsmName != "Knob") continue;
                string n = f.gameObject.name;
                if (n != "RadioVolume" && n != "Volume" && n != "Power") continue;
                if (f.FsmVariables.GetFsmFloat("Volume") != null)
                    return f;
            }
            return null;
        }
    }
}
