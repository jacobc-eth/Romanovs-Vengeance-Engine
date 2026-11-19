#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	[TraitLocation(SystemActors.World)]
	public class ElevatedBridgeLayerInfo : TraitInfo, ILobbyCustomRulesIgnore, ICustomMovementLayerInfo
	{
		[Desc("Terrain type used by cells outside any elevated bridge footprint.")]
		public readonly string ImpassableTerrainType = "Impassable";

		public override object Create(ActorInitializer init) { return new ElevatedBridgeLayer(init.Self, this); }
	}

	// Mostly a copy of TerrainTunnelLayer. Bridge cells can be collapsed and restored at runtime by
	// ElevatedBridgeSegment actors (destructible/repairable bridges); static bridges never change.
	public class ElevatedBridgeLayer : ICustomMovementLayer, IWorldLoaded
	{
		readonly Map map;
		readonly World world;
		readonly CellLayer<WPos> cellCenters;
		readonly CellLayer<byte> terrainIndices;
		readonly CellLayer<byte> bridgeTerrainIndices;
		readonly CellLayer<bool> collapsed;
		readonly byte impassableIndex;
		readonly HashSet<CPos> ends = [];
		bool enabled;
		bool loaded;

		public ElevatedBridgeLayer(Actor self, ElevatedBridgeLayerInfo info)
		{
			world = self.World;
			map = self.World.Map;
			cellCenters = new CellLayer<WPos>(map);
			terrainIndices = new CellLayer<byte>(map);
			impassableIndex = map.Rules.TerrainInfo.GetTerrainIndex(info.ImpassableTerrainType);
			terrainIndices.Clear(impassableIndex);
			bridgeTerrainIndices = new CellLayer<byte>(map);
			bridgeTerrainIndices.Clear(impassableIndex);
			collapsed = new CellLayer<bool>(map);
		}

		/// <summary>Makes a bridge cell impassable (collapsed) or passable again. Units can't enter collapsed
		/// cells; the caller is responsible for anything already standing there.</summary>
		public void SetCellCollapsed(CPos cell, bool value)
		{
			var uv = cell.ToMPos(map);
			if (!collapsed.Contains(uv) || collapsed[uv] == value)
				return;

			collapsed[uv] = value;
			terrainIndices[uv] = value ? impassableIndex : bridgeTerrainIndices[uv];

			// Before WorldLoaded the locomotors haven't built their cost tables yet; they will read this state.
			if (!loaded)
				return;

			var layerCell = new CPos(cell.X, cell.Y, CustomMovementLayerType.ElevatedBridge);
			foreach (var locomotor in world.WorldActor.TraitsImplementing<Locomotor>())
				locomotor.UpdateCustomLayerCell(layerCell);
		}

		public void WorldLoaded(World world, WorldRenderer wr)
		{
			var cellHeight = world.Map.CellHeightStep.Length;
			loaded = true;
			foreach (var tti in world.WorldActor.Info.TraitInfos<ElevatedBridgePlaceholderInfo>())
			{
				enabled = true;

				var terrain = map.Rules.TerrainInfo.GetTerrainIndex(tti.TerrainType);
				foreach (var c in tti.BridgeCells())
				{
					var uv = c.ToMPos(map);
					if (!terrainIndices.Contains(uv))
						continue;

					bridgeTerrainIndices[uv] = terrain;
					terrainIndices[uv] = collapsed[uv] ? impassableIndex : terrain;

					var pos = map.CenterOfCell(c);
					cellCenters[uv] = pos - new WVec(0, 0, pos.Z - cellHeight * tti.Height);
				}

				var end = tti.EndCells();
				foreach (var c in end)
				{
					// Need to explicitly set both default and tunnel layers, otherwise the .Contains check will fail
					ends.Add(new CPos(c.X, c.Y, 0));
					ends.Add(new CPos(c.X, c.Y, CustomMovementLayerType.ElevatedBridge));
				}
			}
		}

		bool ICustomMovementLayer.EnabledForLocomotor(LocomotorInfo li) { return enabled; }
		byte ICustomMovementLayer.Index => CustomMovementLayerType.ElevatedBridge;
		bool ICustomMovementLayer.InteractsWithDefaultLayer => true;
		bool ICustomMovementLayer.ReturnToGroundLayerOnIdle => false;

		WPos ICustomMovementLayer.CenterOfCell(CPos cell)
		{
			return cellCenters[cell];
		}

		short ICustomMovementLayer.EntryMovementCost(LocomotorInfo li, CPos cell)
		{
			return ends.Contains(cell) ? (short)0 : PathGraph.MovementCostForUnreachableCell;
		}

		short ICustomMovementLayer.ExitMovementCost(LocomotorInfo li, CPos cell)
		{
			return ends.Contains(cell) ? (short)0 : PathGraph.MovementCostForUnreachableCell;
		}

		byte ICustomMovementLayer.GetTerrainIndex(CPos cell)
		{
			return terrainIndices[cell];
		}
	}
}
