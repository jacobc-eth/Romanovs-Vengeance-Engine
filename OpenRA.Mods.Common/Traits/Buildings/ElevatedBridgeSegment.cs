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

using System.Linq;
using OpenRA.GameRules;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	[Desc("A destructible section of an elevated bridge defined by an ElevatedBridgePlaceholder.",
		"While this actor is in the world the bridge-layer cells it spans are passable; when it is removed they collapse",
		"(units on them are killed). Works with BridgeHut for repair/demolition; use SpawnActorOnDeath with a",
		"BridgePlaceholder actor (ReplaceWithActor pointing back here) for the destroyed state.")]
	sealed class ElevatedBridgeSegmentInfo : TraitInfo, IRulesetLoaded, Requires<BuildingInfo>, Requires<IHealthInfo>
	{
		public readonly string Type = "GroundLevelBridge";

		[Desc("Offsets of the neighbouring segments, used by BridgeHut to find the whole bridge.")]
		public readonly CVec[] NeighbourOffsets = [];

		[FieldLoader.Require]
		[Desc("Bridge-layer cells spanned by this section, relative to its location.")]
		public readonly CVec[] Cells = [];

		[WeaponReference]
		[Desc("The name of the weapon to use when demolishing the bridge")]
		public readonly string DemolishWeapon = "Demolish";

		public WeaponInfo DemolishWeaponInfo { get; private set; }

		[Desc("Types of damage dealt to units on the section when it collapses.")]
		public readonly BitSet<DamageType> DamageTypes = default;

		public void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			var weaponToLower = (DemolishWeapon ?? string.Empty).ToLowerInvariant();
			if (!rules.Weapons.TryGetValue(weaponToLower, out var weapon))
				throw new YamlException($"Weapons Ruleset does not contain an entry '{weaponToLower}'");

			DemolishWeaponInfo = weapon;
		}

		public override object Create(ActorInitializer init) { return new ElevatedBridgeSegment(init.Self, this); }
	}

	sealed class ElevatedBridgeSegment : IBridgeSegment, INotifyAddedToWorld, INotifyRemovedFromWorld
	{
		public readonly ElevatedBridgeSegmentInfo Info;
		readonly Actor self;
		readonly BridgeLayer bridgeLayer;
		readonly ElevatedBridgeLayer elevatedLayer;
		readonly IHealth health;

		public ElevatedBridgeSegment(Actor self, ElevatedBridgeSegmentInfo info)
		{
			Info = info;
			this.self = self;
			health = self.Trait<IHealth>();
			bridgeLayer = self.World.WorldActor.Trait<BridgeLayer>();
			elevatedLayer = self.World.WorldActor.Trait<ElevatedBridgeLayer>();
		}

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			bridgeLayer.Add(self);
			foreach (var c in Info.Cells)
				elevatedLayer.SetCellCollapsed(self.Location + c, false);
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			bridgeLayer.Remove(self);
			foreach (var c in Info.Cells)
			{
				var cell = self.Location + c;
				elevatedLayer.SetCellCollapsed(cell, true);

				var layerCell = new CPos(cell.X, cell.Y, CustomMovementLayerType.ElevatedBridge);
				foreach (var a in self.World.ActorMap.GetActorsAt(layerCell).ToList())
					if (!a.IsDead && a.Info.HasTraitInfo<IPositionableInfo>())
						a.Kill(self, Info.DamageTypes);
			}
		}

		void IBridgeSegment.Repair(Actor repairer)
		{
			health.InflictDamage(self, repairer, new Damage(-health.MaxHP), true);
		}

		void IBridgeSegment.Demolish(Actor saboteur, BitSet<DamageType> damageTypes)
		{
			self.World.AddFrameEndTask(w =>
			{
				if (self.IsDead)
					return;

				Info.DemolishWeaponInfo.Impact(Target.FromPos(self.CenterPosition), saboteur);
				self.Kill(saboteur, damageTypes);
			});
		}

		string IBridgeSegment.Type => Info.Type;
		DamageState IBridgeSegment.DamageState => self.GetDamageState();
		bool IBridgeSegment.Valid => self.IsInWorld;
		CVec[] IBridgeSegment.NeighbourOffsets => Info.NeighbourOffsets;
		CPos IBridgeSegment.Location => self.Location;
	}
}
