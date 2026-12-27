using System;
using System.Collections.Generic;
using System.Text;

namespace OGD.Replay {

    /// <summary>
    /// Kinds of record that can be attached to a frame.
    /// </summary>
    public enum ReplayRecordType : byte {
        /// <summary>Asynchronous work finished on this frame. Id = gate.</summary>
        Gate = 1,
        /// <summary>Outside data arrived on this frame. Id = channel, Text = payload.</summary>
        Signal = 2,
        /// <summary>The game logged an OGD event. Id = hash of name, Value = hash of event_data.</summary>
        Event = 3,
        /// <summary>State check. Id = probe, Value = state hash.</summary>
        Probe = 4,
        /// <summary>Loading finished and the timeline resumes here. Value = random seed, Time/Phase in ns, Text = scene.</summary>
        Resume = 5,
        /// <summary>Screen size changed. Id = width, Value = height.</summary>
        Screen = 6,
        /// <summary>Application focus changed. Value = 0/1.</summary>
        Focus = 7
    }

    public struct ReplayRecord {
        public ReplayRecordType Type;
        public uint Id;
        public uint Value;
        public long Time;
        public long Phase;
        public string Text;
    }

    [Flags]
    public enum ReplayKeyState : byte {
        Held = 1,
        Down = 2,
        Up = 4
    }

    public struct ReplayKey {
        public int Code;
        public ReplayKeyState State;
    }

    public struct ReplayTouch {
        public int FingerId;
        public byte Phase;
        public float X;
        public float Y;
    }

    /// <summary>
    /// Everything from outside the game that one frame consumed.
    /// </summary>
    public sealed class ReplayFrame {
        /// <summary>Frame ran while the game was loading. Its timing isn't reproduced.</summary>
        public bool Loading;
        /// <summary>Time step in nanoseconds.</summary>
        public long DeltaNs;
        /// <summary>Number of FixedUpdate steps the frame ran.</summary>
        public int FixedSteps;
        public float PointerX;
        public float PointerY;
        public byte ButtonsHeld;
        public byte ButtonsDown;
        public byte ButtonsUp;
        public float ScrollX;
        public float ScrollY;
        public string Text;
        public readonly List<ReplayKey> Keys = new List<ReplayKey>(2);
        public readonly List<ReplayTouch> Touches = new List<ReplayTouch>(0);
        public readonly List<ReplayRecord> Records = new List<ReplayRecord>(0);

        public void Clear() {
            Loading = false;
            DeltaNs = 0;
            FixedSteps = 0;
            PointerX = PointerY = ScrollX = ScrollY = 0;
            ButtonsHeld = ButtonsDown = ButtonsUp = 0;
            Text = null;
            Keys.Clear();
            Touches.Clear();
            Records.Clear();
        }

        public bool TryGetRecord(ReplayRecordType type, out ReplayRecord record) {
            for (int i = 0; i < Records.Count; i++) {
                if (Records[i].Type == type) {
                    record = Records[i];
                    return true;
                }
            }
            record = default(ReplayRecord);
            return false;
        }
    }

    public sealed class ReplayFormatException : Exception {
        public ReplayFormatException(string message) : base(message) { }
    }

    /// <summary>
    /// Binary frame encoding. Has no dependency on UnityEngine, so it can be tested outside the editor.
    /// Every chunk decodes on its own: delta state resets at each chunk start.
    /// </summary>
    static public class ReplayCodec {
        public const int Version = 1;

        private const uint FlagPointer = 1 << 0;
        private const uint FlagButtons = 1 << 1;
        private const uint FlagKeys = 1 << 2;
        private const uint FlagScroll = 1 << 3;
        private const uint FlagText = 1 << 4;
        private const uint FlagTouch = 1 << 5;
        private const uint FlagRecords = 1 << 6;
        private const uint FlagLoading = 1 << 7;
        private const uint FlagPointerRaw = 1 << 8;
        private const uint FlagFixedNotOne = 1 << 9;

        public sealed class Encoder {
            private byte[] m_Buffer = new byte[4096];
            private int m_Length;
            private int m_Frames;
            private bool m_HasPointer;
            private float m_X, m_Y;
            private byte m_Held;

            public int Length { get { return m_Length; } }
            public int Frames { get { return m_Frames; } }

            public void Write(ReplayFrame frame) {
                bool moved = !m_HasPointer || frame.PointerX != m_X || frame.PointerY != m_Y;
                bool raw = moved && !(IsSmallInteger(frame.PointerX) && IsSmallInteger(frame.PointerY) && IsSmallInteger(m_X) && IsSmallInteger(m_Y));

                uint flags = 0;
                if (moved) flags |= raw ? FlagPointer | FlagPointerRaw : FlagPointer;
                if (frame.ButtonsHeld != m_Held || frame.ButtonsDown != 0 || frame.ButtonsUp != 0) flags |= FlagButtons;
                if (frame.Keys.Count > 0) flags |= FlagKeys;
                if (frame.ScrollX != 0 || frame.ScrollY != 0) flags |= FlagScroll;
                if (!string.IsNullOrEmpty(frame.Text)) flags |= FlagText;
                if (frame.Touches.Count > 0) flags |= FlagTouch;
                if (frame.Records.Count > 0) flags |= FlagRecords;
                if (frame.Loading) flags |= FlagLoading;
                if (frame.FixedSteps != 1) flags |= FlagFixedNotOne;

                UInt(flags);
                UInt((ulong) Math.Max(0, frame.DeltaNs));
                if ((flags & FlagFixedNotOne) != 0) UInt((ulong) Math.Max(0, frame.FixedSteps));

                if (raw) {
                    Float(frame.PointerX);
                    Float(frame.PointerY);
                } else if (moved) {
                    Int((long) frame.PointerX - (long) m_X);
                    Int((long) frame.PointerY - (long) m_Y);
                }
                m_X = frame.PointerX;
                m_Y = frame.PointerY;
                m_HasPointer = true;

                if ((flags & FlagButtons) != 0) {
                    Byte(frame.ButtonsHeld);
                    Byte(frame.ButtonsDown);
                    Byte(frame.ButtonsUp);
                }
                m_Held = frame.ButtonsHeld;

                if ((flags & FlagKeys) != 0) {
                    UInt((ulong) frame.Keys.Count);
                    for (int i = 0; i < frame.Keys.Count; i++) {
                        UInt((ulong) frame.Keys[i].Code);
                        Byte((byte) frame.Keys[i].State);
                    }
                }
                if ((flags & FlagScroll) != 0) {
                    Float(frame.ScrollX);
                    Float(frame.ScrollY);
                }
                if ((flags & FlagText) != 0) Str(frame.Text);
                if ((flags & FlagTouch) != 0) {
                    UInt((ulong) frame.Touches.Count);
                    for (int i = 0; i < frame.Touches.Count; i++) {
                        ReplayTouch t = frame.Touches[i];
                        Int(t.FingerId);
                        Byte(t.Phase);
                        Float(t.X);
                        Float(t.Y);
                    }
                }
                if ((flags & FlagRecords) != 0) {
                    UInt((ulong) frame.Records.Count);
                    for (int i = 0; i < frame.Records.Count; i++) {
                        Record(frame.Records[i]);
                    }
                }
                m_Frames++;
            }

            /// <summary>
            /// Returns the encoded chunk and starts a new one.
            /// </summary>
            public byte[] Take() {
                byte[] data = new byte[m_Length];
                Buffer.BlockCopy(m_Buffer, 0, data, 0, m_Length);
                m_Length = 0;
                m_Frames = 0;
                m_HasPointer = false;
                m_X = m_Y = 0;
                m_Held = 0;
                return data;
            }

            private void Record(ReplayRecord r) {
                Byte((byte) r.Type);
                switch (r.Type) {
                    case ReplayRecordType.Gate:
                        UInt(r.Id);
                        break;
                    case ReplayRecordType.Signal:
                        UInt(r.Id);
                        Str(r.Text);
                        break;
                    case ReplayRecordType.Event:
                    case ReplayRecordType.Probe:
                    case ReplayRecordType.Screen:
                        UInt(r.Id);
                        UInt(r.Value);
                        break;
                    case ReplayRecordType.Resume:
                        UInt(r.Value);
                        Int(r.Time);
                        Int(r.Phase);
                        Str(r.Text);
                        break;
                    case ReplayRecordType.Focus:
                        UInt(r.Value);
                        break;
                    default:
                        throw new ReplayFormatException("Unknown record type " + (int) r.Type);
                }
            }

            private void Reserve(int count) {
                if (m_Length + count > m_Buffer.Length) {
                    Array.Resize(ref m_Buffer, Math.Max(m_Buffer.Length * 2, m_Length + count));
                }
            }

            private void Byte(byte value) {
                Reserve(1);
                m_Buffer[m_Length++] = value;
            }

            private void UInt(ulong value) {
                Reserve(10);
                while (value >= 0x80) {
                    m_Buffer[m_Length++] = (byte) (value | 0x80);
                    value >>= 7;
                }
                m_Buffer[m_Length++] = (byte) value;
            }

            private void Int(long value) {
                UInt((ulong) ((value << 1) ^ (value >> 63)));
            }

            private void Float(float value) {
                // shifts rather than BitConverter.GetBytes, to avoid allocating every frame
                uint bits = FloatBits.ToUInt(value);
                Reserve(4);
                m_Buffer[m_Length++] = (byte) bits;
                m_Buffer[m_Length++] = (byte) (bits >> 8);
                m_Buffer[m_Length++] = (byte) (bits >> 16);
                m_Buffer[m_Length++] = (byte) (bits >> 24);
            }

            private void Str(string value) {
                value = value ?? string.Empty;
                int count = Encoding.UTF8.GetByteCount(value);
                UInt((ulong) count);
                Reserve(count);
                m_Length += Encoding.UTF8.GetBytes(value, 0, value.Length, m_Buffer, m_Length);
            }
        }

        /// <summary>
        /// Decodes one chunk, appending its frames. Throws if the data is damaged.
        /// </summary>
        static public void Decode(byte[] data, List<ReplayFrame> frames) {
            Reader r = new Reader(data);
            float x = 0, y = 0;
            byte held = 0;

            while (!r.AtEnd) {
                ReplayFrame f = new ReplayFrame();
                uint flags = (uint) r.UInt();
                f.Loading = (flags & FlagLoading) != 0;
                f.DeltaNs = (long) r.UInt();
                f.FixedSteps = (flags & FlagFixedNotOne) != 0 ? (int) r.UInt() : 1;

                if ((flags & FlagPointer) != 0) {
                    if ((flags & FlagPointerRaw) != 0) {
                        x = r.Float();
                        y = r.Float();
                    } else {
                        x += r.Int();
                        y += r.Int();
                    }
                }
                f.PointerX = x;
                f.PointerY = y;

                if ((flags & FlagButtons) != 0) {
                    held = r.Byte();
                    f.ButtonsDown = r.Byte();
                    f.ButtonsUp = r.Byte();
                }
                f.ButtonsHeld = held;

                if ((flags & FlagKeys) != 0) {
                    int count = r.Count();
                    for (int i = 0; i < count; i++) {
                        f.Keys.Add(new ReplayKey() { Code = (int) r.UInt(), State = (ReplayKeyState) r.Byte() });
                    }
                }
                if ((flags & FlagScroll) != 0) {
                    f.ScrollX = r.Float();
                    f.ScrollY = r.Float();
                }
                if ((flags & FlagText) != 0) f.Text = r.Str();
                if ((flags & FlagTouch) != 0) {
                    int count = r.Count();
                    for (int i = 0; i < count; i++) {
                        ReplayTouch t;
                        t.FingerId = (int) r.Int();
                        t.Phase = r.Byte();
                        t.X = r.Float();
                        t.Y = r.Float();
                        f.Touches.Add(t);
                    }
                }
                if ((flags & FlagRecords) != 0) {
                    int count = r.Count();
                    for (int i = 0; i < count; i++) {
                        f.Records.Add(r.Record());
                    }
                }
                frames.Add(f);
            }
        }

        private struct Reader {
            private readonly byte[] m_Data;
            private int m_Position;

            public Reader(byte[] data) {
                m_Data = data;
                m_Position = 0;
            }

            public bool AtEnd { get { return m_Position >= m_Data.Length; } }

            public byte Byte() {
                if (m_Position >= m_Data.Length) throw new ReplayFormatException("Replay chunk is cut short");
                return m_Data[m_Position++];
            }

            public ulong UInt() {
                ulong value = 0;
                for (int shift = 0; shift < 70; shift += 7) {
                    byte b = Byte();
                    value |= (ulong) (b & 0x7F) << shift;
                    if ((b & 0x80) == 0) return value;
                }
                throw new ReplayFormatException("Replay chunk has a malformed number");
            }

            public long Int() {
                ulong v = UInt();
                return (long) (v >> 1) ^ -(long) (v & 1);
            }

            // a count can't be larger than the bytes left, so damaged data can't cause a huge allocation
            public int Count() {
                ulong v = UInt();
                if (v > (ulong) (m_Data.Length - m_Position)) throw new ReplayFormatException("Replay chunk has a malformed count");
                return (int) v;
            }

            public float Float() {
                uint bits = Byte();
                bits |= (uint) Byte() << 8;
                bits |= (uint) Byte() << 16;
                bits |= (uint) Byte() << 24;
                return FloatBits.ToFloat(bits);
            }

            public string Str() {
                int count = Count();
                string s = Encoding.UTF8.GetString(m_Data, m_Position, count);
                m_Position += count;
                return s;
            }

            public ReplayRecord Record() {
                ReplayRecord r = new ReplayRecord();
                r.Type = (ReplayRecordType) Byte();
                switch (r.Type) {
                    case ReplayRecordType.Gate:
                        r.Id = (uint) UInt();
                        break;
                    case ReplayRecordType.Signal:
                        r.Id = (uint) UInt();
                        r.Text = Str();
                        break;
                    case ReplayRecordType.Event:
                    case ReplayRecordType.Probe:
                    case ReplayRecordType.Screen:
                        r.Id = (uint) UInt();
                        r.Value = (uint) UInt();
                        break;
                    case ReplayRecordType.Resume:
                        r.Value = (uint) UInt();
                        r.Time = Int();
                        r.Phase = Int();
                        r.Text = Str();
                        break;
                    case ReplayRecordType.Focus:
                        r.Value = (uint) UInt();
                        break;
                    default:
                        throw new ReplayFormatException("Unknown record type " + (int) r.Type);
                }
                return r;
            }
        }

        static private bool IsSmallInteger(float value) {
            return value > -1000000 && value < 1000000 && value == (int) value;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        private struct FloatBits {
            [System.Runtime.InteropServices.FieldOffset(0)] private float m_Float;
            [System.Runtime.InteropServices.FieldOffset(0)] private uint m_UInt;

            static public uint ToUInt(float f) { FloatBits b = default(FloatBits); b.m_Float = f; return b.m_UInt; }
            static public float ToFloat(uint u) { FloatBits b = default(FloatBits); b.m_UInt = u; return b.m_Float; }
        }

        #region Hash

        // FNV-1a over UTF-16 code units, low byte then high byte

        public const uint HashSeed = 2166136261;

        static public uint Hash(uint hash, char c) {
            unchecked {
                hash = (hash ^ (byte) c) * 16777619;
                return (hash ^ (byte) (c >> 8)) * 16777619;
            }
        }

        static public uint Hash(string text) {
            uint hash = HashSeed;
            if (text != null) {
                for (int i = 0; i < text.Length; i++) hash = Hash(hash, text[i]);
            }
            return hash;
        }

        static public uint Hash(StringBuilder text) {
            uint hash = HashSeed;
            for (int i = 0; i < text.Length; i++) hash = Hash(hash, text[i]);
            return hash;
        }

        #endregion // Hash
    }
}
