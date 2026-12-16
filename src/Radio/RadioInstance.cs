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
        /// <summary>Домашний стерео/бумбокс (каналы переключаются кнопкой, без ручки частоты).</summary>
        public bool IsBoombox;
        /// <summary>Портативное радио (предмет radio(itemx)/radio(Clone)).</summary>
        public bool IsPortable;
        /// <summary>Автомобильный CD-плеер вместо штатной магнитолы.</summary>
        public bool IsCdPlayer;

        /// <summary>
        /// Включено ли радио: PlayMaker FSM ручки громкости/настройки остаётся
        /// в состоянии OFF/Off, когда приёмник выключен (при этом Tune может
        /// по-прежнему указывать на 76 МГц).
        /// </summary>
        public bool IsPoweredOn()
        {
            if (IsBoombox || IsPortable || IsCdPlayer) return true;
            if (TunerFsm == null) return false;
            if (VolumeFsm != null && IsOffState(VolumeFsm.ActiveStateName)) return false;
            if (IsOffState(TunerFsm.ActiveStateName)) return false;
            return true;
        }

        private static bool IsOffState(string stateName)
        {
            return stateName == "OFF" || stateName == "Off" || stateName == "off";
        }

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
