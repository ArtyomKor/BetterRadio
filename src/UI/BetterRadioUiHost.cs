using System;
using HutongGames.PlayMaker;
using MSCLoader;
using UnityEngine;

namespace BetterRadio
{
    /// <summary>
    /// Persistent MonoBehaviour that draws BetterRadio's in-game IMGUI windows
    /// and handles their hotkeys/cursor state.
    /// </summary>
    public sealed class BetterRadioUiHost : MonoBehaviour
    {
        internal static SettingsKeybind WindowKeybind;
        private bool _wasOpen;
        private bool _uiInputLocked;

        private FsmBool _playerInMenu;
        private bool _savedPlayerInMenu;
        private bool _savedPlayMakerLockCursor;
        private bool _savedPlayMakerHideCursor;
        private bool _hasSavedCursorState;
        private bool _savedCursorVisible;
        private CursorLockMode _savedCursorLockState;

        private PlayMakerFSM _suppressedHandFsm;
        private bool _suppressedHandFsmWasEnabled;

        void Update()
        {
            if (WindowKeybind != null && WindowKeybind.GetKeybindDown())
                BetterRadioWindow.Toggle();
            if (BetterRadioWindow.IsOpen && Input.GetKeyDown(KeyCode.Escape))
                BetterRadioWindow.Close();

            if (BetterRadioWindow.IsOpen)
            {
                if (!_uiInputLocked) EnterUiMode();
                KeepUiInputLocked();
                _wasOpen = true;
            }
            else if (_wasOpen)
            {
                _wasOpen = false;
                // Release the game input/cursor lock in LateUpdate so gameplay
                // scripts never see the closing key (Escape) in the same frame.
            }
        }

        void LateUpdate()
        {
            if (BetterRadioWindow.IsOpen)
            {
                if (!_uiInputLocked) EnterUiMode();
                KeepUiInputLocked();
            }
            else if (_uiInputLocked)
            {
                ExitUiMode();
            }
        }

        void OnDisable()
        {
            if (_uiInputLocked) ExitUiMode();
        }

        private void EnterUiMode()
        {
            _uiInputLocked = true;

            try
            {
                FsmVariables globals = FsmVariables.GlobalVariables;
                _playerInMenu = globals != null ? globals.FindFsmBool("PlayerInMenu") : null;
                if (_playerInMenu != null)
                {
                    _savedPlayerInMenu = _playerInMenu.Value;
                    _playerInMenu.Value = true;
                }
            }
            catch
            {
                _playerInMenu = null;
            }

            try
            {
                _savedPlayMakerLockCursor = PlayMakerGUI.LockCursor;
                _savedPlayMakerHideCursor = PlayMakerGUI.HideCursor;
                PlayMakerGUI.LockCursor = false;
                PlayMakerGUI.HideCursor = false;
            }
            catch { }

            try
            {
                _savedCursorVisible = Cursor.visible;
                _savedCursorLockState = Cursor.lockState;
                _hasSavedCursorState = true;
            }
            catch
            {
                _hasSavedCursorState = false;
            }

            SuppressHandInput();
            KeepUiInputLocked();
        }

        private void KeepUiInputLocked()
        {
            try
            {
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
            catch { }

            try
            {
                if (PlayMakerGUI.LockCursor) PlayMakerGUI.LockCursor = false;
                if (PlayMakerGUI.HideCursor) PlayMakerGUI.HideCursor = false;
            }
            catch { }

            try
            {
                if (_playerInMenu != null && !_playerInMenu.Value)
                    _playerInMenu.Value = true;
            }
            catch { }
        }

        private void ExitUiMode()
        {
            _uiInputLocked = false;

            RestoreHandInput();

            try
            {
                if (_playerInMenu != null)
                    _playerInMenu.Value = _savedPlayerInMenu;
            }
            catch { }
            _playerInMenu = null;

            try
            {
                PlayMakerGUI.LockCursor = _savedPlayMakerLockCursor;
                PlayMakerGUI.HideCursor = _savedPlayMakerHideCursor;
            }
            catch { }

            try
            {
                if (_hasSavedCursorState)
                {
                    Cursor.visible = _savedCursorVisible;
                    Cursor.lockState = _savedCursorLockState;
                }
            }
            catch { }
            _hasSavedCursorState = false;
        }

        // While a mod IMGUI window is open, pause the player's hand FSM so UI
        // clicks do not trigger hand interactions/use animations.
        private void SuppressHandInput()
        {
            _suppressedHandFsm = null;
            try
            {
                Transform hand = FindHandTransform();
                if (hand == null) return;
                PlayMakerFSM fsm = hand.GetComponent<PlayMakerFSM>();
                if (fsm == null) return;
                _suppressedHandFsm = fsm;
                _suppressedHandFsmWasEnabled = fsm.enabled;
                if (fsm.enabled) fsm.enabled = false;
            }
            catch
            {
                _suppressedHandFsm = null;
            }
        }

        private static Transform FindHandTransform()
        {
            Transform player = null;
            try
            {
                FsmVariables globals = FsmVariables.GlobalVariables;
                if (globals != null)
                {
                    FsmGameObject savedPlayer = globals.FindFsmGameObject("SavePlayer");
                    if (savedPlayer != null && savedPlayer.Value != null)
                        player = savedPlayer.Value.transform;
                }
            }
            catch { }

            if (player == null)
            {
                try
                {
                    GameObject found = GameObject.Find("PLAYER");
                    if (found != null) player = found.transform;
                }
                catch { }
            }
            if (player == null) return null;

            try
            {
                return player.Find("Pivot/AnimPivot/Camera/FPSCamera/1Hand_Assemble/Hand");
            }
            catch
            {
                return null;
            }
        }

        private void RestoreHandInput()
        {
            try
            {
                if (_suppressedHandFsm != null)
                    _suppressedHandFsm.enabled = _suppressedHandFsmWasEnabled;
            }
            catch { }
            _suppressedHandFsm = null;
        }

        void OnGUI()
        {
            try { BetterRadioWindow.Draw(); }
            catch { }
        }
    }
}
