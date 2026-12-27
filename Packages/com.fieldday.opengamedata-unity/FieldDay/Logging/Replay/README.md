# Session replay

Records what the outside world gives a game (input, frame times, random seeds, load timing, server replies) as ordinary
OpenGameData events, then re-runs the same build from those events alone.

**Status: experimental.** The recorder and player pass the tests in `Tests~` against a simulated engine. They have not yet
been run inside Unity, so neither game has been replayed for real.

## Use

| | Command line | Web page |
|---|---|---|
| Record | `-ogdRecord` | `?ogd_record=1` |
| Replay an export | `-ogdReplay session.jsonl` | `?ogd_replay=session.jsonl` |
| Pick a session, speed | `-ogdReplaySession ID -ogdReplaySpeed 4` | `&ogd_replay_session=ID&ogd_replay_speed=4` |
| Save the report | `-ogdReplayReport report.json` | in the browser console |

Speed 0 runs as fast as the machine allows. In a browser, speed isn't adjustable: frames follow the display, so use a 60 Hz one.
Without one of these options nothing is recorded and the game behaves as before.

## Events

- `replay_start`: build, screen size and fixed time step
- `replay_data`: about one every 2 seconds. `n` is the order, `d` is base64
- `replay_end`: chunk count, if the game closed properly

They carry no `game_state`, and don't go to Firebase. Expect about 5 to 8 kbit/s per player.

## The report

A replay checks itself. Every OGD event the game logs again is compared with the recording: name, `event_data` and frame.
`verified` is true only if all of them match. A replay that drifts says where it first went wrong, so don't treat an
unverified one as what the player saw.

## If something goes wrong

Every hook the recorder has into the game is guarded. On any error it switches itself off for the rest of the session, logs
one warning, and input, clocks and server calls go straight through to Unity. It also stops if it costs more than 2 ms a
frame, if telemetry can't be sent, or after 3 hours. What was already sent can still be replayed.

## Limits

- **Only sessions recorded this way can be replayed.** Older telemetry doesn't hold enough to do it.
- **Same build only.** Keep every build you record on; `replay_start` has its ID. Another build is refused.
- **No jumping.** To reach minute 20 the replay plays minutes 0 to 20, though it can do so faster than real time.
- The last 2 to 5 seconds can be lost when a player closes the tab.
- Sound isn't kept in step. Keyboard and gamepad menu navigation is switched off while recording.
- A replay never contacts the server and never uploads events.

## Privacy

Typed text is stored as `xxxx`. Server replies are stored whole, and can include the player code and save data.
Recording captures everything a student does on screen, so check it against your study protocol before turning it on.

## Adding it to a game

1. In files that read `Input`, add `using Input = OGD.Replay.ReplayInput;`. Where absolute time matters, add
   `using Time = OGD.Replay.ReplayTime;`.
2. Set the input module's `inputOverride` to `ReplayUIInput.For(module)`.
3. Before the first real scene, call `ReplayLauncher.Launch` with `IsLoading` and `OnSeed`. Reseed every random source in `OnSeed`.
4. Wrap waits on asynchronous work in `OGDReplay.Gate`.
5. For server requests, call `OGDReplay.Signal` when recording and `AwaitSignal` instead of the request when playing.

`GameReplay.cs` in Locke's Gambit and Project Hercules is a working example of step 3.
