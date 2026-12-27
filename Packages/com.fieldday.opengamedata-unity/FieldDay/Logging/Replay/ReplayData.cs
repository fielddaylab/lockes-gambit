using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OGD.Replay {

    /// <summary>
    /// A recorded session, rebuilt from its telemetry events.
    /// </summary>
    public sealed class ReplayData {
        public const string StartEvent = "replay_start";
        public const string DataEvent = "replay_data";
        public const string EndEvent = "replay_end";

        public string BuildId = string.Empty;
        public string AppVersion = string.Empty;
        public string SessionId = string.Empty;
        public int ScreenWidth;
        public int ScreenHeight;
        public bool MousePresent = true;
        public bool TouchSupported;
        public double FixedDeltaTime;

        /// <summary>Whether the recording was closed properly. False when the tab was closed or crashed.</summary>
        public bool HasEnd;

        /// <summary>First chunk that never arrived, or -1. Frames after it are dropped, since they can't be reproduced.</summary>
        public int FirstMissingChunk = -1;

        public int ChunkCount;
        public readonly List<ReplayFrame> Frames = new List<ReplayFrame>(4096);

        public double DurationSeconds {
            get {
                long total = 0;
                for (int i = 0; i < Frames.Count; i++) total += Frames[i].DeltaNs;
                return total / 1e9;
            }
        }

        /// <summary>
        /// Rebuilds a session from an OpenGameData export: one JSON object per line, or a JSON array.
        /// Other events are ignored. Rows can be in any order and can repeat.
        /// If the export holds several sessions, sessionId selects one.
        /// </summary>
        static public ReplayData FromTelemetry(string export, string sessionId = null) {
            ReplayData data = new ReplayData();
            SortedDictionary<int, byte[][]> chunks = new SortedDictionary<int, byte[][]>();
            bool hasStart = false;
            int endChunks = -1;

            foreach (string row in SplitObjects(export)) {
                if (row.IndexOf("replay_", StringComparison.Ordinal) < 0) continue;

                Dictionary<string, string> fields = ParseObject(row);
                string name;
                if (!fields.TryGetValue("event_name", out name)) continue;
                if (name != StartEvent && name != DataEvent && name != EndEvent) continue;

                string rowSession;
                if (!fields.TryGetValue("session_id", out rowSession)) rowSession = string.Empty;
                if (!string.IsNullOrEmpty(sessionId)) {
                    if (rowSession != sessionId) continue;
                } else if (data.SessionId.Length > 0 && rowSession.Length > 0 && rowSession != data.SessionId) {
                    throw new ReplayFormatException("Export has more than one replay session; choose one of " + data.SessionId + ", " + rowSession);
                }
                if (rowSession.Length > 0) data.SessionId = rowSession;

                string payloadText;
                if (!fields.TryGetValue("event_data", out payloadText)) continue;
                Dictionary<string, string> payload = ParseObject(payloadText);

                int version = (int) Number(payload, "v", 0);
                if (version != ReplayCodec.Version) {
                    throw new ReplayFormatException("Replay format " + version + " isn't supported; expected " + ReplayCodec.Version);
                }

                if (name == StartEvent) {
                    hasStart = true;
                    data.BuildId = Text(payload, "build");
                    data.AppVersion = Text(payload, "app_version");
                    data.ScreenWidth = (int) Number(payload, "width", 0);
                    data.ScreenHeight = (int) Number(payload, "height", 0);
                    data.MousePresent = Text(payload, "mouse") != "false";
                    data.TouchSupported = Text(payload, "touch") == "true";
                    data.FixedDeltaTime = Number(payload, "fixed_dt", 0);
                } else if (name == DataEvent) {
                    int index = (int) Number(payload, "n", -1);
                    int part = (int) Number(payload, "part", 0);
                    int parts = (int) Number(payload, "parts", 1);
                    if (index < 0 || parts < 1 || parts > 65536 || part < 0 || part >= parts) throw new ReplayFormatException("Malformed replay_data event");
                    byte[][] pieces;
                    if (!chunks.TryGetValue(index, out pieces)) chunks.Add(index, pieces = new byte[parts][]);
                    if (pieces.Length != parts) throw new ReplayFormatException("Replay chunk " + index + " appears twice with different contents");
                    pieces[part] = Convert.FromBase64String(Text(payload, "d"));
                } else {
                    data.HasEnd = true;
                    endChunks = (int) Number(payload, "chunks", -1);
                }
            }

            if (!hasStart) throw new ReplayFormatException("No replay_start event found. This session wasn't recorded for replay.");

            int expected = 0;
            foreach (KeyValuePair<int, byte[][]> chunk in chunks) {
                if (chunk.Key != expected || Array.IndexOf(chunk.Value, null) >= 0) {
                    data.FirstMissingChunk = expected;
                    break;
                }
                ReplayCodec.Decode(Join(chunk.Value), data.Frames);
                expected++;
            }
            data.ChunkCount = expected;
            if (data.FirstMissingChunk < 0 && endChunks > expected) data.FirstMissingChunk = expected;
            return data;
        }

        static private byte[] Join(byte[][] parts) {
            if (parts.Length == 1) return parts[0];
            int length = 0;
            for (int i = 0; i < parts.Length; i++) length += parts[i].Length;
            byte[] all = new byte[length];
            length = 0;
            for (int i = 0; i < parts.Length; i++) {
                Buffer.BlockCopy(parts[i], 0, all, length, parts[i].Length);
                length += parts[i].Length;
            }
            return all;
        }

        #region JSON

        // JsonUtility can't read unknown shapes, and event_data arrives either as an object or as an escaped string

        static private string Text(Dictionary<string, string> o, string key) {
            string v;
            return o.TryGetValue(key, out v) ? v : string.Empty;
        }

        static private double Number(Dictionary<string, string> o, string key, double fallback) {
            string v;
            double d;
            return o.TryGetValue(key, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : fallback;
        }

        static private IEnumerable<string> SplitObjects(string text) {
            int depth = 0, start = -1;
            bool inString = false;
            for (int i = 0; i < text.Length; i++) {
                char c = text[i];
                if (inString) {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                } else if (c == '"') {
                    inString = true;
                } else if (c == '{') {
                    if (depth++ == 0) start = i;
                } else if (c == '}') {
                    if (depth > 0 && --depth == 0) yield return text.Substring(start, i - start + 1);
                }
            }
        }

        /// <summary>
        /// Reads one JSON object. Strings are unescaped, nested values are kept as raw JSON.
        /// </summary>
        static internal Dictionary<string, string> ParseObject(string json) {
            Dictionary<string, string> result = new Dictionary<string, string>();
            int i = json.IndexOf('{') + 1;
            if (i <= 0) return result;
            while (true) {
                SkipSpace(json, ref i);
                if (i >= json.Length || json[i] == '}') return result;
                if (json[i] == ',') { i++; continue; }
                if (json[i] != '"') throw new ReplayFormatException("Malformed JSON in telemetry row");
                string key = ReadString(json, ref i);
                SkipSpace(json, ref i);
                if (i >= json.Length || json[i] != ':') throw new ReplayFormatException("Malformed JSON in telemetry row");
                i++;
                SkipSpace(json, ref i);
                result[key] = i < json.Length && json[i] == '"' ? ReadString(json, ref i) : ReadRaw(json, ref i);
            }
        }

        static private void SkipSpace(string s, ref int i) {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        static private string ReadRaw(string s, ref int i) {
            int start = i, depth = 0;
            bool inString = false;
            for (; i < s.Length; i++) {
                char c = s[i];
                if (inString) {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                } else if (c == '"') {
                    inString = true;
                } else if (c == '{' || c == '[') {
                    depth++;
                } else if (c == '}' || c == ']') {
                    if (depth == 0) break;
                    depth--;
                } else if (c == ',' && depth == 0) {
                    break;
                }
            }
            return s.Substring(start, i - start).Trim();
        }

        static private string ReadString(string s, ref int i) {
            i++;
            int start = i;
            int plain = s.IndexOfAny(QuoteOrEscape, i);
            if (plain >= 0 && s[plain] == '"') {
                i = plain + 1;
                return s.Substring(start, plain - start);
            }
            StringBuilder sb = new StringBuilder();
            while (i < s.Length) {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\' || i >= s.Length) { sb.Append(c); continue; }
                c = s[i++];
                switch (c) {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new ReplayFormatException("Malformed JSON in telemetry row");
                        sb.Append((char) ushort.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: sb.Append(c); break;
                }
            }
            throw new ReplayFormatException("Malformed JSON in telemetry row");
        }

        static private readonly char[] QuoteOrEscape = new char[] { '"', '\\' };

        #endregion // JSON
    }
}
