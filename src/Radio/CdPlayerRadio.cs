using BetterRadio.Api;
using HutongGames.PlayMaker;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// In-car CD player ("CDPlayer1" / "cd player(Clone)") has no frequency
    /// tuning: radio stations are cycled by the ChangeChannel FSM. It shares
    /// RADIO/RadioChannels with the rest of the radio system. Custom stations
    /// are inserted into the station cycle the same way as on the home stereo.
    /// </summary>
    public class CdPlayerRadio : ChannelCycleRadioBase
    {
        public PlayMakerFSM VolumeFsm;

        public float SettingsVolume
        {
            get
            {
                if (VolumeFsm == null) return -1f;
                var v = VolumeFsm.FsmVariables.GetFsmFloat("Volume");
                return v != null ? v.Value : -1f;
            }
        }

        public static CdPlayerRadio TryCreate(PlayMakerFSM changeChannel)
        {
            if (changeChannel == null || changeChannel.FsmName != "ChangeChannel") return null;

            Transform cdRoot = null;
            Transform t = changeChannel.transform;
            while (t != null)
            {
                string name = (t.name ?? "").ToLowerInvariant();
                if (name == "stereos")
                    return null; // handled by BoomboxRadio
                if (name == "cdplayer1" || name.StartsWith("cd player"))
                {
                    cdRoot = t;
                    break;
                }
                t = t.parent;
            }
            if (cdRoot == null) return null;

            PlayMakerFSM changeTrack = null;
            PlayMakerFSM volumeFsm = null;
            PlayMakerFSM[] fsms = cdRoot.GetComponentsInChildren<PlayMakerFSM>(true);
            if (fsms != null)
            {
                for (int i = 0; i < fsms.Length; i++)
                {
                    PlayMakerFSM fsm = fsms[i];
                    if (fsm == null) continue;
                    if (fsm.gameObject == changeChannel.gameObject && fsm.FsmName == "ChangeTrack")
                        changeTrack = fsm;
                    if (volumeFsm == null && fsm.FsmVariables.GetFsmFloat("Volume") != null)
                    {
                        string goName = fsm.gameObject != null ? fsm.gameObject.name : "";
                        if (goName == "CDplrVolume" || fsm.FsmName == "Knob")
                            volumeFsm = fsm;
                    }
                }
            }

            TextMesh display = FindDisplay(cdRoot);
            if (display == null) return null;

            return new CdPlayerRadio
            {
                ChangeChannelFsm = changeChannel,
                ChangeTrackFsm = changeTrack,
                VolumeFsm = volumeFsm,
                Display = display,
                Root = cdRoot,
                Instance = new RadioInstance
                {
                    Root = cdRoot.transform.root,
                    IsCdPlayer = true
                }
            };
        }

        private static TextMesh FindDisplay(Transform root)
        {
            TextMesh[] texts = root.GetComponentsInChildren<TextMesh>(true);
            if (texts == null) return null;
            TextMesh fallback = null;
            for (int i = 0; i < texts.Length; i++)
            {
                TextMesh text = texts[i];
                if (text == null) continue;
                string name = text.gameObject != null ? text.gameObject.name : "";
                if (string.Equals(name, "LCD", System.StringComparison.OrdinalIgnoreCase))
                    return text;
                if (fallback == null && name.IndexOf("LCD", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    fallback = text;
            }
            return fallback;
        }

        protected override bool IsRadioRootValid(Transform radioChannels)
        {
            return radioChannels == null || Instance == null || Instance.Root == null ||
                IsUnder(radioChannels, Instance.Root);
        }

        protected override bool ShouldSkipFsm(PlayMakerFSM fsm, PlayMakerFSM radioChannelsFsm)
        {
            if (fsm == VolumeFsm) return true;
            string goName = fsm.gameObject != null ? fsm.gameObject.name : "";
            if (goName == "CDplrVolume" || goName == "CDSwitch" || goName == "RadioCDSwitch" ||
                goName == "Volume" || goName == "Settings" || goName == "Vol" || goName == "Bass")
                return true;
            if (goName == "TrackChannelSwitch") return true;
            return fsm.FsmName == "GUIinteraction";
        }
    }
}
