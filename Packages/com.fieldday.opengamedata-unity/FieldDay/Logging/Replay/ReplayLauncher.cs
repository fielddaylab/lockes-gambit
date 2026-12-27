#if UNITY_2019_3_OR_NEWER
using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace OGD.Replay {

    /// <summary>
    /// Starts recording or replaying from the command line or page address. Does nothing without one of these:
    ///   -ogdRecord                                  ?ogd_record=1
    ///   -ogdReplay export.jsonl                     ?ogd_replay=export.jsonl
    ///   -ogdReplaySession id  -ogdReplaySpeed 4     &amp;ogd_replay_session=id  &amp;ogd_replay_speed=4
    ///   -ogdReplayReport report.json
    /// </summary>
    public sealed class ReplayLauncher : MonoBehaviour {
        /// <summary>
        /// True while a recording is still downloading. Hold the game at its first screen until it's false.
        /// </summary>
        static public bool IsPreparing { get; private set; }

        static public void Launch(ReplayOptions options) {
            if (OGDReplay.IsActive || IsPreparing) return;

            string source = Argument("ogdReplay", "ogd_replay");
            if (!string.IsNullOrEmpty(source)) {
                float speed;
                if (float.TryParse(Argument("ogdReplaySpeed", "ogd_replay_speed"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out speed)) {
                    options.Speed = speed;
                }
                string session = Argument("ogdReplaySession", "ogd_replay_session");
                string reportPath = Argument("ogdReplayReport", null);
                if (!string.IsNullOrEmpty(reportPath)) {
                    options.OnFinished += (report) => File.WriteAllText(reportPath, report.ToJson());
                }

                if (Application.platform != RuntimePlatform.WebGLPlayer && File.Exists(source)) {
                    Play(File.ReadAllText(source), session, options);
                } else {
                    GameObject host = new GameObject("[OGDReplay Launcher]");
                    DontDestroyOnLoad(host);
                    IsPreparing = true;
                    ReplayLauncher launcher = host.AddComponent<ReplayLauncher>();
                    launcher.StartCoroutine(launcher.Download(source, session, options));
                }
                return;
            }

            string record = Argument("ogdRecord", "ogd_record");
            if (record != null && record != "0" && record != "false") {
                try {
                    OGDReplay.BeginRecording(options);
                } catch (Exception e) {
                    Debug.LogWarning("[OGDReplay] Can't record: " + e.Message);
                }
            }
        }

        static private void Play(string export, string session, ReplayOptions options) {
            try {
                OGDReplay.BeginPlayback(ReplayData.FromTelemetry(export, session), options);
            } catch (Exception e) {
                Debug.LogError("[OGDReplay] Can't replay: " + e.Message);
            }
        }

        private IEnumerator Download(string url, string session, ReplayOptions options) {
            using (UnityWebRequest request = UnityWebRequest.Get(url)) {
                yield return request.SendWebRequest();
                if (string.IsNullOrEmpty(request.error)) Play(request.downloadHandler.text, session, options);
                else Debug.LogError("[OGDReplay] Can't download the recording: " + request.error);
            }
            IsPreparing = false;
            Destroy(gameObject);
        }

        /// <summary>
        /// Returns the value, an empty string if it's given without one, or null if it isn't given.
        /// </summary>
        static private string Argument(string commandLine, string query) {
            if (Application.platform != RuntimePlatform.WebGLPlayer) {
                string[] args = Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length; i++) {
                    if (args[i] == "-" + commandLine) return i + 1 < args.Length && !args[i + 1].StartsWith("-") ? args[i + 1] : string.Empty;
                }
                return null;
            }
            if (query == null) return null;
            string url = Application.absoluteURL;
            int start = url.IndexOf('?');
            if (start < 0) return null;
            int end = url.IndexOf('#');
            string text = end > start ? url.Substring(start + 1, end - start - 1) : url.Substring(start + 1);
            foreach (string pair in text.Split('&')) {
                int eq = pair.IndexOf('=');
                if ((eq < 0 ? pair : pair.Substring(0, eq)) == query) return eq < 0 ? string.Empty : UnityWebRequest.UnEscapeURL(pair.Substring(eq + 1));
            }
            return null;
        }
    }
}
#endif // UNITY_2019_3_OR_NEWER
