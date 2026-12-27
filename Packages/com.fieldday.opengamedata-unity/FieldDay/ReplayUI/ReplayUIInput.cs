#if UNITY_2019_3_OR_NEWER
using UnityEngine;
using UnityEngine.EventSystems;

namespace OGD.Replay {

    /// <summary>
    /// Feeds a replay's input to Unity UI. Set it as the inputOverride of the scene's input module.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ReplayUIInput : BaseInput {
        /// <summary>
        /// Returns the input to use for the module: a replay-aware one when recording or replaying, otherwise null, Unity's default.
        /// </summary>
        static public BaseInput For(BaseInputModule module) {
            if (!module || !(OGDReplay.IsActive || ReplayLauncher.IsPreparing)) return null;
            ReplayUIInput input = module.GetComponent<ReplayUIInput>();
            return input ? input : module.gameObject.AddComponent<ReplayUIInput>();
        }

        public override bool mousePresent { get { return ReplayInput.mousePresent; } }
        public override Vector2 mousePosition { get { return ReplayInput.mousePosition; } }
        public override Vector2 mouseScrollDelta { get { return ReplayInput.mouseScrollDelta; } }
        public override bool touchSupported { get { return ReplayInput.touchSupported; } }
        public override int touchCount { get { return ReplayInput.touchCount; } }
        public override Touch GetTouch(int index) { return ReplayInput.GetTouch(index); }
        public override bool GetMouseButton(int button) { return ReplayInput.GetMouseButton(button); }
        public override bool GetMouseButtonDown(int button) { return ReplayInput.GetMouseButtonDown(button); }
        public override bool GetMouseButtonUp(int button) { return ReplayInput.GetMouseButtonUp(button); }

        // Navigation axes (Submit, Cancel, Horizontal, Vertical) aren't recorded. They're switched off in both runs
        // rather than working in one and not the other.
        public override float GetAxisRaw(string axisName) { return OGDReplay.IsActive ? 0 : base.GetAxisRaw(axisName); }
        public override bool GetButtonDown(string buttonName) { return !OGDReplay.IsActive && base.GetButtonDown(buttonName); }

        // Unity UI stops responding when the window loses focus, which would derail a replay someone is only watching
        private void OnApplicationFocus(bool focus) {
            if (!focus && OGDReplay.IsPlaying) {
                EventSystem system = GetComponent<EventSystem>();
                if (system) system.SendMessage("OnApplicationFocus", true, SendMessageOptions.DontRequireReceiver);
            }
        }
    }
}
#endif // UNITY_2019_3_OR_NEWER
