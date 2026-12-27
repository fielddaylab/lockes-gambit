using BeauUtil;
using OGD.Replay;

namespace FieldDay.Data {
    /// <summary>
    /// Connects the game to the OpenGameData replay recorder. Does nothing unless the game is launched
    /// with one of the options listed in ReplayLauncher.
    /// </summary>
    static public class GameReplay {
        [InvokePreBoot]
        static private void Launch() {
            ReplayLauncher.Launch(new ReplayOptions() {
                IgnoredScenes = new string[] { "Boot" },
                IsLoading = IsLoading,
                OnSeed = (seed) => RNG.Instance = new System.Random(seed)
            });
        }

        // scenes that load alongside the main one count too, since their timing also varies
        static private bool IsLoading() {
            return Game.Scenes.IsLoadingAnyScene() || Game.Scenes.IsMainLoading();
        }
    }
}
