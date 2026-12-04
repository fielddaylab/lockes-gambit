using BeauUtil;
using BeauUtil.Debugger;
using BeauUtil.Tags;
using FieldDay;
using FieldDay.Analytics;
using FieldDay.Scripting;
using FieldDay.Vox;
using OGD;
using SpaceFab;
using SpaceFab.Design;
using SpaceFab.Fabrication;
using SpaceFab.Fabrication.Sequence;
using SpaceFab.Materials;
using SpaceFab.Overarching;
using SpaceFab.Research;
using SpaceFab.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using Debug = UnityEngine.Debug;


namespace SpaceFab.Logging
{
    public class Logging : MonoBehaviour
    {
        #region Enums

        public enum VolumeType: byte
        {
            MASTER,
            MUSIC,
            SFX
        }

        public enum ToolID : byte
        {
            PTYPE,
            NTYPE,
            METAL,
            CONTACT,
            GATE
        }

        public enum Minigame: byte
        {
            RESEARCH,
            DESIGN,
            SUPPLY_CHAIN,
            FABRICATION
        }

        public enum Layer: byte
        {
            METAL,
            SILICON
        }

        public enum ElementState: byte
        {
            HI,
            LO
        }

        public enum Material : byte
        {
            ALUMINUM,
            BORON,
            COPPER,
            DIAMOND,
            GALLIUM_ARSENIDE,
            GALLIUM_NITRIDE,
            GERMANIUM,
            GOLD,
            MAGNESIUM,
            PHOSPHORUS,
            RAW_DIAMOND,
            SILICON,
            SILICON_CARBIDE,
            SILICON_DIOXIDE,
            TUNGSTEN
        }

        public enum Chamber: byte
        {
            Battery,
            Thermal,
            Doping
        }

        public enum ChamberSlot : byte
        {
            BatterySlot,
            ThermalSlot,
            DopantSlot,
            SubstrateSlot
        }

        public enum DopantRejection: byte
        {
            INVALID_SUBSTRATE,
            UNIDENTIFIED_SUBSTRATE,
            DOPANT_TOO_BIG,
            POLYATOMIC_DOPANT,
            SUBSTRATE_DOPANT_DUPLICATED,
            UNSTABLE_ELECTRON_COUNT
        }

        public enum Station: byte
        {
            FURNACE,
            SPIN_COATER,
            MASK_ALIGNER,
            ETCHER,
            ION_IMPLANTER,
            SPUTTERER
        }

        public enum FabricationAction: byte
        {

        }

        public enum FabricationLayer: byte
        {
            METAL,
            PTYPE,
            NTYPE
        }

        #endregion // Enums

        public struct DesignIO
        {
            public List<GridCoord> Inputs;
            public List<GridCoord> Outputs;
        }

        public struct DesignGrid
        {
            public List<List<HashSet<ToolID>>> Grid;
        }

        // public  List<List<HashSet<ToolID>>> DesignGrid;

        private const ushort CLIENT_LOG_VERSION = 0;
        private readonly JsonBuilder m_JsonBuilder = new JsonBuilder(Unsafe.KiB * 64); // json allocation capacity
        private OGDLog m_Log;
        [NonSerialized] private bool m_Debug;

        #region Inspector

        [SerializeField, Required] private string m_AppId = "SPACEFAB";
        [SerializeField, Required] private string m_AppVersion;
        [SerializeField] private FirebaseConsts m_Firebase;
        [SerializeField] private bool m_Testing;

        [NonSerialized] private float m_LaunchTime;
        [NonSerialized] private string m_CurrentContract;
        [NonSerialized] private Minigame? m_CurrentMinigame;
        [NonSerialized] private Dictionary<string, Dictionary<Minigame, int>> m_ContractLevels = new Dictionary<string, Dictionary<Minigame, int>>(); // number of levels of each minigame, specified by the contract
        [NonSerialized] private DesignGrid? m_DesignGrid = null;

        [NonSerialized] private List<string> m_PendingFailedTests;
        [NonSerialized] private Dictionary<string, ElementState> m_inputsState = new Dictionary<string, ElementState>();
        [NonSerialized] private Dictionary<string, ElementState> m_outputsState = new Dictionary<string, ElementState>();

        #endregion //Inspector

        private void Start()
        {
            m_LaunchTime = Time.realtimeSinceStartup;
            RegisterEvents();
            PrepareLogging();
        }

        #region Game State

        private void SubmitGameState()
        {
            m_JsonBuilder.Clear();

            // TODO
            m_JsonBuilder.Begin()
                .Field("seconds_from_launch", Time.realtimeSinceStartup - m_LaunchTime)
                .Field("current_contract", m_CurrentContract)
                .Field("current_minigame", m_CurrentMinigame.HasValue ? m_CurrentMinigame.Value.ToString() : null);
            
            m_JsonBuilder.BeginObject("contract_levels"); // key: contract
            if (m_ContractLevels != null)
            {
                foreach (var kvp in m_ContractLevels)
                {
                    m_JsonBuilder.BeginObject(kvp.Key); // key: minigame
                    foreach (var minigameKvp in kvp.Value)
                    {
                        m_JsonBuilder.Field(minigameKvp.Key.ToString(), minigameKvp.Value); // value: number of levels
                    }
                    m_JsonBuilder.EndObject();
                }
            }
            m_JsonBuilder.EndObject();

            if (m_CurrentMinigame == Minigame.DESIGN)
            {
                if (m_DesignGrid.HasValue)
                {
                    m_JsonBuilder.BeginArray("design_grid");
                    m_DesignGrid.Value.Grid.ForEach(row => row.ForEach(cell =>
                    {
                        m_JsonBuilder.BeginArray();
                        foreach (var toolId in cell)
                        {
                            m_JsonBuilder.Item(toolId.ToString());
                        }
                        m_JsonBuilder.EndArray();
                    }));
                    m_JsonBuilder.EndArray();
                }
                else
                {
                    m_JsonBuilder.Field("design_grid", (string)null);
                }

            }
            else
            {
                m_JsonBuilder.BeginArray("design_grid");
                m_JsonBuilder.EndArray();
            }
            m_Log.GameState(m_JsonBuilder.End());
        }

        private void UpdateContractLevels(string contract, Minigame minigame, int numLevel)
        {
            m_ContractLevels[contract][minigame] += numLevel ;
        }

        private void UpdateContractId(string contract)
        {
            m_CurrentContract = contract;
            SubmitGameState();
        }

        private void UpdateDesignGridState(Vector2Int gridPos, string tool)
        {
            if (!m_DesignGrid.HasValue)
            {
                var grid = new List<List<HashSet<ToolID>>>(DesignConsts.NUM_GRID_ROWS);
                for (int i = 0; i < DesignConsts.NUM_GRID_ROWS; i++)
                {
                    var row = new List<HashSet<ToolID>>(DesignConsts.NUM_GRID_COLS);
                    for (int j = 0; j < DesignConsts.NUM_GRID_COLS; j++)
                    {
                        row.Add(new HashSet<ToolID>());
                    }
                    grid.Add(row);
                }

                m_DesignGrid = new DesignGrid() { Grid = grid };
            }

            switch (tool)
            {
                case "ClearAll":
                    for (int i = 0; i < DesignConsts.NUM_GRID_ROWS; i++)
                    {
                        for (int j = 0; j < DesignConsts.NUM_GRID_COLS; j++)
                        {
                            m_DesignGrid.Value.Grid[i][j].Clear();
                        }
                    } 
                    break;
                case "Erase":
                    m_DesignGrid.Value.Grid[gridPos.x][gridPos.y].Clear();
                    break;
                case "Metal":
                    if (!m_DesignGrid.Value.Grid[gridPos.x][gridPos.y].Contains(ToolID.METAL))
                    {
                        m_DesignGrid.Value.Grid[gridPos.x][gridPos.y].Add(ToolID.METAL);
                    }
                    break;
                case "PTransistor":
                    if (!m_DesignGrid.Value.Grid[gridPos.x][gridPos.y].Contains(ToolID.PTYPE))
                    {
                        m_DesignGrid.Value.Grid[gridPos.x][gridPos.y].Add(ToolID.PTYPE);
                    }
                    break;
                case "NTransistor":
                    if (!m_DesignGrid.Value.Grid[gridPos.x][gridPos.y].Contains(ToolID.NTYPE))
                    {
                        m_DesignGrid.Value.Grid[gridPos.x][gridPos.y].Add(ToolID.NTYPE);
                    }
                    break;
                case "Via":
                    if (!m_DesignGrid.Value.Grid[gridPos.x][gridPos.y].Contains(ToolID.CONTACT))
                    {
                        m_DesignGrid.Value.Grid[gridPos.x][gridPos.y].Add(ToolID.CONTACT);
                    }
                    break;
                case "Gate":
                case "GateAbove":
                case "GateBelow":
                    if (!m_DesignGrid.Value.Grid[gridPos.x][gridPos.y].Contains(ToolID.GATE))
                    {
                        m_DesignGrid.Value.Grid[gridPos.x][gridPos.y].Add(ToolID.GATE);
                    }
                    break;
                case "Implicit":
                case "NONE":
                case "Input":
                case "Output":
                    break;
                default:
                    Log.Error("[Logging] Unrecognized tool.");
                    break;
            }
            SubmitGameState();
        }


        #endregion // Game State

        #region Initialization

        private void PrepareLogging()
        {
#if DEVELOPMENT
            m_Debug = true;
#endif // DEVELOPMENT

            m_Log = new OGDLog(CreateOGDConsts(), new OGDLog.MemoryConfig(2048 * 2, Unsafe.KiB * 64, 256));

            if (!string.IsNullOrEmpty(m_Firebase.ApiKey))
            {
                m_Log.UseFirebase(m_Firebase);
            }
            m_Log.SetDebug(m_Debug);

            // "testing mode" in editor: skip OGD upload but disable debug
#if UNITY_EDITOR
            if (!m_Testing)
            {
                m_Log.AddSettings(OGDLog.SettingsFlags.SkipOGDUpload);
                m_Log.SetDebug(false);
            }
#endif //UNITY_EDITOR

            OGDLog.SchedulingConfig sched = OGDLog.SchedulingConfig.Default;
            sched.FlushDelay = 2;
            m_Log.ConfigureScheduling(sched);
        }

        private void SetAnalyticsUserCode(string userCode)
        {
            Log.Msg("[OGDLog] Assigning user code {0}", userCode);
            m_Log.SetUserId(userCode);
            m_Log.NewEvent("session_start");
            m_Log.Initialize(CreateOGDConsts());

            ScriptUtility.Runtime.OnTaggedLineProcessed.Deregister(TestResultHandler);
            ScriptUtility.Runtime.OnTaggedLineProcessed.Register(TestResultHandler, this);
        }

        private OGDLogConsts CreateOGDConsts()
        {
            return new OGDLogConsts()
            {
                AppId = m_AppId,
                AppVersion = m_AppVersion,
                AppBranch = BuildInfo.Branch(),
                ClientLogVersion = CLIENT_LOG_VERSION,
            };
        }
        private void OnDestroy()
        {
            ScriptUtility.Runtime?.OnTaggedLineProcessed.Deregister(TestResultHandler);
        }

        #endregion //Initialization

        #region Event Registration
        private void RegisterEvents()
        {
            SpacefabGame.Events.Register<string>(GameEvents.TitleProfileStarting, SetAnalyticsUserCode);

            // Title
            SpacefabGame.Events
                //.Register<bool>(GameEvents.TitleStartGameClicked, LogGameStart)
                .Register(GameEvents.TitleNewGameClicked, LogClickNewGame)
                .Register(GameEvents.TitleContinueGameClicked, LogClickResumeGame)
                .Register(GameEvents.TitleSessionIdAssigned, LogSessionStart)
                .Register(GameEvents.ShipMenuDisplayed, LogShipMenuDisplayed)
                .Register<MinigameId>(GameEvents.SelectMinigame, HandleMinigameSelect)
                .Register<MinigameId>(GameEvents.StartMinigame, HandleMinigameStart)
                .Register<MinigameId>(GameEvents.OnMinigameExit, LogExitMinigame);

            // General
            SpacefabGame.Events
                .Register(GameEvents.SettingsOpenClicked, LogOpenSettings)
                .Register(GameEvents.SettingsCloseClicked, LogCloseSettings)
                .Register(GameEvents.CreditsEnterClicked, LogStartCredits)
                .Register(GameEvents.CreditsQuitClicked, LogQuitCredits)
                .Register<bool>(GameEvents.SettingsToggleFullScreen, LogToggleFullScreen)
                .Register<(VolumeType, float)>(GameEvents.SettingsSetVolume, (data) => LogSetVolume(data.Item1, data.Item2))
                .Register<int>(GameEvents.CutsceneStart, LogCutsceneStarted) // Cutscene
                .Register<int>(GameEvents.CutsceneComplete, LogCutsceneCompleted)
                .Register<(int, int)>(GameEvents.CutsceneClickedNext, (data) => LogClickCutsceneNext(data.Item1, data.Item2))
                .Register<(int, int)>(GameEvents.CutsceneAdvance, (data) => LogCutsceneAdvanced(data.Item1, data.Item2))
                .Register(GameEvents.DialogStarted, LogDialogStarted) // Dialog
                .Register(GameEvents.DialogCompleted, LogDialogCompleted)
                .Register<(string, string, string)>(GameEvents.DialogLineDisplayed, (data) => LogDialogLineDisplayed(data.Item1, data.Item2, data.Item3))
                .Register<string>(GameEvents.DialogClickAdvance, LogClickAdvanceDialog)
                .Register(GameEvents.MinigameDialogueDisplayed, LogHelperShown)
                .Register(GameEvents.MinigameDialogueHidden, LogHideHelper);

            // Contrat
            SpacefabGame.Events
                .Register(GameEvents.OpenContractView, LogOpenContractView)
                .Register<string>(GameEvents.AcceptContract, LogAcceptContract)
                .Register<string>(GameEvents.SelectContract, UpdateContractId)
                .Register<string>(GameEvents.StartChangeContract, LogStartChangeContract)
                .Register<string>(GameEvents.ConfirmSelectContract, LogConfirmSelectContract)
                .Register<string>(GameEvents.CancelSelectContract, LogCancelSelectContract);

            // Design
            SpacefabGame.Events
                .Register<GridStackConfig>(DesignScriptTriggers.OnLevelBegin, LogDesignLevelBegin)
                .Register<ToolType>(DesignScriptTriggers.OnToolSelected, LogSelectTool)
                .Register<(GridCoord, ToolType)>(DesignScriptTriggers.OnGridModified, (data) => LogFillGrid(data.Item1, data.Item2))
                .Register<(Vector2Int, string)>(DesignScriptTriggers.OnGridCleared, (data) => UpdateDesignGridState(data.Item1, data.Item2))
                .Register<(InputOutputNodeTypeFlags, FlowState)>(DesignScriptTriggers.OnInputToggled, (data) => LogToggleInput(data.Item1, data.Item2))
                .Register<ToolbarLayer>(DesignScriptTriggers.OnLayerSwitched, LogSwitchLayer)
                .Register<(Dictionary<string, FlowState>, Dictionary<string, FlowState>)>(GameEvents.DesignSimRowStarted, (data) => LogRunTest(data.Item1, data.Item2))
                .Register<(string, int, List<string>)>(DesignScriptTriggers.OnSingleTestComplete, (data) => LogTestResult(data.Item1, data.Item2, data.Item3))
                .Register(DesignScriptTriggers.OnAllTestsComplete, LogDesignComplete);

            // Research
            SpacefabGame.Events
                .Register(ResearchScriptTriggers.OnSetupComplete, LogResearchBegin)
                .Register<ActiveChamberKind>(ResearchScriptTriggers.OnChamberSwitched, LogSelectChamber)
                .Register<MaterialAsset>(ResearchScriptTriggers.OnSampleLifted, LogGrabSample)
                .Register<MaterialAsset>(ResearchScriptTriggers.OnSampleDropped, LogDropSample)
                .Register<(ActiveChamberKind, ChamberSlotKind, MaterialAsset)>(ResearchScriptTriggers.OnSlotFilled, (data) => LogPlaceSample(data.Item1, data.Item2, data.Item3))
                .Register<int>(ResearchScriptTriggers.OnVoltageIncreased, LogIncreaseVoltage)
                .Register<int>(ResearchScriptTriggers.OnVoltageDecreased, LogDecreaseVoltage)
                .Register<int>(ResearchScriptTriggers.OnHeatIncreased, LogIncreaseHeat)
                .Register<int>(ResearchScriptTriggers.OnHeatDecreased, LogDecreaseHeat)
                .Register<(MaterialAsset, string, int)>(ResearchScriptTriggers.OnMaterialExploded, (data) => LogSampleDestroyed(data.Item1, data.Item2, data.Item3))
                .Register<(MaterialAsset, ChamberSlot, DopantRejection)>(ResearchScriptTriggers.OnMaterialRejected, (data) => LogSampleRejected(data.Item1, data.Item2, data.Item3));

            // Fabrication
            SpacefabGame.Events
                .Register<FabricationSequence>(FabricationScriptTriggers.OnAttempt, LogFabricationBegin)
                .Register(FabricationScriptTriggers.OnWaferGenerated, LogGenerateWafer)
                .Register(FabricationScriptTriggers.OnTimerStart, LogTimerStart)
                .Register<float>(FabricationScriptTriggers.OnTimerStop, LogTimerStop)
                .Register<SequenceChunk>(FabricationScriptTriggers.OnLayerCompleted, LogLayerCompleted)
                .Register<(SequenceStepID, bool)>(FabricationScriptTriggers.OnInstructionUpdated, (data) => LogInstructionUpdated(data.Item1, data.Item2))
                .Register< SequenceStepID>(FabricationScriptTriggers.OnStationActivated, LogActivateStation)
                .Register<(SerializedHash32, SequenceStepID)>(FabricationScriptTriggers.OnStationInvalidActivated, (data) => LogInvalidActivation(data.Item1, data.Item2))
                .Register<(SequenceStepID, float)>(FabricationScriptTriggers.OnMicrogameCompleted, (data) => LogStationComplete(data.Item1, data.Item2))
                .Register(GameEvents.FabCompleted, LogFabricationComplete)
                .Register<(float, float, int)>(GameEvents.FabSucceeded, (data) => LogFabricationSuccess(data.Item1, data.Item2, data.Item3));


            // Wiki
            SpacefabGame.Events
                .Register<(string, string)>(WikiConsts.OnToggledOpen, (data) => LogShowWiki(data.Item1, data.Item2))
                .Register(WikiConsts.OnToggledClosed, LogHideWiki)
                .Register<(string, string)>(WikiConsts.OnTabSelected, (data) => LogWikiSelectTab(data.Item1, data.Item2))
                .Register<(string, string)>(WikiConsts.OnPageSelected, (data) => LogWikiSelectPage(data.Item1, data.Item2))
                .Register<string>(WikiConsts.OnObservationsTabSelected, LogWikiSelectObservationTab)
                .Register<string>(WikiConsts.OnObservationsPageSelected, LogWikiSelectObservationPage)
                .Register<(bool, MaterialPropertyLabel, MaterialAsset, MaterialAsset)>(WikiConsts.OnObservationChipSelected, (data) => LogClickSelectObservation(data.Item1, data.Item2, data.Item3, data.Item4))
                .Register<(MaterialPropertyLabel, MaterialAsset, MaterialAsset)>(WikiConsts.OnObservationChipDeselected, (data) => LogClickDeselectObservation(data.Item1, data.Item2, data.Item3));
        }
        #endregion

        #region Logging Variables

        //[NonSerialized] private string m_CurrentContractId;

        #endregion // Logging Variables

        #region State Handlers
        private ToolID ConvertToToolID(GridCellConfig cellConfig)
        {
            if (cellConfig.CellType != CellType.NONE)
            {
                switch (cellConfig.CellType)
                {
                    case CellType.Metal:
                        return ToolID.METAL;
                    case CellType.PTransistor:
                        return ToolID.PTYPE;
                    case CellType.NTransistor:
                        return ToolID.NTYPE;
                    default:
                        throw new ArgumentException($"Unrecognized CellType: {cellConfig.CellType}");
                }
            }
            else
            {
                switch(cellConfig.TransferType)
                {
                    case TransferType.Via:
                        return ToolID.CONTACT;
                    case TransferType.GateAbove:
                    case TransferType.GateBelow:
                        return ToolID.GATE;
                    default:
                        throw new ArgumentException($"Unrecognized TransferType: {cellConfig.TransferType}");
                }
            }
        }

        #endregion // State Handlers

        #region Logging
        private void LogSessionStart()
        {
            m_Log.NewEvent("session_start");
        }

        private void LogGameStart(bool fromResume)
        {
            using (var e = m_Log.NewEvent("game_start")) {
                e.Param("from_resume", fromResume);
            }
        }

        #region Title

        private void LogClickNewGame()
        {
            m_Log.NewEvent("click_new_game");
            LogGameStart(false);
        }

        private void LogClickResumeGame()
        {
            m_Log.NewEvent("click_resume_game");
            LogGameStart(true);
            SubmitGameState();
        }

        private void LogStartCredits()
        {
            m_Log.NewEvent("start_credits");
        }

        private void LogQuitCredits()
        {
            m_Log.NewEvent("quit_credits");
        }

        private void LogOpenSettings()
        {
            m_Log.NewEvent("open_settings");
        }

        private void LogCloseSettings()
        {
            m_Log.NewEvent("close_settings");
        }

        private void LogToggleFullScreen(bool toggle)
        {
            using (var e = m_Log.NewEvent("toggle_fullscreen"))
            {
                e.Param("is_fullscreen", toggle);
            }
        }

        private void LogSetVolume(VolumeType type, float vol)
        {
            using (var e = m_Log.NewEvent("set_volume"))
            {
                e.Param("volume_type", type.ToString());
                e.Param("volume_level", Mathf.RoundToInt(vol));
            }
        }

        #endregion // Title

        #region Cutscene

        private void LogCutsceneStarted(int SceneId)
        {
            using (var e = m_Log.NewEvent("cutscene_started"))
            {
                e.Param("scene_id", SceneId);
            }
        }

        private void LogCutsceneCompleted(int SceneId)
        {
            using (var e = m_Log.NewEvent("cutscene_completed"))
            {
                e.Param("scene_id", SceneId);
            }   
        }

        private void LogClickCutsceneNext(int SceneId, int PanelId)
        {
            using (var e = m_Log.NewEvent("click_cutscene_next"))
            {
                e.Param("scene_id", SceneId);
                e.Param("panel_id", PanelId);
            }
        }

        private void LogCutsceneAdvanced(int SceneId, int PanelId)
        {
            using(var e = m_Log.NewEvent("cutscene_advanced"))
            {
                e.Param("scene_id", SceneId);
                e.Param("panel_id", PanelId);
            }
        }

        #endregion // Cutscene

        #region Dialog

        private void LogDialogStarted()
        {
            m_Log.NewEvent("dialog_started");
        }

        private void LogDialogCompleted()
        {
            m_Log.NewEvent("dialog_completed");
        }

        private void LogDialogLineDisplayed(string name, string content, string tutorialHighlight = null)
        {
            using (var e = m_Log.NewEvent("dialog_line_displayed"))
            {
                e.Param("character_name", name);
                e.Param("text_content", content);
                if (tutorialHighlight != null) e.Param("tutorial_highlight", tutorialHighlight);
                else e.Null("tutorial_highlight");
            }
        }

        private void LogClickAdvanceDialog(string name)
        {
            using(var e = m_Log.NewEvent("click_advance_dialog"))
            {
                e.Param("character_name", name);
            }
        }

        #endregion // Dialog

        #region Overarching

        private void LogShipMenuDisplayed()
        {
            using (m_Log.NewEvent("ship_menu_displayed")) { }
        }

        #region Contract

        private void LogAcceptContract(string contractId)
        /*
         "accept_contract": {
             "description": "When the player accepts a new contract.",
             "event_data": {
                "contract_id" : {
                   "type" : "str",
                   "description" : "The ID for the specific contract."
                },
                "contract_levels" : {
                   "type" : "Dict",
                   "description" : "JSON structure indicating the number of levels of each minigame, specified by the contract."
                }
             }
          }
         */
        {
            m_CurrentContract = contractId;

            // Level counts are defined per contract in its ContractAssetSet
            // (loaded by the time AcceptContract is dispatched).
            Find.State(out ContractState contractState);
            ContractAssetSet assets = contractState.ContractAssets;
            m_ContractLevels[contractId] = new Dictionary<Minigame, int>()
            {
                { Minigame.RESEARCH, 1 },
                { Minigame.DESIGN, assets != null && assets.DesignLevels != null ? assets.DesignLevels.Length : 0 },
                { Minigame.SUPPLY_CHAIN, 1 },
                { Minigame.FABRICATION, assets != null && assets.FabricationLevel != null ? 1 : 0 },
            };
            SubmitGameState();

            m_JsonBuilder.Clear();
            m_JsonBuilder.Begin();
            foreach (var minigameKvp in m_ContractLevels[contractId])
            {
                m_JsonBuilder.Field(minigameKvp.Key.ToString(), minigameKvp.Value); // value: number of levels
            }
            string levelsJson = m_JsonBuilder.End().ToString();

            using (var e = m_Log.NewEvent("accept_contract"))
            {
                e.Param("contract_id", contractId);
                e.Param("contract_levels", levelsJson);
            }
        }

        //private void LogSelectContract(string contractId)
        //{
        //    m_CurrentContract = contractId;
        //}

        private void LogOpenContractView()
        {
            using (m_Log.NewEvent("open_contract_view")) { }
        }

        private void LogStartChangeContract(string contractId)
        {
            using (var e = m_Log.NewEvent("start_change_contract"))
            {
                e.Param("contract_id", contractId);
            }
        }
        private void LogConfirmSelectContract(string contractId)
        {
            m_CurrentContract = contractId;
            SubmitGameState();

            using (var e = m_Log.NewEvent("confirm_select_contract"))
            {
                e.Param("contract_id", contractId);
            }
        }

        private void LogCancelSelectContract(string contractId)
        {
            using (var e = m_Log.NewEvent("cancel_select_contract"))
            {
                e.Param("contract_id", contractId);
            }
        }

        #endregion // Contract

        private void HandleMinigameSelect(MinigameId minigameId)
        {
            switch(minigameId)
            {
                case MinigameId.Research:
                    m_Log.NewEvent("select_research");
                    break;
                case MinigameId.Design:
                    m_Log.NewEvent("select_design");
                    break;
                case MinigameId.Supply:
                    m_Log.NewEvent("select_supply_chain");
                    break;
                case MinigameId.Fabrication:
                    m_Log.NewEvent("select_fabrication");
                    break;
                default:
                    Log.Msg("[Logging] Unrecognized minigame zone index: {0}", minigameId);
                    break;
            }
        }

        // Ensure the indices, which is different from minigame zone select
        public void HandleMinigameStart(MinigameId minigameId)
        {
            switch(minigameId)
            {
                case MinigameId.Research:
                    m_CurrentMinigame = Minigame.RESEARCH;
                    m_Log.NewEvent("start_research");
                    break;
                case MinigameId.Design:
                    m_CurrentMinigame = Minigame.DESIGN;
                    m_Log.NewEvent("start_design");
                    break;
                case MinigameId.Supply:
                    m_CurrentMinigame = Minigame.SUPPLY_CHAIN;
                    m_Log.NewEvent("start_supply_chain");
                    break;
                case MinigameId.Fabrication:
                    m_CurrentMinigame = Minigame.FABRICATION;
                    m_Log.NewEvent("start_fabrication");
                    break;
                default:
                    Log.Msg("[Logging] Unrecognized minigame zone index: {0}", minigameId);
                    break;
            }
            SubmitGameState();
        }
        public void LogExitMinigame(MinigameId minigameId)
        {
            Minigame minigame = Minigame.RESEARCH;
            switch (minigameId)
            {
                case MinigameId.Research:
                    break;
                case MinigameId.Design:
                    minigame = Minigame.DESIGN;
                    break;
                case MinigameId.Supply:
                    minigame = Minigame.SUPPLY_CHAIN;
                    break;
                case MinigameId.Fabrication:
                    minigame = Minigame.FABRICATION;
                    break;
                default:
                    Log.Msg("[Logging] Unrecognized minigame on exit: {0}", m_CurrentMinigame);
                    break;
            }

            using (var e = m_Log.NewEvent("exit_minigame")) 
            {
                e.Param("minigame", minigame.ToString());
            }
        }

        #endregion // Overarching

        #region Research

        private void LogResearchBegin()
        {
            // Construct the json for the requirements list
            Find.State(out ResearchMinigameState researchState);
            m_JsonBuilder.Clear();
            m_JsonBuilder.BeginArray();
            foreach(var req in researchState.RequiredResearchGoals)
            {
                if (req != null) m_JsonBuilder.Item(req.Label.ToString());
            }
            m_JsonBuilder.EndArray();
            StringBuilder reqJSON = m_JsonBuilder.End();
            reqJSON.Length -= 1;
            string requirements = reqJSON.ToString();

            // Construct the json for the list of initial samples
            m_JsonBuilder.Clear();
            m_JsonBuilder.BeginArray();
            foreach(var sample in researchState.AvailableMaterials)
            {
                MaterialAsset material = Find.NamedAsset<MaterialAsset>(sample);
                if (material == null) Log.Error("[Logging] unrecognized sample");
                m_JsonBuilder.Item(material.DisplayName);
            }
            m_JsonBuilder.EndArray();
            StringBuilder sampleJSON = m_JsonBuilder.End();
            sampleJSON.Length -= 1;
            string samples = sampleJSON.ToString();

            // Construct the json for the list of available chambers
            Find.State(out PlayerProgressState playerProgress);
            m_JsonBuilder.Clear();
            m_JsonBuilder.BeginArray();
            m_JsonBuilder.Item(Chamber.Battery.ToString());
            if (playerProgress.ThermalChamberUnlocked) m_JsonBuilder.Item(Chamber.Thermal.ToString());
            if (playerProgress.DopingChamberUnlocked) m_JsonBuilder.Item(Chamber.Doping.ToString());
            m_JsonBuilder.EndArray();
            StringBuilder chamberJSON = m_JsonBuilder.End();
            chamberJSON.Length -= 1;
            string chambers = chamberJSON.ToString();

            using(var e = m_Log.NewEvent("research_begin"))
            {
                e.Param("requirements", requirements);
                e.Param("initial_samples", samples);
                e.Param("available_chambers", chambers);
            }
        }

        private void LogSelectChamber(ActiveChamberKind chamber)
        {
            using (var e = m_Log.NewEvent("select_chamber"))
            {
                switch (chamber)
                {
                    case ActiveChamberKind.Voltage:
                        e.Param("chamber_id", Chamber.Battery.ToString());
                        break;
                    case ActiveChamberKind.Thermal:
                        e.Param("chamber_id", Chamber.Thermal.ToString());
                        break;
                    case ActiveChamberKind.Doping:
                        e.Param("chamber_id", Chamber.Doping.ToString());
                        break;
                    default: // None
                        Log.Error("[Logging] Unrecognized chamber is selected.");
                        break;
                }
            }
            
        }

        private Material MaterialAssetToMaterial(MaterialAsset material)
        {
            Material materialType = Material.ALUMINUM;
            switch (material.name)
            {
                case "Aluminum":
                    break;
                case "Boron":
                    materialType = Material.BORON;
                    break;
                case "Copper":
                    materialType = Material.COPPER;
                    break;
                case "Diamond":
                    materialType = Material.DIAMOND;
                    break;
                case "GalliumArsenide":
                    materialType = Material.GALLIUM_ARSENIDE;
                    break;
                case "GalliumNitride":
                    materialType = Material.GALLIUM_NITRIDE;
                    break;
                case "Germanium":
                    materialType = Material.GERMANIUM;
                    break;
                case "Gold":
                    materialType = Material.GOLD;
                    break;
                case "Magnesium":
                    materialType = Material.MAGNESIUM;
                    break;
                case "Phosphorus":
                    materialType = Material.PHOSPHORUS;
                    break;
                case "RawDiamond":
                    materialType = Material.RAW_DIAMOND;
                    break;
                case "Silicon":
                    materialType = Material.SILICON;
                    break;
                case "SiliconCarbide":
                    materialType = Material.SILICON_CARBIDE;
                    break;
                case "SiliconDioxide":
                    materialType = Material.SILICON_DIOXIDE;
                    break;
                case "Tungsten":
                    materialType = Material.TUNGSTEN;
                    break;
                default:
                    Log.Error("[Logging] Unrecognized sample: {0}", material.name);
                    break;
            }
            return materialType;
        }

        private void LogGrabSample(MaterialAsset sample)
        {
            using (var e = m_Log.NewEvent("grab_sample"))
            {
                e.Param("material_id", MaterialAssetToMaterial(sample).ToString());
            }
        }

        private void LogDropSample(MaterialAsset sample)
        {
            using (var e = m_Log.NewEvent("drop_sample"))
            {
                e.Param("material_id", MaterialAssetToMaterial(sample).ToString());
            }
        }

        private void LogPlaceSample(ActiveChamberKind activeChamber, ChamberSlotKind slot, MaterialAsset sample)
        {
            ChamberSlot chamberSlot = ChamberSlot.BatterySlot;
            switch (activeChamber)
            {
                case ActiveChamberKind.Voltage:
                    break;
                case ActiveChamberKind.Thermal:
                    chamberSlot = ChamberSlot.ThermalSlot;
                    break;
                case ActiveChamberKind.Doping:
                    chamberSlot = slot == ChamberSlotKind.Primary ? ChamberSlot.SubstrateSlot : ChamberSlot.DopantSlot;
                    break;
                default:
                    break;
            }

            using (var e = m_Log.NewEvent("place_sample"))
            {
                e.Param("slot", chamberSlot.ToString());
                e.Param("material_id", MaterialAssetToMaterial(sample).ToString());
            }
        }

        private void LogIncreaseVoltage(int voltage)
        {
            using (var e = m_Log.NewEvent("increase_voltage"))
            {
                e.Param("new_voltage", voltage);
            }
        }

        private void LogDecreaseVoltage(int voltage)
        {
            using (var e = m_Log.NewEvent("decrease_voltage"))
            {
                e.Param("new_voltage", voltage);
            }
        }

        private void LogIncreaseHeat(int heat)
        {
            using (var e = m_Log.NewEvent("increase_heat"))
            {
                e.Param("new_heat", heat);
            }
        }

        private void LogDecreaseHeat(int heat)
        {
            using (var e = m_Log.NewEvent("decrease_heat"))
            {
                e.Param("new_heat", heat);
            }
        }

        private void LogSampleDestroyed(MaterialAsset sample, string breakdownType, int breakdownValue)
        {
            using (var e = m_Log.NewEvent("sample_destroyed"))
            {
                e.Param("material_id", MaterialAssetToMaterial(sample).ToString());
                e.Param("breakdown_type", breakdownType);
                e.Param("breakdown_value", breakdownValue);
            }
        }

        private void LogSampleRejected(MaterialAsset sample, ChamberSlot slot, DopantRejection reason)
        {
            using (var e = m_Log.NewEvent("sample_rejected"))
            {
                e.Param("material_id", MaterialAssetToMaterial(sample).ToString());
                e.Param("slot", slot.ToString());
                e.Param("rejection_reason", reason.ToString());
            }
        }

        #endregion // Research

        #region Design

        private void LogDesignLevelBegin(GridStackConfig config)
        {
            // need clarification: design level is initialized when a contract is selected, but design_grid should be null when not in design minigame

            List<(int, int)> inputs = new List<(int, int)>();
            List<(int, int)> outputs = new List<(int, int)>();

            foreach (GridCellConfig cell in config.Cells)
            {
                if (cell.SubtypeLabel == InputOutputNodeTypeFlags.OUTX || cell.SubtypeLabel == InputOutputNodeTypeFlags.OUTY)
                {
                    m_outputsState.Add(cell.SubtypeLabel.ToString(), ElementState.LO);
                } 
                else if (cell.SubtypeLabel == InputOutputNodeTypeFlags.A || cell.SubtypeLabel == InputOutputNodeTypeFlags.B)
                {
                    m_outputsState.Add(cell.SubtypeLabel.ToString(), ElementState.LO);
                }

                if (cell.CellType == CellType.Input)
                {
                    inputs.Add((cell.RowIndex, cell.ColumnIndex));
                }
                else if (cell.CellType == CellType.Output)
                {
                    outputs.Add((cell.RowIndex, cell.ColumnIndex));
                }
                else if (cell.CellType != CellType.NONE || cell.TransferType != TransferType.NONE)
                {
                    Vector2Int cellPos = new Vector2Int(cell.RowIndex, cell.ColumnIndex);
                    UpdateDesignGridState(cellPos, cell.CellType.ToString());
                    UpdateDesignGridState(cellPos, cell.TransferType.ToString());
                }
            }

            m_JsonBuilder.Clear();
            string gridJson = null;

            m_JsonBuilder.Begin();
            if (m_DesignGrid.HasValue)
            {
                m_JsonBuilder.BeginArray();
                m_DesignGrid.Value.Grid.ForEach(row => row.ForEach(cell =>
                {
                    m_JsonBuilder.BeginArray();
                    foreach (var toolId in cell)
                    {
                        m_JsonBuilder.Item(toolId.ToString());
                    }
                    m_JsonBuilder.EndArray();
                }));
                m_JsonBuilder.EndArray();
                gridJson = m_JsonBuilder.End().ToString();
            }

            using (var e = m_Log.NewEvent("design_level_begin"))
            {
                e.Param("initial_board_state", gridJson);
                e.Param("inputs", IOStateDictBuilder(m_inputsState));
                e.Param("outputs", IOStateDictBuilder(m_outputsState));
            }

        }

        private string IOStateDictBuilder(Dictionary<string, ElementState> states)
        {
            m_JsonBuilder.Clear();
            m_JsonBuilder.Begin();
            foreach (var kvp in states)
            {
                m_JsonBuilder.Field(kvp.Key, kvp.Value.ToString());
            }
            return m_JsonBuilder.End().ToString();
        }

        private void LogToggleInput(InputOutputNodeTypeFlags input, FlowState newState)
        {
            using (var e = m_Log.NewEvent("toggle_input"))
            {
                e.Param("input", input.ToString());
                e.Param("new_state", ConvertFlowStateToElementState(newState).ToString());
            }
        }

        private void LogSwitchLayer(ToolbarLayer toLyaer)
        {
            using (var e = m_Log.NewEvent("switch_layer"))
            {
                switch (toLyaer)
                {
                    case ToolbarLayer.Metal:
                        e.Param("new_layer", Layer.METAL.ToString());
                        break;
                    case ToolbarLayer.Transistor:
                        e.Param("new_layer", Layer.SILICON.ToString());
                        break;
                    default:
                        Log.Error("[logging] undefined new tool layer");
                        break;
                }
            }
        }

        private void LogClearGrid()
        {
            m_Log.NewEvent("clear_grid");
        }

        private void LogSelectTool(ToolType toolType)
        {
            var toolId = ToolID.METAL; // by default
            switch(toolType)
            {
                case ToolType.None:
                    break;
                case ToolType.DrawMetal:
                    break;
                case ToolType.DrawPNodes:
                    toolId = ToolID.PTYPE;
                    break;
                case ToolType.DrawNNodes:
                    toolId = ToolID.NTYPE;
                    break;
                case ToolType.DrawVia:
                    toolId = ToolID.CONTACT;
                    break;
                case ToolType.DrawGate:
                    toolId = ToolID.GATE;
                    break;
                case ToolType.Erase:
                    LogClearGrid();
                    break;
                default:
                    throw new ArgumentException($"Unrecognized ToolbarButtonKind: {toolType}");
            }

            using (var e = m_Log.NewEvent("select_tool"))
            {
                e.Param("tool_id", toolId.ToString());
            }
        }

        private void LogFillGrid(GridCoord coordinate, ToolType tool)
        {
            var toolId = ToolID.METAL; // by default
            string toolName = "Metal";

            switch (tool)
            {
                case ToolType.Erase:
                    toolName = "Erase";
                    break;
                case ToolType.DrawMetal:
                    toolId = ToolID.METAL;
                    break;
                case ToolType.DrawPNodes:
                    toolId = ToolID.PTYPE;
                    toolName = "PTransistor";
                    break;
                case ToolType.DrawNNodes:
                    toolId = ToolID.NTYPE;
                    toolName = "NTransistor";
                    break;
                case ToolType.DrawVia:
                    toolId = ToolID.CONTACT;
                    toolName = "Via";
                    break;
                case ToolType.DrawGate:
                    toolId = ToolID.GATE;
                    toolName = "Gate";
                    break;
                default:
                    Log.Error("[Logging] Unrecognized tool.");
                    break;
            }

            UpdateDesignGridState(new Vector2Int(coordinate.Row, coordinate.Col), toolName);

            m_JsonBuilder.Clear();
            m_JsonBuilder.BeginArray();
            m_JsonBuilder.Item(coordinate.Row);
            m_JsonBuilder.Item(coordinate.Col);
            if (coordinate.Layer == 0) m_JsonBuilder.Item(Layer.METAL.ToString());
            else if (coordinate.Layer == 1) m_JsonBuilder.Item(Layer.SILICON.ToString());
            m_JsonBuilder.EndArray();
            StringBuilder coordJSON = m_JsonBuilder.End();
            coordJSON.Length -= 1;

            using (var e = m_Log.NewEvent("fill_grid"))
                {
                    e.Param("tool_id", toolId.ToString());
                    //e.Param("x", coordinate.Row);
                    //e.Param("y", coordinate.Col);
                    //e.Param("layer", coordinate.Layer.ToString());
                    e.Param("coordinates", coordJSON.ToString());
            }
        }

        private void LogRunTest(Dictionary<string, FlowState> outputs, Dictionary<string, FlowState> targetInputs)
        {
            using (var e = m_Log.NewEvent("run_test"))
            {
                e.Param("outputs", string.Join(";", outputs.Select(kvp => $"{kvp.Key}:{ConvertFlowStateToElementState(kvp.Value)}")));
                e.Param("target_inputs", string.Join(";", targetInputs.Select(kvp => $"{kvp.Key}:{ConvertFlowStateToElementState(kvp.Value)}")));
            }
        }

        private void LogTestResult(string result, int row, List<string> failedTests)
        {
            m_PendingFailedTests = failedTests;
        }

        private void TestResultHandler(ScriptThread thread, TagString line)
        {
            if (m_PendingFailedTests == null) return;
            if (thread.PeekNode()?.TriggerOrFunctionId != DesignScriptTriggers.OnSingleTestComplete) return;
            string palMsg = line.VisibleTextString;

            if (m_PendingFailedTests.Count == 0)
            {
                using (var e = m_Log.NewEvent("test_succeeded"))
                {
                    e.Param("message", palMsg);
                }
            }
            else
            {
                m_JsonBuilder.Clear();
                m_JsonBuilder.BeginArray();
                foreach (var test in m_PendingFailedTests)
                {
                    m_JsonBuilder.Item(test);
                }
                m_JsonBuilder.EndArray();
                StringBuilder failedJSON = m_JsonBuilder.End();
                failedJSON.Length -= 1;

                using (var e = m_Log.NewEvent("test_failed"))
                {
                    e.Param("message", palMsg);
                    e.Param("tests_failed", failedJSON.ToString());
                }
            }

            m_PendingFailedTests = null;
        }

        private void LogDesignComplete()
        {
            m_Log.NewEvent("design_complete");
        }

        private ElementState? ConvertFlowStateToElementState(FlowState flow)
        {
            switch (flow)
            {
                case FlowState.Empty:
                    Log.Error("[Logging] No corresponding element state: empty flow state");
                    break;
                case FlowState.Hi:
                    return ElementState.HI;
                case FlowState.Lo:
                    return ElementState.LO;
                case FlowState.Unstable:
                    Log.Error("[Logging] No corresponding element state: unstable flow state");
                    break;
                default:
                    Log.Error("[Logging] Undefined flow state");
                    break;
            }
            return null;
        }

        #endregion // Design

        #region Supply Chain



        #endregion // Supply Chain

        #region Fabrication

        private Station? SequenceStepIdToStationId(SequenceStepID sequence)
        {
            switch (sequence)
            {
                case SequenceStepID.AddStencil_Oxide:
                    return Station.FURNACE;
                case SequenceStepID.ApplyResist:
                    return Station.SPIN_COATER;
                case SequenceStepID.DrawPattern:
                    return Station.MASK_ALIGNER;
                case SequenceStepID.EtchPattern:
                    return Station.ETCHER;
                case SequenceStepID.FillStencil_Dope:
                    return Station.ION_IMPLANTER;
                case SequenceStepID.FillStencil_Sputter:
                    return Station.SPUTTERER;
                default:
                    Log.Error("[Logging] Unrecognized fabrication station");
                    return null;
            }
        }

        private Station? StationHashToStationId(StringHash32 id)
        {
            if (id == FabricationConsts.FURNACE_STATION_ID) return Station.FURNACE;
            if (id == FabricationConsts.RESIST_STATION_ID) return Station.SPIN_COATER;
            if (id == FabricationConsts.PHOTOLITHOGRAPHY_STATION_ID) return Station.MASK_ALIGNER;
            if (id == FabricationConsts.ETCH_STATION_ID) return Station.ETCHER;
            if (id == FabricationConsts.ION_STATION_ID) return Station.ION_IMPLANTER;
            if (id == FabricationConsts.SPUTTER_STATION_ID) return Station.SPUTTERER;
            if (id == FabricationConsts.DEFRAG_STATION_ID) return null;
            Log.Error("[Logging] Unrecognized station id {0}", id);
            return null;
        }

        private FabricationLayer? SequenceChunkToFabricationLayer(SequenceChunk chunk)
        {
            switch (chunk)
            {
                case SequenceChunk.P:
                    return FabricationLayer.PTYPE;
                case SequenceChunk.N:
                    return FabricationLayer.NTYPE;
                case SequenceChunk.Metal:
                    return FabricationLayer.METAL;
                default:
                    Log.Error("[Logging] Unrecognized fabrication layer");
                    return null;
            }
        }

        private void LogFabricationBegin(FabricationSequence sequence)
        {
            HashSet<FabricationLayer?> layers = new HashSet<FabricationLayer?>();

            m_JsonBuilder.Clear();
            m_JsonBuilder.BeginArray();
            foreach (var step in sequence.Steps)
            {
                m_JsonBuilder.Item(SequenceStepIdToStationId(step.StepId).ToString());
                layers.Add(SequenceChunkToFabricationLayer(step.Chunk));
            }
            m_JsonBuilder.EndArray();
            StringBuilder stationJSON = m_JsonBuilder.End();
            stationJSON.Length -= 1;
            string stations = stationJSON.ToString();

            m_JsonBuilder.Clear();
            m_JsonBuilder.BeginArray();
            foreach (var l in layers)
            {
                m_JsonBuilder.Item(l.ToString());
            }
            m_JsonBuilder.EndArray();
            StringBuilder layerJSON = m_JsonBuilder.End();
            layerJSON.Length -= 1;
            string layer = layerJSON.ToString();

            using (var e = m_Log.NewEvent("fabrication_begin"))
            {
                e.Param("station_order", stations);
                e.Param("layers", layer);
            }
        }

        private void LogGenerateWafer()
        {
            using (m_Log.NewEvent("generate_wafer")) { }
        }

        private void LogTimerStart()
        {
            Find.State(out TimeState timeState);
            using (var e = m_Log.NewEvent("timer_start"))
            {
                e.Param("current_time", TimeStateUtility.GetElapsed(timeState));
            }
        }

        private void LogTimerStop(float time)
        {
            using (var e = m_Log.NewEvent("timer_stop"))
            {
                e.Param("current_time", time);
            }
        }

        private void LogLayerStarted(FabricationLayer layer, List<FabricationAction> actions, List<bool> stationVisible)
        {

        }

        private void LogLayerCompleted(SequenceChunk chunk)
        {
            using(var e = m_Log.NewEvent("layer_completed"))
            {
                switch (chunk)
                {
                    case SequenceChunk.P:
                        e.Param("layer_id", FabricationLayer.PTYPE.ToString());
                        break;
                    case SequenceChunk.N:
                        e.Param("layer_id", FabricationLayer.NTYPE.ToString());
                        break;
                    case SequenceChunk.Metal:
                        e.Param("layer_id", FabricationLayer.METAL.ToString());
                        break;
                    default:
                        Log.Error("[Logging] Unrecognized fabrication layer.");
                        break;
                }


                }
        }

        private void LogInstructionUpdated(SequenceStepID nextStation, bool isHidden)
        {
            using (var e = m_Log.NewEvent("instruction_updated"))
            {
                e.Param("next_station", SequenceStepIdToStationId(nextStation).ToString());
                e.Param("is_hidden", false);
            }
        }

        private void LogActivateStation(SequenceStepID stationId)
        {
            using (var e = m_Log.NewEvent("activate_station"))
            {
                e.Param("station_id", SequenceStepIdToStationId(stationId).ToString());
            }
        }

        private void LogInvalidActivation(SerializedHash32 currStation, SequenceStepID stepId)
        {

            using (var e = m_Log.NewEvent("invalid_activation"))
            {
                e.Param("station_id", StationHashToStationId(currStation).ToString());
                e.Param("next_station", SequenceStepIdToStationId(stepId).ToString());
            }
        }

        private void LogStationComplete(SequenceStepID stationId, float accuracy)
        {
            using (var e = m_Log.NewEvent("station_complete"))
            {
                e.Param("station_id", SequenceStepIdToStationId(stationId).ToString());
                e.Param("accuracy", accuracy);
            }
        }

        private void LogStationFailed(SequenceStepID stationId)
        {
            using (var e = m_Log.NewEvent("station_failed"))
            {
                e.Param("station_id", SequenceStepIdToStationId(stationId).ToString());
            }
        }

        private void LogFabricationComplete()
        {
            m_CurrentMinigame = null;
            SubmitGameState();

            using (m_Log.NewEvent("fabrication_complete")) { } ;
        }

        //private void LogUseAutomation(string stationId)
        //{
        //    using (var e = m_Log.NewEvent("use_automation"))
        //    {
        //        e.Param("station_id", stationId);
        //    }
        //}

        private void LogFabricationSuccess(float accuracy, float time, int productionCycles)
        {
            using (var e = m_Log.NewEvent("fabrication_success"))
            {
                e.Param("accuracy", accuracy);
                e.Param("time", time);
                e.Param("production_cycles", productionCycles);
            }
        }

        #endregion // Fabrication

        #region Wiki

        private void LogHelperShown()
        {
            m_Log.NewEvent("helper_shown");
        }

        private void LogHideHelper()
        {
            m_Log.NewEvent("hide_helper");
        }

        private void LogShowWiki(string initialTab, string initialPage)
        {
            using (var e = m_Log.NewEvent("show_wiki"))
            {
                e.Param("initial_tab", initialTab);
                e.Param("initial_page", initialPage);
            }
        }

        private void LogHideWiki()
        {
            m_Log.NewEvent("hide_wiki");
        }

        private void LogWikiSelectTab(string tabName, string initialPage)
        {
            using (var e = m_Log.NewEvent("select_tab"))
            {
                e.Param("tab_name", tabName);
                e.Param("initial_page", initialPage);
            }
        }

        private void LogWikiSelectPage(string tabName,string pageName)
        {
            using (var e = m_Log.NewEvent("select_page"))
            {
                e.Param("tab_name", tabName);
                e.Param("page_name", pageName);
            }
        }

        private void BuildObservationLists(out string properties, out string selected)
        {
            Find.State(out PlayerProgressState progress, out HypothesisViewModelState viewModel);
            m_JsonBuilder.Clear();
            m_JsonBuilder.BeginArray();
            for (MaterialPropertyLabel label = 0; label < MaterialPropertyLabel.ConductorNaive; label++)
            {
                if (WikiContentUtility.IsMaterialPropertyVisible(label, progress))
                {
                    m_JsonBuilder.Item(label.ToString());
                }
            }
            m_JsonBuilder.EndArray();
            properties = m_JsonBuilder.End().ToString();

            m_JsonBuilder.Clear();
            m_JsonBuilder.BeginArray();
            for (int i = 0; i < viewModel.SlotCount; i++)
            {
                m_JsonBuilder.Item(viewModel.SlotLabels[i].ToString());
            }
            m_JsonBuilder.EndArray();
            selected = m_JsonBuilder.End().ToString();
        }

        private void LogWikiSelectObservationTab(string initialPage)
        {
            BuildObservationLists(out string properties, out string selected);

            using (var e = m_Log.NewEvent("select_observations_tab"))
            {
                e.Param("initial_page", initialPage);
                e.Param("available_observations", properties);
                e.Param("selected_observations", selected);
            }
        }

        private void LogWikiSelectObservationPage(string initialPage)
        {
            BuildObservationLists(out string properties, out string selected);
            using (var e = m_Log.NewEvent("select_observations_page"))
            {
                e.Param("initial_page", initialPage);
                e.Param("available_observations", properties);
                e.Param("selected_observations", selected);
            }
        }

        private void LogClickSelectObservation(bool isValid, MaterialPropertyLabel observation, MaterialAsset material, MaterialAsset substrate)
        {
            using (var e = m_Log.NewEvent("click_select_observation"))
            {
                e.Param("valid_selection", isValid);
                e.Param("observation_id", observation.ToString());
                e.Param("material_id", MaterialAssetToMaterial(material).ToString());
                e.Param("substrate_id", substrate != null ? MaterialAssetToMaterial(substrate).ToString() : "null");
            }
        }

        private void LogClickDeselectObservation(MaterialPropertyLabel observation, MaterialAsset material, MaterialAsset substrate)
        {
            using (var e = m_Log.NewEvent("click_deselect_observation"))
            {
                e.Param("observation_id", observation.ToString());
                e.Param("material_id", MaterialAssetToMaterial(material).ToString());
                e.Param("substrate_id", substrate != null ? MaterialAssetToMaterial(substrate).ToString() : "null");
            }
        }

        #endregion

        private void LogLevelMenuDisplayed()
        {
            using (m_Log.NewEvent("level_menu_displayed")) { } ;
        }

        private void LogSelectLevel(string levelId)
        {
            using (var e = m_Log.NewEvent("select_level"))
            {
                e.Param("level_id", levelId);
            }
        }

        
        #endregion // Logging
    }
}