using System;
using System.Text;
using OGD.Replay;

namespace OGD {
    public sealed partial class OGDLog {

        // Replay records are ordinary OGD events, but they're written without game_state or game_segment:
        // those describe the game for researchers, and repeating them on every chunk would multiply the upload.
        private bool m_WritingReplayEvent;

        /// <summary>
        /// The active logger, if one is initialized.
        /// </summary>
        static internal OGDLog ActiveInstance {
            get { return s_Instance != null && (s_Instance.m_StatusFlags & StatusFlags.Initialized) != 0 ? s_Instance : null; }
        }

        /// <summary>
        /// Whether an event is open, in which case nothing else can be written.
        /// </summary>
        internal bool IsWritingEvent {
            get { return (m_StatusFlags & StatusFlags.WritingEvent) != 0; }
        }

        /// <summary>
        /// Characters waiting to be uploaded. Grows while the server can't be reached.
        /// </summary>
        internal int PendingChars {
            get { return m_EventStream.Length; }
        }

        internal void LogReplay(string eventName, string eventJson) {
            // finish the game's event first, with its own state attached
            FinishEventData();
            bool firebaseSkipped = (m_Settings & SettingsFlags.SkipFirebaseUpload) != 0;
            m_Settings |= SettingsFlags.SkipFirebaseUpload;
            m_WritingReplayEvent = true;
            try {
                Log(eventName, eventJson);
                FinishEventData();
            } finally {
                m_WritingReplayEvent = false;
                if (!firebaseSkipped) {
                    m_Settings &= ~SettingsFlags.SkipFirebaseUpload;
                }
            }
        }

        private unsafe void Replay_ObserveEventData(ref FixedCharBuffer buffer) {
            if (m_WritingReplayEvent || !OGDReplay.IsActive) return;
            uint hash = ReplayCodec.HashSeed;
            char* ptr = buffer.Base;
            for (int i = 0, length = buffer.Length; i < length; i++) {
                hash = ReplayCodec.Hash(hash, ptr[i]);
            }
            OGDReplay.ObserveEvent(m_ReplayEventName, hash);
        }

        private void Replay_ObserveEventData(string json) {
            if (m_WritingReplayEvent || !OGDReplay.IsActive) return;
            OGDReplay.ObserveEvent(m_ReplayEventName, ReplayCodec.Hash(json));
        }

        private void Replay_ObserveEventData(StringBuilder json) {
            if (m_WritingReplayEvent || !OGDReplay.IsActive) return;
            OGDReplay.ObserveEvent(m_ReplayEventName, ReplayCodec.Hash(json));
        }

        private string m_ReplayEventName;
    }
}
