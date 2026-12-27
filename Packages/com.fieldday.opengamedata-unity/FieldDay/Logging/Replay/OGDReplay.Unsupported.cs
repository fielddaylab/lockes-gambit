#if !UNITY_2019_3_OR_NEWER
namespace OGD.Replay {
    /// <summary>
    /// Replay needs Unity 2019.3 or newer. On older versions the logger works as before, without it.
    /// </summary>
    static internal class OGDReplay {
        internal const bool IsActive = false;
        internal const bool IsPlaying = false;
        static internal void ObserveEvent(string name, uint dataHash) { }
        static internal void OnLogDisposed(OGDLog log) { }
    }
}
#endif // !UNITY_2019_3_OR_NEWER
