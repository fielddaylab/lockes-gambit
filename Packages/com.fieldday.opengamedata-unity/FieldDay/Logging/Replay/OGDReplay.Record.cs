#if UNITY_2019_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OGD.Replay {
    static public partial class OGDReplay {

        static private readonly ReplayCodec.Encoder s_Encoder = new ReplayCodec.Encoder();
        static private readonly Queue<byte[]> s_PendingChunks = new Queue<byte[]>();
        static private int s_PendingBytes;
        static private int s_ChunkIndex;
        static private bool s_HeaderSent;
        static private long s_ChunkNs;
        static private long s_LastTimeNs;
        static private double s_LastFixedTime;
        static private int s_LastWidth, s_LastHeight;
        static private bool s_NextIsResume;
        static private ReplayRecord s_ResumeRecord;

        // only keys the game actually asks about are recorded
        static private readonly List<KeyCode> s_WatchedKeys = new List<KeyCode>();
        static private readonly HashSet<int> s_WatchedKeySet = new HashSet<int>();
        static private readonly HashSet<uint> s_AskedGates = new HashSet<uint>();

        /// <summary>
        /// Starts recording. Can be called before the logger exists: chunks wait until it does.
        /// </summary>
        static public void BeginRecording(ReplayOptions options) {
            Start(Mode.Recording, options);
            s_Encoder.Take();
            s_PendingChunks.Clear();
            s_PendingBytes = 0;
            s_ChunkIndex = 0;
            s_HeaderSent = false;
            s_ChunkNs = 0;
            s_NextIsResume = false;
            s_WatchedKeys.Clear();
            s_WatchedKeySet.Clear();
            s_AskedGates.Clear();
            s_LastWidth = Screen.width;
            s_LastHeight = Screen.height;
            s_LastTimeNs = NowNs();
            s_LastFixedTime = UnityFixedTime();
        }

        /// <summary>
        /// Stops recording and sends what's left.
        /// </summary>
        static public void EndRecording() {
            if (s_Mode != Mode.Recording) return;
            Record_SendChunk();
            OGDLog log = OGDLog.ActiveInstance;
            if (log != null && s_HeaderSent) {
                log.LogReplay(ReplayData.EndEvent, "{\"v\":" + ReplayCodec.Version + ",\"chunks\":" + s_ChunkIndex + "}");
            }
            Stop();
        }

        static private bool Record_Gate(uint id, bool ready, bool cosmetic) {
            if (s_Frame.Loading) return ready;
            if (!cosmetic && s_AskedGates.Add(id)) return false;
            if (ready) {
                s_AskedGates.Remove(id);
                s_Frame.Records.Add(new ReplayRecord() { Type = ReplayRecordType.Gate, Id = id });
            }
            return ready;
        }

        static private void Record_FrameBegin() {
            s_InputFrame = true;
            ReplayFrame f = s_Frame;
            f.DeltaNs = s_FrameScale > 0 ? (long) Math.Round((NowNs() - s_LastTimeNs) / (double) s_FrameScale) : (long) Math.Round(s_FrameDelta * 1e9);
            // hand the game the rounded step that a replay will hand it
            s_FrameDelta = f.DeltaNs / 1e9f;

            Vector3 pointer = Input.mousePosition;
            f.PointerX = pointer.x;
            f.PointerY = pointer.y;
            for (int i = 0; i < 3; i++) {
                byte bit = (byte) (1 << i);
                if (Input.GetMouseButton(i)) f.ButtonsHeld |= bit;
                if (Input.GetMouseButtonDown(i)) f.ButtonsDown |= bit;
                if (Input.GetMouseButtonUp(i)) f.ButtonsUp |= bit;
            }

            Vector2 scroll = Input.mouseScrollDelta;
            f.ScrollX = scroll.x;
            f.ScrollY = scroll.y;

            for (int i = 0; i < s_WatchedKeys.Count; i++) {
                Record_Key(s_WatchedKeys[i]);
            }

            for (int i = 0, count = Input.touchCount; i < count; i++) {
                Touch t = Input.GetTouch(i);
                f.Touches.Add(new ReplayTouch() { FingerId = t.fingerId, Phase = (byte) t.phase, X = t.position.x, Y = t.position.y });
            }

            if (Application.isFocused != s_Focused) {
                s_Focused = !s_Focused;
                f.Records.Add(new ReplayRecord() { Type = ReplayRecordType.Focus, Value = s_Focused ? 1u : 0u });
            }

            if (Screen.width != s_LastWidth || Screen.height != s_LastHeight) {
                s_LastWidth = Screen.width;
                s_LastHeight = Screen.height;
                f.Records.Add(new ReplayRecord() { Type = ReplayRecordType.Screen, Id = (uint) s_LastWidth, Value = (uint) s_LastHeight });
            }
        }

        static private void Record_Key(KeyCode key) {
            ReplayKeyState state = 0;
            if (Input.GetKey(key)) state |= ReplayKeyState.Held;
            if (Input.GetKeyDown(key)) state |= ReplayKeyState.Down;
            if (Input.GetKeyUp(key)) state |= ReplayKeyState.Up;
            if (state != 0) s_Frame.Keys.Add(new ReplayKey() { Code = (int) key, State = state });
        }

        static internal void WatchKey(KeyCode key) {
            if (s_Mode != Mode.Recording) return;
            try {
                if (!s_WatchedKeySet.Add((int) key)) return;
                s_WatchedKeys.Add(key);
                // the game is asking for the first time partway through this frame, so this frame needs it too
                if (s_InputFrame) Record_Key(key);
            } catch (Exception e) {
                Fail(e);
            }
        }

        static private void Record_FrameEnd() {
            ReplayFrame f = s_Frame;
            long now = NowNs();
            double fixedTime = UnityFixedTime();

            if (s_InputFrame) {
                f.FixedSteps = (int) Math.Round((fixedTime - s_LastFixedTime) / Time.fixedDeltaTime);
                if (!f.Loading) {
                    s_TimelineNs += now - s_LastTimeNs;
                    if (++s_TimelineFrame % ProbeInterval == 0) {
                        Record_Probes();
                    }
                }
                if (s_NextIsResume) {
                    s_NextIsResume = false;
                    f.Records.Insert(0, s_ResumeRecord);
                }
                s_Encoder.Write(f);
                s_ChunkNs += f.DeltaNs;
            }

            s_LastTimeNs = now;
            s_LastFixedTime = fixedTime;

            bool wasLoading = f.Loading;
            // records made before the first full frame have to be kept
            if (s_InputFrame) {
                f.Clear();
                s_InputFrame = false;
            }
            f.Loading = GameIsLoading();

            // Deciding here, after every LateUpdate, means the next frame is the first one the game itself sees as loaded.
            if (wasLoading && !f.Loading) {
                int seed = Guid.NewGuid().GetHashCode();
                Reseed(seed);
                s_TimeOffset = s_TimelineNs / 1e9 - UnityTime();
                s_FrameCountOffset = s_TimelineFrame - Time.frameCount;
                s_ResumeRecord = new ReplayRecord() {
                    Type = ReplayRecordType.Resume,
                    Value = unchecked((uint) seed),
                    Time = s_TimelineNs,
                    Phase = (long) Math.Round((UnityTime() - fixedTime) * 1e9),
                    Text = SceneManager.GetActiveScene().name
                };
                s_NextIsResume = true;
                s_AskedGates.Clear();
            }

            if (s_Encoder.Length >= s_Options.ChunkBytes || s_ChunkNs >= s_Options.ChunkSeconds * 1e9) {
                Record_SendChunk();
            }
            Record_SendPending();
        }

        static private void Record_Probes() {
            for (int i = 0; i < s_Probes.Count; i++) {
                s_Frame.Records.Add(new ReplayRecord() { Type = ReplayRecordType.Probe, Id = NameHash(s_Probes[i].Key), Value = s_Probes[i].Value() });
            }
        }

        static private void Record_SendChunk() {
            if (s_Encoder.Length > 0) {
                byte[] chunk = s_Encoder.Take();
                s_PendingChunks.Enqueue(chunk);
                s_PendingBytes += chunk.Length;
                s_ChunkNs = 0;
            }
            Record_SendPending();
            if (s_Mode == Mode.Recording && s_PendingBytes > MaxPendingBytes) {
                Abandon("limit: no logger to send to");
            }
        }

        static private void Record_SendPending() {
            if (s_PendingChunks.Count == 0 || s_Mode != Mode.Recording) return;
            OGDLog log = OGDLog.ActiveInstance;
            if (log == null || log.IsWritingEvent) return;

            if (!s_HeaderSent) {
                s_HeaderSent = true;
                log.LogReplay(ReplayData.StartEvent, Record_Header());
            }
            StringBuilder sb = new StringBuilder(s_Options.ChunkBytes * 3 / 2);
            while (s_PendingChunks.Count > 0) {
                byte[] chunk = s_PendingChunks.Dequeue();
                // a frame holding a large server reply can be bigger than one event is allowed to be
                int partSize = Math.Max(256, s_Options.ChunkBytes + 256);
                int parts = (chunk.Length + partSize - 1) / partSize;
                for (int part = 0; part < parts; part++) {
                    int offset = part * partSize;
                    sb.Length = 0;
                    sb.Append("{\"v\":").Append(ReplayCodec.Version).Append(",\"n\":").Append(s_ChunkIndex);
                    if (parts > 1) sb.Append(",\"part\":").Append(part).Append(",\"parts\":").Append(parts);
                    sb.Append(",\"d\":\"").Append(Convert.ToBase64String(chunk, offset, Math.Min(partSize, chunk.Length - offset))).Append("\"}");
                    log.LogReplay(ReplayData.DataEvent, sb.ToString());
                }
                s_ChunkIndex++;
            }
            s_PendingBytes = 0;
        }

        static private string Record_Header() {
            StringBuilder sb = new StringBuilder(256);
            sb.Append("{\"v\":").Append(ReplayCodec.Version).Append(",\"build\":");
            AppendJsonString(sb, BuildId());
            sb.Append(",\"app_version\":");
            AppendJsonString(sb, Application.version);
            sb.Append(",\"unity\":");
            AppendJsonString(sb, Application.unityVersion);
            sb.Append(",\"platform\":");
            AppendJsonString(sb, Application.platform.ToString());
            return sb.Append(",\"width\":").Append(Screen.width)
                .Append(",\"height\":").Append(Screen.height)
                .Append(",\"mouse\":").Append(Input.mousePresent ? "true" : "false")
                .Append(",\"touch\":").Append(Input.touchSupported ? "true" : "false")
                .Append(",\"fixed_dt\":").Append(Time.fixedDeltaTime.ToString("R", CultureInfo.InvariantCulture))
                .Append('}').ToString();
        }
    }
}
#endif // UNITY_2019_3_OR_NEWER
