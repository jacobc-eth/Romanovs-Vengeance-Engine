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

using System;
using System.IO;
using System.Linq;
using OpenRA.Mods.Common.Scripting;
using OpenRA.Mods.Common.Traits;
using OpenRA.Network;
using OpenRA.Widgets;

namespace OpenRA.Mods.Common.Widgets.Logic
{
	public class LoadIngamePlayerOrObserverUILogic : ChromeLogic
	{
		const int NextMissionDelay = 3000;

		bool loadingObserverWidgets = false;

		[ObjectCreator.UseCtor]
		public LoadIngamePlayerOrObserverUILogic(Widget widget, World world)
		{
			var ingameRoot = widget.Get("INGAME_ROOT");
			var worldRoot = ingameRoot.Get("WORLD_ROOT");
			var menuRoot = ingameRoot.Get("MENU_ROOT");
			var playerRoot = worldRoot.Get("PLAYER_ROOT");

			if (world.LocalPlayer == null)
				Game.LoadWidget(world, "OBSERVER_WIDGETS", playerRoot, []);
			else
			{
				var playerWidgets = Game.LoadWidget(world, "PLAYER_WIDGETS", playerRoot, []);
				var sidebarTicker = playerWidgets.Get<LogicTickerWidget>("SIDEBAR_TICKER");
				var objectives = world.LocalPlayer.PlayerActor.Info.TraitInfoOrDefault<MissionObjectivesInfo>();

				sidebarTicker.OnTick = () =>
				{
					// Switch to observer mode after win/loss
					if (world.LocalPlayer.WinState != WinState.Undefined && !loadingObserverWidgets)
					{
						loadingObserverWidgets = true;
						Game.RunAfterDelay(objectives?.GameOverDelay ?? 0, () =>
						{
							if (!Game.IsCurrentWorld(world))
								return;

							playerRoot.RemoveChildren();
							Game.LoadWidget(world, "OBSERVER_WIDGETS", playerRoot, []);
						});
					}
				};
			}

			Game.LoadWidget(world, "DEBUG_WIDGETS", worldRoot, []);
			Game.LoadWidget(world, "TRANSIENTS_PANEL", worldRoot, []);

			world.GameOver += () =>
			{
				Ui.CloseWindow();
				menuRoot.RemoveChildren();

				if (world.LocalPlayer != null)
				{
					var scriptContext = world.WorldActor.TraitOrDefault<LuaScript>();
					var missionData = world.WorldActor.Info.TraitInfoOrDefault<MissionDataInfo>();
					if (missionData != null && !(scriptContext != null && scriptContext.FatalErrorOccurred))
					{
						var won = world.LocalPlayer.WinState == WinState.Won;
						var next = won ? FindNextMission(world, missionData.NextMission) : null;
						if (next != null)
						{
							// Campaign: win video, then the next mission's intro, then start it, like the original.
							var nextData = next.WorldActorInfo?.TraitInfoOrDefault<MissionDataInfo>();
							void Start() => StartNextMission(world, next);
							void Intro() => PlayVideo(world, nextData?.StartVideo, Start);
							// A short pause first so "Mission accomplished" is heard; skipped if the player leaves.
							Game.RunAfterDelay(NextMissionDelay, () =>
							{
								if (Game.IsCurrentWorld(world))
									PlayVideo(world, missionData.WinVideo, Intro);
							});
							return;
						}

						var video = won ? missionData.WinVideo : missionData.LossVideo;
						if (!string.IsNullOrEmpty(video))
							Media.PlayFMVFullscreen(world, video, () => { });
					}
				}

				var optionsButton = playerRoot.GetOrNull<MenuButtonWidget>("OPTIONS_BUTTON");
				if (optionsButton != null)
					Sync.RunUnsynced(world, optionsButton.OnClick);
			};
		}

		static void PlayVideo(World world, string video, Action then)
		{
			if (string.IsNullOrEmpty(video) || !Game.ModData.DefaultFileSystem.Exists(video))
				then();
			else
				Media.PlayFMVFullscreen(world, video, then);
		}

		/// <summary>The available map for a NextMission value (folder name or UID), single player only.</summary>
		static MapPreview FindNextMission(World world, string next)
		{
			if (string.IsNullOrEmpty(next) || world.LobbyInfo.NonBotClients.Count() != 1 || world.IsReplay)
				return null;

			return Game.ModData.MapCache.FirstOrDefault(m => m.Status == MapStatus.Available && m.Visibility.HasFlag(MapVisibility.MissionSelector)
				&& (m.Uid == next || (m.Path != null && Path.GetFileName(m.Path.TrimEnd('/', '\\')) == next)));
		}

		static void StartNextMission(World world, MapPreview next)
		{
			// Carry over the options the player chose (e.g. difficulty) where the next mission has them.
			var orders = world.LobbyInfo.GlobalSettings.LobbyOptions
				.Where(o => !o.Value.IsLocked)
				.Select(o => Order.Command($"option {o.Key} {o.Value.Value}"))
				.Append(Order.Command($"state {Session.ClientState.Ready}"))
				.ToList();

			Game.RunAfterTick(() =>
			{
				Game.Disconnect();
				Ui.ResetAll();
				Game.CreateAndStartLocalServer(next.Uid, orders);
			});
		}
	}
}
