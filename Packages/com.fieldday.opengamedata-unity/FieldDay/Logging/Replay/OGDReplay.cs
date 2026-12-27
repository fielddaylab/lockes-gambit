#if UNITY_2019_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.SceneManagement;

namespace OGD.Replay {

    /// <summary>
    /// How the game takes part in recording and replay.
    /// </summary>
    public sealed class ReplayOptions {
        /// <summary>Returns whether the game is loading. The timeline stops while it is, since load times never repeat.</summary>
        public Func<bool> IsLoading;

        /// <summary>
        /// Called whenever the timeline resumes, in recording and in replay, with the same seed in both.
        /// Reseed every random source the game owns. UnityEngine.Random is already handled.
        /// </summary>
        public Action<int> OnSeed;

        /// <summary>Scenes before the game proper, such as a click-to-start screen. Never recorded.</summary>
        public string[] IgnoredScenes = new string[0];

        /// <summary>Seconds of play per telemetry event. This much can be lost when a player closes the tab.</summary>
        public float ChunkSeconds = 2;

        /// <summary>Raw bytes per telemetry event. The base64 text has to fit the server's event_data column.</summary>
        public int ChunkBytes = 2400;

        /// <summary>Replace typed characters with 'x', since players may type names.</summary>
        public bool MaskText = true;

        /// <summary>Replay a session even if it was recorded on another build. It will usually diverge.</summary>
        public bool AllowOtherBuild;

        /// <summary>Playback rate. 1 is real time, 0 is as fast as the machine allows.</summary>
        public float Speed = 1;

        /// <summary>Frames to wait for loading or a gate before carrying on without it.</summary>
        public int MaxHoldFrames = 1800;

        /// <summary>Recording stops for good past this many hours of play.</summary>
        public float MaxHours = 3;

        /// <summary>Recording stops if it costs more than this many milliseconds a frame, averaged over 300 frames.</summary>
        public float MaxFrameMs = 2;

        /// <summary>Called once when a replay finishes.</summary>
        public Action<ReplayReport> OnFinished;
    }

    /// <summary>
    /// Measured agreement between a replay and its recording.
    /// </summary>
    public sealed class ReplayReport {
        public bool Finished;
        public int FramesPlayed;
        public int FramesTotal;
        public int HeldFrames;
        public int EventsExpected;
        public int EventsMatched;
        public int ProbesExpected;
        public int ProbesMatched;
        public int FixedStepMismatches;
        public int ForcedGates;
        public int MissingChunk = -1;
        public int FirstDivergedFrame = -1;

        /// <summary>Largest difference, in frames, between when an event was logged and when it was replayed.</summary>
        public int MaxEventFrameOffset;

        public readonly List<string> Problems = new List<string>();

        /// <summary>
        /// True only if the whole recording played, and every logged event and state check matched.
        /// Without any events or checks there's nothing to confirm it, so it stays false.
        /// </summary>
        public bool Verified {
            get {
                return Finished && FirstDivergedFrame < 0 && MissingChunk < 0 && ForcedGates == 0 && MaxEventFrameOffset == 0
                    && FixedStepMismatches == 0 && EventsMatched == EventsExpected && ProbesMatched == ProbesExpected
                    && EventsExpected + ProbesExpected > 0;
            }
        }

        public string ToJson() {
            StringBuilder sb = new StringBuilder(512);
            sb.Append("{\"verified\":").Append(Verified ? "true" : "false")
                .Append(",\"finished\":").Append(Finished ? "true" : "false")
                .Append(",\"frames_played\":").Append(FramesPlayed)
                .Append(",\"frames_total\":").Append(FramesTotal)
                .Append(",\"held_frames\":").Append(HeldFrames)
                .Append(",\"events_matched\":").Append(EventsMatched)
                .Append(",\"events_expected\":").Append(EventsExpected)
                .Append(",\"max_event_frame_offset\":").Append(MaxEventFrameOffset)
                .Append(",\"probes_matched\":").Append(ProbesMatched)
                .Append(",\"probes_expected\":").Append(ProbesExpected)
                .Append(",\"fixed_step_mismatches\":").Append(FixedStepMismatches)
                .Append(",\"forced_gates\":").Append(ForcedGates)
                .Append(",\"missing_chunk\":").Append(MissingChunk)
                .Append(",\"first_diverged_frame\":").Append(FirstDivergedFrame)
                .Append(",\"problems\":[");
            for (int i = 0; i < Problems.Count; i++) {
                if (i > 0) sb.Append(',');
                OGDReplay.AppendJsonString(sb, Problems[i]);
            }
            return sb.Append("]}").ToString();
        }
    }

    /// <summary>
    /// Records what the outside world gives the game (input, time, random seeds, load timing, server replies)
    /// as OpenGameData events, and re-runs the same build from those events alone.
    /// </summary>
    static public partial class OGDReplay {

        private enum Mode {
            Off,
            Recording,
            Playing
        }

        private const int ProbeInterval = 60;
        private const int MaxProblems = 50;
        private const int MaxPendingBytes = 1024 * 1024;
        private const int MaxUnsentChars = 768 * 1024;

        static private Mode s_Mode;
        static private ReplayOptions s_Options;
        static private ReplayFrame s_Frame;
        static private bool s_InputFrame;
        static private bool s_OwnsClock;
        static private float s_FrameDelta;
        static private float s_FrameScale;
        static private bool s_Focused;

        // timeline position, so that game time reads the same in both runs
        static private long s_TimelineNs;
        static private double s_TimeOffset;
        static private int s_FrameCountOffset;
        static private int s_TimelineFrame;

        static private readonly List<KeyValuePair<string, Func<uint>>> s_Probes = new List<KeyValuePair<string, Func<uint>>>();
        static private readonly Dictionary<string, uint> s_NameHashes = new Dictionary<string, uint>();

        static public bool IsActive { get { return s_Mode != Mode.Off; } }
        /// <summary>
        /// Whether game clocks run on the replay timeline. Stays true once recording has started, even after it stops:
        /// switching clocks halfway would make timers in progress jump.
        /// </summary>
        static public bool OwnsClock { get { return s_OwnsClock; } }

        /// <summary>Why recording stopped early, or null.</summary>
        static public string StopReason { get; private set; }

        static public bool IsRecording { get { return s_Mode == Mode.Recording; } }
        static public bool IsPlaying { get { return s_Mode == Mode.Playing; } }

        /// <summary>
        /// True on frames a replay adds while it waits for slow work. Time stands still; code that counts frames should skip them.
        /// </summary>
        static public bool IsHolding { get { return s_Mode == Mode.Playing && s_Holding; } }

        /// <summary>
        /// Adds a state check, compared about once a second of play. Return a hash of discrete state:
        /// raw floats can differ in the last bit without anything being wrong.
        /// </summary>
        static public void AddProbe(string name, Func<uint> hash) {
            for (int i = s_Probes.Count - 1; i >= 0; i--) {
                if (s_Probes[i].Key == name) s_Probes.RemoveAt(i);
            }
            s_Probes.Add(new KeyValuePair<string, Func<uint>>(name, hash));
        }

        /// <summary>
        /// Wraps a check on asynchronous work that gameplay waits for, such as a clip finishing.
        /// Pass the live answer. In a replay it turns true on the same frame as in the recording.
        /// Call it every frame until it returns true. Unless it's cosmetic, it never returns true on the first call:
        /// a replay has to know a frame ahead that work is under way, to be able to wait for it.
        /// </summary>
        /// <param name="cosmetic">The replay can go ahead before the work is really done, as with a sound still playing.
        /// Otherwise it holds the timeline until it is.</param>
        static public bool Gate(string id, bool ready, bool cosmetic = false) {
            try {
                switch (s_Mode) {
                    case Mode.Recording:
                        return Record_Gate(NameHash(id), ready, cosmetic);
                    case Mode.Playing:
                        return Play_Gate(NameHash(id), ready, cosmetic);
                }
            } catch (Exception e) {
                Fail(e);
            }
            return ready;
        }

        /// <summary>
        /// Records data that arrived from outside the game, such as a server reply. Does nothing in a replay.
        /// </summary>
        static public void Signal(string channel, string payload) {
            if (s_Mode == Mode.Recording) {
                s_Frame.Records.Add(new ReplayRecord() { Type = ReplayRecordType.Signal, Id = NameHash(channel), Text = payload ?? string.Empty });
            }
        }

        /// <summary>
        /// In a replay, calls the handler once with the next recorded payload of the channel, on the frame it arrived.
        /// Use it in place of making a server request.
        /// </summary>
        static public void AwaitSignal(string channel, Action<string> handler) {
            if (s_Mode == Mode.Playing) Play_AwaitSignal(NameHash(channel), handler);
        }

        /// <summary>
        /// In a replay, calls the handler for every recorded payload of the channel that nothing is awaiting.
        /// </summary>
        static public void OnSignal(string channel, Action<string> handler) {
            s_Handlers[NameHash(channel)] = handler;
        }

        /// <summary>
        /// Masks typed text if the options ask for it. Length is kept, since games check it.
        /// </summary>
        static public string MaskText(string text) {
            return s_Options != null && !s_Options.MaskText || string.IsNullOrEmpty(text) ? text : new string('x', text.Length);
        }

        /// <summary>
        /// Whether the player's window had focus. Pass the live answer.
        /// </summary>
        static public bool IsFocused(bool focused) {
            return s_Mode == Mode.Playing ? s_Focused : focused;
        }

        static internal void ObserveEvent(string name, uint dataHash) {
            try {
                if (s_Mode == Mode.Recording) {
                    s_Frame.Records.Add(new ReplayRecord() { Type = ReplayRecordType.Event, Id = ReplayCodec.Hash(name), Value = dataHash });
                } else if (s_Mode == Mode.Playing) {
                    Play_ObserveEvent(name, dataHash);
                }
            } catch (Exception e) {
                Fail(e);
            }
        }

        #region Shared

        static private void Start(Mode mode, ReplayOptions options) {
            if (s_Mode != Mode.Off) throw new InvalidOperationException("OGDReplay is already active");
            s_Options = options ?? new ReplayOptions();
            s_Frame = new ReplayFrame() { Loading = true };
            s_InputFrame = false;
            s_TimelineNs = 0;
            s_TimelineFrame = 0;
            s_TimeOffset = 0;
            s_FrameCountOffset = 0;
            s_Focused = true;
            s_Mode = mode;
            s_OwnsClock = true;
            StopReason = null;
            InstallLoop();
        }

        static private void Stop() {
            s_Mode = Mode.Off;
            s_Frame = null;
            s_InputFrame = false;
            RemoveLoop();
        }

        // The one rule of recording: whatever goes wrong here, the player never notices.
        // From this point every hook passes straight through to Unity.
        static private void Fail(Exception e) {
            Abandon("error: " + e.GetType().Name + ": " + e.Message);
        }

        static private void Abandon(string reason) {
            bool wasPlaying = s_Mode == Mode.Playing;
            s_Mode = Mode.Off;
            StopReason = reason;
            try {
                if (wasPlaying) {
                    if (s_Holding) Time.timeScale = s_SavedTimeScale;
                    s_Holding = false;
                    Time.captureDeltaTime = 0;
                    s_Report.Problems.Add("stopped by " + reason);
                }
                s_PendingChunks.Clear();
                s_PendingBytes = 0;
                // a warning, since some games show a crash screen for errors
                Debug.LogWarning("[OGDReplay] Stopped, the game carries on. " + reason);
            } catch (Exception) {
            }
        }

        static private bool GameIsLoading() {
            if (s_Options.IsLoading != null && s_Options.IsLoading()) return true;
            string scene = SceneManager.GetActiveScene().name;
            return Array.IndexOf(s_Options.IgnoredScenes, scene) >= 0;
        }

        static private void Reseed(int seed) {
            UnityEngine.Random.InitState(seed);
            if (s_Options.OnSeed != null) s_Options.OnSeed(seed);
        }

        static private long NowNs() {
            return (long) Math.Round(UnityTime() * 1e9);
        }

        static private double UnityTime() {
#if UNITY_2020_2_OR_NEWER
            return Time.timeAsDouble;
#else
            return Time.time;
#endif
        }

        static private double UnityFixedTime() {
#if UNITY_2020_2_OR_NEWER
            return Time.fixedTimeAsDouble;
#else
            return Time.fixedTime;
#endif
        }

        static private uint NameHash(string name) {
            uint hash;
            if (!s_NameHashes.TryGetValue(name, out hash)) {
                hash = ReplayCodec.Hash(name);
                s_NameHashes.Add(name, hash);
            }
            return hash;
        }

        static private string BuildId() {
            // buildGUID is empty in the editor, where every run is its own build
            string id = Application.buildGUID;
            return string.IsNullOrEmpty(id) ? "editor-" + Application.unityVersion : id;
        }

        static internal void AppendJsonString(StringBuilder sb, string text) {
            sb.Append('"');
            for (int i = 0; i < text.Length; i++) {
                char c = text[i];
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < ' ') sb.Append("\\u").Append(((int) c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            sb.Append('"');
        }

        #endregion // Shared

        #region Player Loop

        // Script execution order can't guarantee being first and last, so these sit directly in Unity's loop:
        // after Unity has read its own input, and after every LateUpdate.

        private struct ReplayFrameBegin { }
        private struct ReplayFrameEnd { }

        static private void InstallLoop() {
            RemoveLoop();
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            for (int i = 0; i < loop.subSystemList.Length; i++) {
                if (loop.subSystemList[i].type == typeof(UnityEngine.PlayerLoop.EarlyUpdate)) {
                    Insert(ref loop.subSystemList[i], loop.subSystemList[i].subSystemList.Length, typeof(ReplayFrameBegin), OnFrameBegin);
                } else if (loop.subSystemList[i].type == typeof(UnityEngine.PlayerLoop.PostLateUpdate)) {
                    Insert(ref loop.subSystemList[i], 0, typeof(ReplayFrameEnd), OnFrameEnd);
                }
            }
            PlayerLoop.SetPlayerLoop(loop);
            Application.focusChanged += OnFocusChanged;
            Application.quitting += OnQuitting;
        }

        static private void Insert(ref PlayerLoopSystem parent, int index, Type type, PlayerLoopSystem.UpdateFunction update) {
            List<PlayerLoopSystem> systems = new List<PlayerLoopSystem>(parent.subSystemList);
            systems.Insert(index, new PlayerLoopSystem() { type = type, updateDelegate = update });
            parent.subSystemList = systems.ToArray();
        }

        static private void RemoveLoop() {
            Application.focusChanged -= OnFocusChanged;
            Application.quitting -= OnQuitting;
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            if (loop.subSystemList == null) return;
            bool changed = false;
            for (int i = 0; i < loop.subSystemList.Length; i++) {
                PlayerLoopSystem[] children = loop.subSystemList[i].subSystemList;
                if (children == null) continue;
                PlayerLoopSystem[] kept = Array.FindAll(children, (s) => s.type != typeof(ReplayFrameBegin) && s.type != typeof(ReplayFrameEnd));
                if (kept.Length != children.Length) {
                    loop.subSystemList[i].subSystemList = kept;
                    changed = true;
                }
            }
            if (changed) PlayerLoop.SetPlayerLoop(loop);
        }

        static private void OnFrameBegin() {
            // games pause by setting timeScale to 0, while menus carry on in unscaled time
            s_FrameScale = Time.timeScale;
            s_FrameDelta = s_FrameScale > 0 ? Time.deltaTime / s_FrameScale : Time.unscaledDeltaTime;
            if (s_Mode == Mode.Off) return;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            try {
                if (s_Mode == Mode.Recording) Record_FrameBegin();
                else if (s_Mode == Mode.Playing) Play_FrameBegin();
            } catch (Exception e) {
                Fail(e);
            }
            s_CostTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
        }

        static private void OnFrameEnd() {
            if (s_Mode == Mode.Off) return;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            try {
                if (s_Mode == Mode.Recording) Record_FrameEnd();
                else if (s_Mode == Mode.Playing) Play_FrameEnd();
            } catch (Exception e) {
                Fail(e);
            }
            s_CostTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
            if (s_Mode == Mode.Recording) CheckLimits();
        }

        static private long s_CostTicks;
        static private int s_CostFrames;

        static private void CheckLimits() {
            if (++s_CostFrames < 300) return;
            double ms = s_CostTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / s_CostFrames;
            s_CostFrames = 0;
            s_CostTicks = 0;
            OGDLog log = OGDLog.ActiveInstance;
            if (ms > s_Options.MaxFrameMs) Abandon("limit: " + ms.ToString("0.0", CultureInfo.InvariantCulture) + " ms a frame");
            else if (s_TimelineNs / 3.6e12 > s_Options.MaxHours) Abandon("limit: session length");
            else if (log != null && log.PendingChars > MaxUnsentChars) Abandon("limit: server can't be reached");
        }

        static private void OnFocusChanged(bool focus) {
            if (s_Mode != Mode.Recording) return;
            // losing focus is often the last thing that happens before a tab closes
            if (focus) return;
            try {
                Record_SendChunk();
            } catch (Exception e) {
                Fail(e);
            }
        }

        static private void OnQuitting() {
            if (s_Mode == Mode.Recording) {
                try {
                    EndRecording();
                } catch (Exception e) {
                    Fail(e);
                }
            } else if (s_Mode == Mode.Playing) EndPlayback();
        }

        static internal void OnLogDisposed(OGDLog log) {
            if (s_Mode != Mode.Recording || OGDLog.ActiveInstance != log) return;
            try {
                EndRecording();
                log.Flush();
            } catch (Exception e) {
                Fail(e);
            }
        }

        #endregion // Player Loop
    }
}
#endif // UNITY_2019_3_OR_NEWER
