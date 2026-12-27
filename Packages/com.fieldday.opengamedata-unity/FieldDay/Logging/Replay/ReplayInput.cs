#if UNITY_2019_3_OR_NEWER
using UnityEngine;

namespace OGD.Replay {

    /// <summary>
    /// Stands in for UnityEngine.Input. Add <c>using Input = OGD.Replay.ReplayInput;</c> to a file and leave its code alone.
    /// Reads the real devices, except in a replay, when it reads the recording.
    /// </summary>
    static public class ReplayInput {
        static private bool Playing { get { return OGDReplay.IsPlaying; } }

        static public Vector3 mousePosition { get { return Playing ? OGDReplay.PlayedPointer() : Input.mousePosition; } }
        static public Vector2 mouseScrollDelta { get { return Playing ? OGDReplay.PlayedScroll() : Input.mouseScrollDelta; } }
        static public bool mousePresent { get { return Playing ? OGDReplay.PlayedMousePresent() : Input.mousePresent; } }
        static public bool touchSupported { get { return Playing ? OGDReplay.PlayedTouchSupported() : Input.touchSupported; } }
        static public int touchCount { get { return Playing ? OGDReplay.PlayedTouchCount() : Input.touchCount; } }

        static public Touch GetTouch(int index) { return Playing ? OGDReplay.PlayedTouch(index) : Input.GetTouch(index); }

        static public Touch[] touches {
            get {
                if (!Playing) return Input.touches;
                Touch[] result = new Touch[touchCount];
                for (int i = 0; i < result.Length; i++) result[i] = GetTouch(i);
                return result;
            }
        }

        static public bool GetMouseButton(int button) { return Playing ? OGDReplay.PlayedButton(button, ReplayKeyState.Held) : Input.GetMouseButton(button); }
        static public bool GetMouseButtonDown(int button) { return Playing ? OGDReplay.PlayedButton(button, ReplayKeyState.Down) : Input.GetMouseButtonDown(button); }
        static public bool GetMouseButtonUp(int button) { return Playing ? OGDReplay.PlayedButton(button, ReplayKeyState.Up) : Input.GetMouseButtonUp(button); }

        static public bool GetKey(KeyCode key) {
            if (Playing) return OGDReplay.PlayedKey(key, ReplayKeyState.Held);
            OGDReplay.WatchKey(key);
            return Input.GetKey(key);
        }

        static public bool GetKeyDown(KeyCode key) {
            if (Playing) return OGDReplay.PlayedKey(key, ReplayKeyState.Down);
            OGDReplay.WatchKey(key);
            return Input.GetKeyDown(key);
        }

        static public bool GetKeyUp(KeyCode key) {
            if (Playing) return OGDReplay.PlayedKey(key, ReplayKeyState.Up);
            OGDReplay.WatchKey(key);
            return Input.GetKeyUp(key);
        }

        static public bool multiTouchEnabled {
            get { return Input.multiTouchEnabled; }
            set { Input.multiTouchEnabled = value; }
        }
    }

    /// <summary>
    /// Stands in for UnityEngine.Time where code reads an absolute clock: <c>using Time = OGD.Replay.ReplayTime;</c>
    /// While recording or replaying, every clock counts only recorded play, so it reads the same in both.
    /// </summary>
    static public class ReplayTime {
        static public float time { get { return (float) timeAsDouble; } }

        static public double timeAsDouble {
            get {
#if UNITY_2020_2_OR_NEWER
                return Time.timeAsDouble + OGDReplay.TimeOffset();
#else
                return Time.time + OGDReplay.TimeOffset();
#endif
            }
        }

        static public float unscaledTime { get { return OGDReplay.OwnsClock ? time : Time.unscaledTime; } }
        static public float timeSinceLevelLoad { get { return OGDReplay.OwnsClock ? time : Time.timeSinceLevelLoad; } }
        static public float realtimeSinceStartup { get { return OGDReplay.OwnsClock ? time : Time.realtimeSinceStartup; } }

        static public double realtimeSinceStartupAsDouble {
            get {
#if UNITY_2020_2_OR_NEWER
                return OGDReplay.OwnsClock ? timeAsDouble : Time.realtimeSinceStartupAsDouble;
#else
                return realtimeSinceStartup;
#endif
            }
        }

        static public float deltaTime { get { return Time.deltaTime; } }
        static public float fixedDeltaTime { get { return Time.fixedDeltaTime; } }
        static public float unscaledDeltaTime { get { return OGDReplay.IsActive ? OGDReplay.FrameDelta() : Time.unscaledDeltaTime; } }
        static public int frameCount { get { return Time.frameCount + OGDReplay.FrameOffset(); } }

        static public float timeScale {
            get { return Time.timeScale; }
            set { Time.timeScale = value; }
        }
    }

    static public partial class OGDReplay {
        static internal double TimeOffset() { return s_OwnsClock ? s_TimeOffset : 0; }
        static internal int FrameOffset() { return s_OwnsClock ? s_FrameCountOffset : 0; }
        static internal float FrameDelta() { return s_FrameDelta; }

        static internal Vector3 PlayedPointer() {
            // a different window size moves everything on screen, so scale to match
            float sx = s_Data.ScreenWidth > 0 ? (float) Screen.width / s_Data.ScreenWidth : 1;
            float sy = s_Data.ScreenHeight > 0 ? (float) Screen.height / s_Data.ScreenHeight : 1;
            return new Vector3(s_Frame.PointerX * sx, s_Frame.PointerY * sy, 0);
        }

        static internal Vector2 PlayedScroll() { return new Vector2(s_Frame.ScrollX, s_Frame.ScrollY); }
        static internal bool PlayedMousePresent() { return s_Data.MousePresent; }
        static internal bool PlayedTouchSupported() { return s_Data.TouchSupported; }
        static internal int PlayedTouchCount() { return s_Frame.Touches.Count; }

        static internal Touch PlayedTouch(int index) {
            ReplayTouch t = s_Frame.Touches[index];
            Vector2 position = new Vector2(t.X, t.Y);
            return new Touch() { fingerId = t.FingerId, phase = (TouchPhase) t.Phase, position = position, rawPosition = position, tapCount = 1, pressure = 1, maximumPossiblePressure = 1 };
        }

        static internal bool PlayedButton(int button, ReplayKeyState state) {
            int bits = state == ReplayKeyState.Held ? s_Frame.ButtonsHeld : state == ReplayKeyState.Down ? s_Frame.ButtonsDown : s_Frame.ButtonsUp;
            return (bits & (1 << button)) != 0;
        }

        static internal bool PlayedKey(KeyCode key, ReplayKeyState state) {
            for (int i = 0; i < s_Frame.Keys.Count; i++) {
                if (s_Frame.Keys[i].Code == (int) key) return (s_Frame.Keys[i].State & state) != 0;
            }
            return false;
        }
    }
}
#endif // UNITY_2019_3_OR_NEWER
