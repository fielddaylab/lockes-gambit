#if UNITY_2019_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OGD.Replay {
    static public partial class OGDReplay {

        private struct ExpectedEvent {
            public uint Name;
            public uint Data;
            public int Frame;
            public bool Loading;
        }

        private struct GateState {
            public bool Ready;
            public int AskedFrame;
        }

        // how long to wait on a gate the game has stopped asking about, so there's no way to know it's done
        private const int MaxBlindHoldFrames = 120;

        static private ReplayData s_Data;
        static private int s_LastResume;
        static private ReplayReport s_Report;
        static private int s_Cursor;
        static private bool s_Consuming;
        static private bool s_PlayLoading;
        static private bool s_Holding;
        static private int s_HoldCount;
        static private bool s_ReportedExtraLoad;
        static private float s_SavedTimeScale;
        static private double s_AnchorTime;
        static private long s_AnchorNs;
        static private double s_WallStart;
        static private double s_WallTimeline;
        static private bool s_SavedRunInBackground;
        static private int s_SavedVSync, s_SavedFrameRate;
        static private double s_PlayLastFixedTime;

        static private readonly ReplayFrame s_IdleFrame = new ReplayFrame();
        static private readonly List<ExpectedEvent> s_Expected = new List<ExpectedEvent>();
        static private int s_ExpectedCursor;
        static private readonly Dictionary<uint, Action<string>> s_Handlers = new Dictionary<uint, Action<string>>();
        static private readonly Dictionary<uint, Queue<Action<string>>> s_Awaiting = new Dictionary<uint, Queue<Action<string>>>();
        static private readonly Dictionary<uint, Queue<string>> s_Arrived = new Dictionary<uint, Queue<string>>();
        static private readonly Dictionary<uint, GateState> s_Gates = new Dictionary<uint, GateState>();
        static private readonly List<uint> s_OpenGates = new List<uint>();

        /// <summary>Report of the current or most recent replay.</summary>
        static public ReplayReport Report { get { return s_Report; } }

        /// <summary>Position in the recording, from 0 to 1.</summary>
        static public float Progress {
            get { return s_Data == null || s_Data.Frames.Count == 0 ? 0 : (float) s_Cursor / s_Data.Frames.Count; }
        }

        static public float Speed {
            get { return s_Options != null ? s_Options.Speed : 1; }
            set {
                if (s_Options == null) return;
                s_Options.Speed = Math.Max(0, value);
                s_WallStart = Time.realtimeSinceStartup;
                s_WallTimeline = 0;
            }
        }

        /// <summary>
        /// Starts replaying. Call it while the game is still at one of the ignored scenes, so both runs begin in the same place.
        /// </summary>
        static public void BeginPlayback(ReplayData data, ReplayOptions options) {
            if (data == null) throw new ArgumentNullException("data");
            options = options ?? new ReplayOptions();
            if (data.Frames.Count == 0) throw new ReplayFormatException("The recording has no frames");
            if (data.BuildId != BuildId() && !options.AllowOtherBuild) {
                throw new ReplayFormatException("Recorded on build " + data.BuildId + " but this is " + BuildId() + ". Replay it on the build that made it.");
            }

            Start(Mode.Playing, options);
            s_Data = data;
            s_Report = new ReplayReport() { FramesTotal = data.Frames.Count, MissingChunk = data.FirstMissingChunk };
            s_Cursor = 0;
            s_Consuming = false;
            s_PlayLoading = true;
            s_Holding = false;
            s_HoldCount = 0;
            s_ReportedExtraLoad = false;
            s_ExpectedCursor = 0;
            s_Expected.Clear();
            s_LastResume = -1;
            s_Awaiting.Clear();
            s_Arrived.Clear();
            s_Gates.Clear();
            s_OpenGates.Clear();
            s_IdleFrame.Clear();
            s_IdleFrame.Loading = true;
            s_IdleFrame.PointerX = data.Frames[0].PointerX;
            s_IdleFrame.PointerY = data.Frames[0].PointerY;
            s_Frame = s_IdleFrame;
            s_PlayLastFixedTime = UnityFixedTime();

            for (int i = 0; i < data.Frames.Count; i++) {
                List<ReplayRecord> records = data.Frames[i].Records;
                for (int r = 0; r < records.Count; r++) {
                    if (records[r].Type == ReplayRecordType.Event) {
                        s_Expected.Add(new ExpectedEvent() { Name = records[r].Id, Data = records[r].Value, Frame = i, Loading = data.Frames[i].Loading });
                    } else if (records[r].Type == ReplayRecordType.Probe) {
                        s_Report.ProbesExpected++;
                    } else if (records[r].Type == ReplayRecordType.Resume) {
                        s_LastResume = i;
                    }
                }
            }
            s_Report.EventsExpected = s_Expected.Count;

            if (data.ScreenWidth > 0 && (Screen.width != data.ScreenWidth || Screen.height != data.ScreenHeight)) {
#if !UNITY_WEBGL && !UNITY_EDITOR
                Screen.SetResolution(data.ScreenWidth, data.ScreenHeight, false);
#endif
            }

            s_SavedVSync = QualitySettings.vSyncCount;
            s_SavedFrameRate = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            s_SavedRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            Speed = options.Speed;
        }

        /// <summary>
        /// Stops the replay, handing control back to the live player.
        /// </summary>
        static public void EndPlayback() {
            if (s_Mode != Mode.Playing) return;
            if (s_Holding) {
                Time.timeScale = s_SavedTimeScale;
                s_Holding = false;
            }
            Time.captureDeltaTime = 0;
            QualitySettings.vSyncCount = s_SavedVSync;
            Application.targetFrameRate = s_SavedFrameRate;
            Application.runInBackground = s_SavedRunInBackground;
            if (s_Report.Finished && s_ExpectedCursor < s_Expected.Count) {
                Problem((s_Expected.Count - s_ExpectedCursor) + " logged events never happened in the replay", true);
            }
            ReplayReport report = s_Report;
            Action<ReplayReport> finished = s_Options.OnFinished;
            Stop();
            Debug.Log("[OGDReplay] REPORT " + report.ToJson());
            if (finished != null) finished(report);
        }

        static private void Play_FrameBegin() {
            s_InputFrame = true;
            if (s_Consuming) {
                s_FrameDelta = s_Frame.Loading ? Time.captureDeltaTime : s_Frame.DeltaNs / 1e9f;
                Play_Deliver(s_Frame);
            } else if (s_Holding) {
                s_FrameDelta = 0;
            }
        }

        static private void Play_Deliver(ReplayFrame frame) {
            for (int i = 0; i < frame.Records.Count; i++) {
                ReplayRecord r = frame.Records[i];
                if (r.Type == ReplayRecordType.Signal) {
                    Queue<Action<string>> awaiting;
                    Action<string> handler;
                    if (s_Awaiting.TryGetValue(r.Id, out awaiting) && awaiting.Count > 0) {
                        awaiting.Dequeue()(r.Text);
                    } else if (s_Handlers.TryGetValue(r.Id, out handler)) {
                        handler(r.Text);
                    } else {
                        Queue<string> arrived;
                        if (!s_Arrived.TryGetValue(r.Id, out arrived)) s_Arrived.Add(r.Id, arrived = new Queue<string>());
                        arrived.Enqueue(r.Text);
                    }
                } else if (r.Type == ReplayRecordType.Gate) {
                    s_OpenGates.Add(r.Id);
                } else if (r.Type == ReplayRecordType.Focus) {
                    s_Focused = r.Value != 0;
                } else if (r.Type == ReplayRecordType.Screen) {
#if !UNITY_WEBGL && !UNITY_EDITOR
                    Screen.SetResolution((int) r.Id, (int) r.Value, false);
#endif
                }
            }
        }

        static private void Play_AwaitSignal(uint channel, Action<string> handler) {
            Queue<string> arrived;
            if (s_Arrived.TryGetValue(channel, out arrived) && arrived.Count > 0) {
                handler(arrived.Dequeue());
                return;
            }
            Queue<Action<string>> awaiting;
            if (!s_Awaiting.TryGetValue(channel, out awaiting)) s_Awaiting.Add(channel, awaiting = new Queue<Action<string>>());
            awaiting.Enqueue(handler);
        }

        static private bool Play_Gate(uint id, bool ready, bool cosmetic) {
            if (s_PlayLoading) return ready;
            if (s_Consuming) {
                int open = s_OpenGates.IndexOf(id);
                if (open >= 0) {
                    s_OpenGates.RemoveAt(open);
                    s_Gates.Remove(id);
                    if (!ready && !cosmetic) {
                        s_Report.ForcedGates++;
                        Problem("A gate opened before its work was done", true);
                    }
                    return true;
                }
            }
            if (!cosmetic) s_Gates[id] = new GateState() { Ready = ready, AskedFrame = Time.frameCount };
            return false;
        }

        static private void Play_ObserveEvent(string name, uint dataHash) {
            uint nameHash = ReplayCodec.Hash(name);
            // look a little ahead, so one missing event doesn't put every later one out of step
            for (int i = s_ExpectedCursor; i < s_Expected.Count && i < s_ExpectedCursor + 8; i++) {
                ExpectedEvent e = s_Expected[i];
                if (e.Name != nameHash) continue;
                if (i > s_ExpectedCursor) Problem((i - s_ExpectedCursor) + " logged events were skipped before '" + name + "'", true);
                s_ExpectedCursor = i + 1;
                if (!e.Loading && !s_PlayLoading) {
                    int offset = Math.Abs(e.Frame - s_Cursor);
                    if (offset > 0) Problem("Event '" + name + "' was " + offset + " frames off", true);
                    s_Report.MaxEventFrameOffset = Math.Max(s_Report.MaxEventFrameOffset, offset);
                }
                if (e.Data == dataHash) s_Report.EventsMatched++;
                else Problem("Event '" + name + "' has different event_data", true);
                return;
            }
            // a recording can stop partway through a load that the replay then finishes
            if (s_PlayLoading && s_Cursor > s_LastResume) return;
            Problem("Event '" + name + "' isn't in the recording", true);
        }

        static private void Problem(string text, bool diverged) {
            if (diverged && s_Report.FirstDivergedFrame < 0) s_Report.FirstDivergedFrame = s_Cursor;
            if (s_Report.Problems.Count < MaxProblems) {
                s_Report.Problems.Add("frame " + s_Cursor + ": " + text);
                Debug.LogWarning("[OGDReplay] frame " + s_Cursor + ": " + text);
            }
        }

        static private void Play_FrameEnd() {
            double fixedTime = UnityFixedTime();
            if (s_InputFrame && s_Consuming) {
                if (!s_Frame.Loading) {
                    int steps = (int) Math.Round((fixedTime - s_PlayLastFixedTime) / Time.fixedDeltaTime);
                    if (steps != s_Frame.FixedSteps) {
                        if (s_Report.FixedStepMismatches++ == 0) {
                            Problem("Ran " + steps + " fixed steps instead of " + s_Frame.FixedSteps, false);
                        }
                    }
                    s_TimelineNs += Play_Scaled(s_Frame.DeltaNs, s_FrameScale);
                    if (++s_TimelineFrame % ProbeInterval == 0) Play_Probes();
                    if (s_OpenGates.Count > 0) {
                        Problem("The game never reached a gate that opened here", true);
                        s_OpenGates.Clear();
                    }
                }
                s_Cursor++;
                s_Report.FramesPlayed++;
            }
            if (s_Holding) s_FrameCountOffset--;
            s_PlayLastFixedTime = fixedTime;
            s_InputFrame = false;
            Play_ChooseNext();
        }

        static private void Play_Probes() {
            for (int i = 0; i < s_Frame.Records.Count; i++) {
                ReplayRecord r = s_Frame.Records[i];
                if (r.Type != ReplayRecordType.Probe) continue;
                for (int p = 0; p < s_Probes.Count; p++) {
                    if (NameHash(s_Probes[p].Key) != r.Id) continue;
                    if (s_Probes[p].Value() == r.Value) s_Report.ProbesMatched++;
                    else Problem("State check '" + s_Probes[p].Key + "' differs", true);
                    break;
                }
            }
        }

        // Everything about the next frame has to be settled now, because Unity fixes its time step before any script runs.
        static private void Play_ChooseNext() {
            if (s_Cursor >= s_Data.Frames.Count) {
                s_Report.Finished = true;
                EndPlayback();
                return;
            }

            ReplayFrame next = s_Data.Frames[s_Cursor];
            bool gameLoading = GameIsLoading();

            if (!s_PlayLoading && next.Loading) {
                if (gameLoading) {
                    s_PlayLoading = true;
                    s_HoldCount = 0;
                } else if (++s_HoldCount <= MaxBlindHoldFrames) {
                    Play_Hold();
                    return;
                } else {
                    // Either the load never started, or it was over within a frame. The scene check and the events
                    // that follow tell which, so this alone isn't counted as diverging.
                    Problem("The recording starts loading here, but the replay doesn't", false);
                    s_PlayLoading = true;
                    s_HoldCount = 0;
                }
            }

            if (s_PlayLoading) {
                if (gameLoading) {
                    s_HoldCount = 0;
                    if (next.Loading) Play_Consume(next);
                    else Play_Idle();
                    Play_SetDelta(Play_LoadingDelta());
                    return;
                }

                int resume = s_Cursor;
                ReplayRecord record = default(ReplayRecord);
                while (resume < s_Data.Frames.Count && !s_Data.Frames[resume].TryGetRecord(ReplayRecordType.Resume, out record)) resume++;
                if (resume >= s_Data.Frames.Count) {
                    // the player left during this load
                    s_Cursor = s_Data.Frames.Count;
                    s_Report.Finished = true;
                    EndPlayback();
                    return;
                }

                string scene = SceneManager.GetActiveScene().name;
                if (scene != record.Text) {
                    if (++s_HoldCount <= s_Options.MaxHoldFrames) {
                        Play_Idle();
                        Play_SetDelta(Play_LoadingDelta());
                        return;
                    }
                    Problem("Expected scene '" + record.Text + "' but the replay is in '" + scene + "'", true);
                }

                for (; s_Cursor < resume; s_Cursor++) {
                    s_Report.FramesPlayed++;
                    Play_Deliver(s_Data.Frames[s_Cursor]);
                }
                s_OpenGates.Clear();
                s_Gates.Clear();
                s_PlayLoading = false;
                s_HoldCount = 0;
                Reseed(unchecked((int) record.Value));
                s_TimelineNs = record.Time;
                s_AnchorNs = record.Time;
                s_AnchorTime = UnityTime();
                s_TimeOffset = s_TimelineNs / 1e9 - UnityTime();
                s_FrameCountOffset = s_TimelineFrame - Time.frameCount;
                next = s_Data.Frames[s_Cursor];
            } else if (gameLoading) {
                if (!s_ReportedExtraLoad) {
                    s_ReportedExtraLoad = true;
                    Problem("The replay is loading where the recording wasn't", true);
                }
                Play_Idle();
                Play_SetDelta(Play_LoadingDelta());
                return;
            }

            for (int i = 0; i < next.Records.Count; i++) {
                GateState gate;
                if (next.Records[i].Type == ReplayRecordType.Gate && s_Gates.TryGetValue(next.Records[i].Id, out gate) && !gate.Ready
                    && ++s_HoldCount <= (gate.AskedFrame == Time.frameCount ? s_Options.MaxHoldFrames : MaxBlindHoldFrames)) {
                    Play_Hold();
                    return;
                }
            }

            s_HoldCount = 0;
            Play_Consume(next);
            // aim at the recorded clock instead of adding up rounded steps, so error can't build up
            float scale = s_Holding ? s_SavedTimeScale : Time.timeScale;
            Play_SetDelta(scale > 0
                ? (s_AnchorTime + (s_TimelineNs - s_AnchorNs + Play_Scaled(next.DeltaNs, scale)) / 1e9 - UnityTime()) / scale
                : next.DeltaNs / 1e9);
        }

        static private long Play_Scaled(long ns, float scale) {
            return scale == 1 ? ns : (long) Math.Round(ns * (double) scale);
        }

        static private void Play_Consume(ReplayFrame frame) {
            s_Frame = frame;
            s_Consuming = true;
        }

        static private void Play_Idle() {
            if (s_Frame != s_IdleFrame) {
                float x = s_Frame.PointerX, y = s_Frame.PointerY;
                byte held = s_Frame.ButtonsHeld;
                s_IdleFrame.Clear();
                s_IdleFrame.PointerX = x;
                s_IdleFrame.PointerY = y;
                s_IdleFrame.ButtonsHeld = held;
                for (int i = 0; i < s_Frame.Keys.Count; i++) {
                    if ((s_Frame.Keys[i].State & ReplayKeyState.Held) != 0) {
                        s_IdleFrame.Keys.Add(new ReplayKey() { Code = s_Frame.Keys[i].Code, State = ReplayKeyState.Held });
                    }
                }
                s_Frame = s_IdleFrame;
            }
            s_Consuming = false;
        }

        static private void Play_Hold() {
            Play_Idle();
            s_Report.HeldFrames++;
            if (!s_Holding) {
                s_Holding = true;
                s_SavedTimeScale = Time.timeScale;
                Time.timeScale = 0;
            }
            Time.captureDeltaTime = 1f / 60;
        }

        // Fixed steps run whenever time crosses a multiple of the fixed step, so the replay has to come out of loading
        // at the same point between two steps as the recording did. Whole steps from there on keep it that way.
        static private double Play_LoadingDelta() {
            double step = Time.fixedDeltaTime;
            for (int i = s_Cursor; i < s_Data.Frames.Count; i++) {
                ReplayRecord record;
                if (!s_Data.Frames[i].TryGetRecord(ReplayRecordType.Resume, out record)) continue;
                double delta = (record.Phase / 1e9 - (UnityTime() - UnityFixedTime())) % step;
                if (delta < 1e-7) delta += step;
                return delta;
            }
            return step;
        }

        // delta is unscaled: Unity applies timeScale to captureDeltaTime itself
        static private void Play_SetDelta(double delta) {
            if (s_Holding) {
                s_Holding = false;
                Time.timeScale = s_SavedTimeScale;
            }
            Time.captureDeltaTime = Mathf.Max(1e-7f, (float) delta);

#if !UNITY_WEBGL || UNITY_EDITOR
            // a browser already paces frames; everywhere else, keep to real time
            if (s_Options.Speed > 0) {
                s_WallTimeline += delta / s_Options.Speed;
                double ahead = s_WallTimeline - (Time.realtimeSinceStartup - s_WallStart);
                if (ahead > 0.001) System.Threading.Thread.Sleep((int) Math.Min(500, ahead * 1000));
                else if (ahead < -0.25) Speed = s_Options.Speed;
            }
#endif
        }
    }
}
#endif // UNITY_2019_3_OR_NEWER
