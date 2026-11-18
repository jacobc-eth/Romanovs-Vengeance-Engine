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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenRA.Mods.Common.Installer;

namespace OpenRA.Mods.Common.UtilityCommands
{
	sealed class InstallContentCommand : IUtilityCommand
	{
		string IUtilityCommand.Name => "--install-content";

		bool IUtilityCommand.ValidateArguments(string[] args) { return args.Length >= 2; }

		[Desc("PATH [PACKAGE,...]", "Install mod content from a disc or game directory without the in-game installer. " +
			"Run with the content installer mod (e.g. Mod=rv-content). Installs every package the matching source provides, " +
			"or only the comma-separated package names given.")]
		void IUtilityCommand.Run(Utility utility, string[] args)
		{
			var modData = Game.ModData = utility.ModData;
			Log.AddChannel("install", "install.log");
			var path = Path.GetFullPath(args[1]);
			var only = args.Length > 2 ? args[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet() : null;

			var content = modData.Manifest.Get<ModContent>();
			var sourceYaml = MiniYaml.Load(modData.DefaultFileSystem, content.Sources, null);
			var match = sourceYaml
				.Select(s => (s.Key, Source: new ModContent.ModSource(s.Value)))
				.FirstOrDefault(s => s.Source.Type?.Value == "Disc" || s.Source.Type?.Value == "Install"
					? InstallerUtils.IsValidSourcePath(path, s.Source)
					: false);

			if (match.Source == null)
			{
				Console.WriteLine($"No content source of {modData.Manifest.Id} matches {path}.");
				Environment.Exit(1);
			}

			Console.WriteLine($"Detected source '{match.Key}': {match.Source.Title}");
			var extracted = new List<string>();
			try
			{
				void RunSourceActions(MiniYamlNode node)
				{
					var actions = node.Value.NodeWithKeyOrDefault("Actions");
					if (actions == null)
						return;

					foreach (var actionNode in actions.Value.Nodes)
					{
						var key = actionNode.Key;
						var split = key.IndexOf('@');
						if (split != -1)
							key = key[..split];

						var action = modData.ObjectCreator.CreateObject<ISourceAction>($"{key}SourceAction");
						action.RunActionOnSource(actionNode.Value, path, modData, extracted, _ => { });
					}
				}

				var before = match.Source.Install.FirstOrDefault(x => x.Key == "BeforeInstall");
				if (before != null)
					RunSourceActions(before);

				foreach (var package in match.Source.Install.Where(x => x.Key == "ContentPackage" || x.Key.StartsWith("ContentPackage@", StringComparison.Ordinal)))
				{
					var name = package.Value.NodeWithKeyOrDefault("Name")?.Value.Value;
					if (only != null && !only.Contains(name))
						continue;

					Console.WriteLine($"Installing package '{name}'...");
					RunSourceActions(package);
				}

				var after = match.Source.Install.FirstOrDefault(x => x.Key == "AfterInstall");
				if (after != null)
					RunSourceActions(after);
			}
			catch (Exception)
			{
				foreach (var f in extracted)
					File.Delete(f);

				throw;
			}

			foreach (var f in extracted)
				Console.WriteLine($"  wrote {f}");
		}
	}
}
