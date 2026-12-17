using BetterRadio.Api;
using HutongGames.PlayMaker;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Home stereo / boombox ("Stereos") shares RADIO/RadioChannels but has no
    /// tuning knob: channels are cycled by the ChangeChannel FSM. The mod adds
    /// all registered home-stereo stations (ordered by ChannelOrder) before the
    /// first vanilla station while keeping the vanilla cycle untouched.
    /// </summary>
    public class BoomboxRadio : ChannelCycleRadioBase
    {
        public PlayMakerFSM SettingsFsm;

        public float SettingsVolume
        {
            get
            {
                if (SettingsFsm == null) return -1f;
                var v = SettingsFsm.FsmVariables.GetFsmFloat("Volume");
                return v != null ? v.Value : -1f;
            }
        }

        public float SettingsBass
        {
            get
            {
                if (SettingsFsm == null) return -1f;
                var v = SettingsFsm.FsmVariables.GetFsmFloat("Bass");
                return v != null ? v.Value : -1f;
            }
        }

        public static BoomboxRadio TryCreate(PlayMakerFSM changeChannel)
        {
            if (changeChannel == null || changeChannel.FsmName != "ChangeChannel") return null;

            Transform stereoRoot = null;
            Transform t = changeChannel.transform;
            while (t != null)
            {
                if (t.name == "Stereos")
                {
                    stereoRoot = t;
                    break;
                }
                t = t.parent;
            }
            if (stereoRoot == null) return null;

            PlayMakerFSM changeTrack = null;
            PlayMakerFSM settings = null;
            PlayMakerFSM[] fsms = stereoRoot.GetComponentsInChildren<PlayMakerFSM>(true);
            if (fsms != null)
            {
                for (int i = 0; i < fsms.Length; i++)
                {
                    PlayMakerFSM fsm = fsms[i];
                    if (fsm == null) continue;
                    if (fsm.gameObject == changeChannel.gameObject && fsm.FsmName == "ChangeTrack")
                        changeTrack = fsm;
                    else if (fsm.FsmName == "Settings")
                        settings = fsm;
                }
            }

            TextMesh display = FindDisplay(stereoRoot);
            if (display == null) return null;

            return new BoomboxRadio
            {
                ChangeChannelFsm = changeChannel,
                ChangeTrackFsm = changeTrack,
                SettingsFsm = settings,
                Display = display,
                Root = stereoRoot,
                Instance = new RadioInstance
                {
                    Root = stereoRoot,
                    IsBoombox = true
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
                Transform t = text.transform;
                if (t.parent != null && t.parent.name == "Screen" && t.gameObject.name == "LCD")
                    return text;
                if (fallback == null && t.gameObject.name == "LCD") fallback = text;
            }
            return fallback;
        }

        protected override bool IsRadioRootValid(Transform radioChannels)
        {
            return radioChannels == null || IsUnder(radioChannels, Root);
        }

        protected override bool ShouldSkipFsm(PlayMakerFSM fsm, PlayMakerFSM radioChannelsFsm)
        {
            if (fsm == SettingsFsm) return true;
            string goName = fsm.gameObject != null ? fsm.gameObject.name : "";
            if (goName == "RadioCDSwitch" || goName == "Volume" ||
                goName == "Settings" || goName == "Vol" || goName == "Bass")
                return true;
            if (goName == "TrackChannelSwitch") return true;
            if (fsm.FsmName == "GUIinteraction") return true;
            Transform screen = Display != null ? Display.transform.parent : null;
            return screen != null && IsUnder(fsm.transform, screen);
        }
    }
}
