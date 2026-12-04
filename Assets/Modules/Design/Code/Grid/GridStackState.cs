using FieldDay;
using FieldDay.SharedState;
using SpaceFab.Design.Visuals;
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using static BeauRoutine.Future;
using static SpaceFab.Logging.Logging;

namespace SpaceFab.Design
{
    public class GridStackState : SharedStateComponent, IRegistrationCallbacks
    {
        public GridStack GridStack;

        public void OnDeregister()
        {
        }

        public void OnRegister()
        {
            GridStackUtility.InitEmptyGridStack(ref GridStack, DesignConsts.NUM_GRID_COLS, DesignConsts.NUM_GRID_ROWS);
            // LoadConfig(LevelMgr.Instance.CurrLevelData.GetGridConfig());
            // Game.Events.Dispatch(GameEvents.NewGridStackCreated);
        }
    }

    public static class GridStackUtility
    {
        public static void InitEmptyGridStack(ref GridStack gridStack, int numCols, int numRows)
        {
            gridStack = new GridStack();
            gridStack.LayerDims = new Dimensions(numCols, numRows);
            gridStack.GridLayers = new GridLayer[2]
            {
                new GridLayer(DesignConsts.NUM_GRID_COLS, DesignConsts.NUM_GRID_ROWS),  // metal layer (highest)
                new GridLayer(DesignConsts.NUM_GRID_COLS, DesignConsts.NUM_GRID_ROWS)   // transistor layer (lowest)
            };
        }

        #region Loading

        public static void LoadConfig(ref GridStack gridStack, GridStackConfig config)
        {
            InitEmptyGridStack(ref gridStack, config.LayerDims.X, config.LayerDims.Y);
            for (int i = 0; i < config.Cells.Length; i++)
            {
                LoadCellConfig(ref gridStack, config.Cells[i]);
            }
            SpacefabGame.Events.Dispatch(DesignScriptTriggers.OnLevelBegin, EvtArgs.Ref(config));
        }

        public static void LoadCellConfig(ref GridStack gridStack, GridCellConfig config)
        {
            var cell = GridLayerUtility.GetCell(gridStack.GridLayers[(int)config.LayerIndex], config.ColumnIndex, config.RowIndex);
            cell.LoadCellConfig(config);
            GridLayerUtility.SetCell(gridStack.GridLayers[(int)config.LayerIndex], config.ColumnIndex, config.RowIndex, cell);
        }

        #endregion // Loading

        
        public static Vector2Int ConvertToGridSpace(Vector3 worldPos, GridStackState gridStackState, VisualGridStackState visualState)
        {
            Vector3 localPos = visualState.GridRenderer.transform.InverseTransformPoint(worldPos);

            float width = visualState.GridRenderer.bounds.size.x;
            float height = visualState.GridRenderer.bounds.size.y;

            float x = localPos.x + width * 0.5f;
            float y = localPos.y + height * 0.5f;

            int rows = gridStackState.GridStack.LayerDims.X;
            int columns = gridStackState.GridStack.LayerDims.Y;

            int gridX = Mathf.FloorToInt(x / (width / rows));
            int gridY = Mathf.FloorToInt(y / (height / columns));

            var gridPos = new Vector2Int(gridX, gridY);

            return gridPos;
        }

        #region Queries

        public static bool InBounds(GridStackState state, int x, int y)
        {
            if (x < 0 || y < 0) { return false; }
            if (x >= state.GridStack.LayerDims.X || y >= state.GridStack.LayerDims.Y) { return false; }

            return true;
        }

        public static GridCell GetCellDirect(GridStackState state, int layer, int col, int row)
        {
            return GridLayerUtility.GetCell(state.GridStack.GridLayers[layer], col, row);
        }

        public static GridCell GetCellDirect(GridStackState state, GridCoord coord)
        {
            return GridLayerUtility.GetCell(state.GridStack.GridLayers[coord.Layer], coord.Col, coord.Row);
        }

        public static void SetCellDirect(GridStackState state, int layer, int col, int row, GridCell cell)
        {
            GridLayerUtility.SetCell(state.GridStack.GridLayers[layer], col, row, cell);
        }

        public static void SetCellDirect(GridStackState state, GridCoord coord, GridCell cell)
        {
            GridLayerUtility.SetCell(state.GridStack.GridLayers[coord.Layer], coord.Col, coord.Row, cell);
        }

        public static EdgeDir DirFromToCell(Vector2Int fromPos, Vector2Int toPos)
        {
            var dif = toPos - fromPos;

            if (dif.x == 1)
            {
                return EdgeDir.EAST;
            }
            else if (dif.x == -1)
            {
                return EdgeDir.WEST;
            }
            else if (dif.y == 1)
            {
                return EdgeDir.NORTH;
            }
            else // (dif.y == 0)
            {
                return EdgeDir.SOUTH;
            }
        }

        public static void GetOffsetOfDir(EdgeDir dir, out Vector2Int gridOffset, out int layerOffset)
        {
            layerOffset = 0;
            gridOffset = Vector2Int.zero;

            switch (dir)
            {
                case EdgeDir.NORTH:
                    gridOffset.y = 1;
                    break;
                case EdgeDir.EAST:
                    gridOffset.x = 1;
                    break;
                case EdgeDir.ASCEND:
                    layerOffset = -1;
                    break;
                case EdgeDir.SOUTH:
                    gridOffset.y = -1;
                    break;
                case EdgeDir.WEST:
                    gridOffset.x = -1;
                    break;
                case EdgeDir.DESCEND:
                    layerOffset = 1;
                    break;
                default:
                    break;
            }
        }

        public static StackLayer GetOppositeLayer(StackLayer layer)
        {
            if (layer == StackLayer.Metal) { return StackLayer.Transistor; }
            else { return StackLayer.Metal; }
        }

        public static GridCell GetAdjCell(GridStackState gridState, Vector2Int gridPos, EdgeDir dir, int currLayer)
        {
            int layerOffset = 0;
            Vector2Int gridOffset = Vector2Int.zero;

            GridStackUtility.GetOffsetOfDir(dir, out gridOffset, out layerOffset);

            var adjGridPos = gridPos + gridOffset;
            var adjLayerIndex = currLayer + layerOffset;

            var adjLayer = gridState.GridStack.GridLayers[adjLayerIndex];

            GridCell adjCell = GridLayerUtility.GetCell(adjLayer, adjGridPos);

            return adjCell;
        }

        public static EdgeDir GetOppositeDir(EdgeDir original)
        {
            const int edgeDirLength = 6; // why was reflection here?
            EdgeDir opposite = (EdgeDir)(((int)original + (edgeDirLength / 2)) % edgeDirLength);
            return opposite;
        }

        #endregion // Queries

        public static void ClearGridStack(GridStackState gridStackState)
        {
            for (int i = 0; i < gridStackState.GridStack.GridLayers.Length; i++)
            {
                GridLayer gridLayer = gridStackState.GridStack.GridLayers[i];
                for (int col = 0; col < gridStackState.GridStack.LayerDims.X; col++)
                {
                    for (int row = 0; row < gridStackState.GridStack.LayerDims.Y; row++)
                    {
                        // if(gridLayer.Cells[row * gridStackState.GridStack.LayerDims.X + col].NodeEraseable && gridLayer.Cells[row * gridStackState.GridStack.LayerDims.X + col].TransferEraseable)
                        // {
                        //     GridLayerUtility.SetCell(gridLayer, col, row, new GridCell());
                        // }
                        GridCell cell = GridLayerUtility.GetCell(gridLayer, col, row);
                        if (cell.NodeEraseable)
                        {
                            cell.CellType = CellType.NONE;
                            cell.SubtypeLabel = default;
                        }

                        if (cell.TransferEraseable)
                        {
                            cell.TransferType = TransferType.NONE;
                        }

                        for (int edgeIndex = 0; edgeIndex < cell.Edges.Length; edgeIndex++)
                        {
                            if (cell.Edges[edgeIndex].Eraseable)
                            {
                                cell.Edges[edgeIndex].EdgeState = EdgeState.Disconnected;
                            }
                        }

                        // GridLayerUtility.SetCell(gridLayer, col, row, cell);
                    }
                }
            }
            SpacefabGame.Events.Dispatch(DesignScriptTriggers.OnGridCleared, EvtArgs.Box((Vector2Int.zero, "ClearAll")));
        }
    }
}