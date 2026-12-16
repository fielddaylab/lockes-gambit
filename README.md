# Spacefab
Repo for the Spacefab project

## OGD 1.0 Data Schema

Spacefab logs through `com.fieldday.opengamedata-unity` 3.0.0-rc1, which emits the **OpenGameData
Event Standard Schema 1.0**. The endpoint and schema version are inherited from the module and are
not set by this game. (This repo publishes under the preview slug **spacefab**, and logs with
`AppId` `SPACEFAB`.)

### Elements sent with every event

| Element | Source | Notes |
| --- | --- | --- |
| `game_id` | `m_AppId` (`SPACEFAB`) | required |
| `session_id` | logger | required |
| `timestamp` | logger | required |
| `source_version` / `game_version` | `m_AppVersion` | required |
| `schema_version` | module | required, inherited |
| `log_version` | `CLIENT_LOG_VERSION` | required |
| `condition` | `BuildInfo.Branch()` | per request |
| `session_sequence_index`, `game_time` | logger | sequencing |
| `event_id` | `OGDEventCodes` | **new** — standard catalog code |
| `event_name` / `event_data` | call site | unchanged |
| `game_state` | `SubmitGameState()` | `current_contract`, `current_minigame`, `contract_levels`, `design_grid` |
| `game_segment` | `SubmitGameSegment()` | **new** — `contract`, `level` |
| `player_history` | `SubmitPlayerHistory()` | **new** — `sessions`, `contracts_done` (per request) |

`event_id` costs nothing on the wire: under schema 1.0 the logger already sends `event_id` on every
event, defaulting to `9999` ("logged without an event id", `OGDLog.cs:813-816`), so using a real
four-digit catalog code is a like-for-like swap. Measured at **+0 bytes**.

Codes are defined in `OGDEventCodes.cs` next to the analytics service, which **aliases** the
generated catalog (`OGD.OGDEvents`) rather than hard-coding integers, so catalog changes arrive
with the next package bump instead of drifting silently.

`game_segment` is held to two short scalars because it rides **every** event — each field is paid
on every event. `player_history` rides the upload header once per **request** under schema 1.0
(`OGDLog.cs:745-747`), not once per event, but it repeats on every flush, so it is held to two
small cumulative counters.

### `event_id` mapping

All 37 of Spacefab's event names map to a standard type; none are invented.

| Event | `event_id` | Standard type |
| --- | --- | --- |
| `session_start` | 1100 | SessionStarted |
| `click_new_game`, `click_resume_game` | 1204 | SelectMenuOption |
| `fabrication_success`, `submission_succeeded` | 2310 | StartPositiveFeedback |
| `submission_failed` | 2410 | StartNegativeFeedback |
| `game_start` | 3000 | StartGlobalSegment |
| `design_level_begin`, `start_design`, `start_fabrication`, `start_research`, `start_supply_chain` | 3100 | StartSegmentLevel |
| `design_complete`, `fabrication_complete` | 3101 | EndSegmentLevel |
| `exit_design` | 3102 | AbandonSegmentLevel |
| `station_complete` | 3111 | EndSubsegmentRound |
| `accept_contract` | 3200 | StartSegmentQuestObjective |
| `start_test` | 4000 | SubmitResponse |
| `fill_grid` | 4101 | PlaceObjectValid |
| `invalid_activation` | 4102 | PlaceObjectInvalid |
| `select_tool`, `start_select_contract` | 4200 | SelectObject |
| `activate_station` | 4202 | ActivateObject |
| `use_automation` | 4205 | UseObject |
| `level_menu_displayed`, `open_contract_view`, `ship_menu_displayed` | 4701 | OpenInterface |
| `select_design`, `select_fabrication`, `select_level`, `select_research`, `select_supply_chain` | 4705 | SelectItem |
| `confirm_select_contract` | 4706 | ConfirmSelection |
| `cancel_select_contract` | 4707 | CancelSelection |
| `generate_wafer` | 7110 | CreateEntity |
| `instruction_updated` | 7502 | UpdateInterfaceElement |
| `timer_start` | 7600 | StartSystemSignal |

### Measured cost

Serializer-accurate computation against the rc1 serializer (no local Unity, so a computation, not a
capture), over a 250-event representative session derived from this file's actual call sites:
**+17.99% worst case** (+13.85% at 5 events/request), inside the +20% budget.
Per-field at 5 events/request: `event_id` **+0 B**, `+game_segment` +24,000 B,
`+player_history` +27,350 B.
