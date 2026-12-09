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
using OpenRA.Mods.Common.FileSystem;
using OpenRA.Mods.Common.Installer;

namespace OpenRA.Mods.Common.UtilityCommands
{
	sealed class InstallContentCommand : IUtilityCommand
	{
		string IUtilityCommand.Name => "--install-content";

		bool IUtilityCommand.ValidateArguments(string[] args) { return args.Length >= 2; }

		[Desc("auto|PATH [PACKAGE,...]", "Install mod content without the in-game installer. `auto` searches every place the " +
			"content installer knows (discs, Steam, local installs incl. Wine/Proton prefixes); PATH uses a disc or game folder. " +
			"Works from the game mod or its content installer mod. Installs every package the matching source(s) provide, or only " +
			"the comma-separated package names given. Exit status: 0 if all required content is installed afterwards, else 2.")]
		void IUtilityCommand.Run(Utility utility, string[] args)
		{
			var modData = utility.ModData;

			// The game mod (e.g. what an AppImage's --utility runs) keeps its content definitions in its content installer mod.
			if (!modData.Manifest.Contains<ModContent>() && modData.FileSystemLoader is ContentInstallerFileSystemLoader cifs
					&& utility.Mods.TryGetValue(cifs.ContentInstallerMod, out var installerManifest))
				modData = new ModData(installerManifest, utility.Mods);

			Game.ModData = modData;
			Log.AddChannel("install", "install.log");
			var auto = args[1] == "auto";
			var path = auto ? null : Path.GetFullPath(args[1]);
			var only = args.Length > 2 ? args[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet() : null;

			var content = modData.Manifest.Get<ModContent>();
			ModContent.ModPackage Package(string identifier) => content.Packages.Values.FirstOrDefault(p => p.Identifier == identifier);
			var sourceYaml = MiniYaml.Load(modData.DefaultFileSystem, content.Sources, null);
			var sources = sourceYaml.Select(s => (s.Key, Source: new ModContent.ModSource(s.Value))).ToList();

			// Nothing to do: skip the (possibly slow) search.
			if (auto && content.Packages.Values.All(p => p.IsInstalled()))
			{
				Console.WriteLine("All content is already installed.");
				foreach (var package in content.Packages.Values)
					Console.WriteLine($"  [x] {package.Identifier}{(package.Required ? " (required)" : "")}");

				return;
			}

			// Several sources can match (e.g. a disc-wide source and a source for one disc of a set that adds that
			// disc's own packages), so run every match; a package is installed only once.
			var matches = new List<(string Key, ModContent.ModSource Source, string Path)>();
			foreach (var (key, source) in sources)
			{
				var type = source.Type?.Value;
				string found = null;
				if (auto)
				{
					try
					{
						found = modData.ObjectCreator.CreateObject<ISourceResolver>($"{type}SourceResolver").FindSourcePath(source);
					}
					catch (Exception e)
					{
						Log.Write("install", $"Source {key} ({type}): {e.Message}");
					}
				}
				else if (type == "LocalInstall")
					found = LocalInstallSourceResolver.IsValidSourcePath(path, source) ? path : null;
				else if (source.IDFiles != null && InstallerUtils.IsValidSourcePath(path, source))
					found = path;

				if (found != null)
					matches.Add((key, source, found));
			}

			Console.WriteLine(matches.Count == 0
				? auto ? "No game files found on this computer." : $"No game files recognised in {path}."
				: "Found: " + string.Join("; ", matches.Select(m => $"{m.Source.Title} ({m.Path})")));

			var extracted = new List<string>();
			var installed = new HashSet<string>();
			try
			{
				foreach (var match in matches)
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
							action.RunActionOnSource(actionNode.Value, match.Path, modData, extracted, _ => { });
						}
					}

					var packages = match.Source.Install
						.Where(x => x.Key == "ContentPackage" || x.Key.StartsWith("ContentPackage@", StringComparison.Ordinal))
						.Select(p => (Node: p, Name: p.Value.NodeWithKeyOrDefault("Name")?.Value.Value))
						.Where(p => (only == null || only.Contains(p.Name)) && !installed.Contains(p.Name)
							&& Package(p.Name)?.IsInstalled() != true)
						.ToList();

					if (packages.Count == 0)
						continue;

					var before = match.Source.Install.FirstOrDefault(x => x.Key == "BeforeInstall");
					if (before != null)
						RunSourceActions(before);

					foreach (var package in packages)
					{
						RunSourceActions(package.Node);
						// Optional files may be skipped (CopyIfPresent): report only what is really there now.
						if (Package(package.Name)?.IsInstalled() != false)
						{
							Console.WriteLine($"Installed {package.Name} from {match.Key}");
							installed.Add(package.Name);
						}
					}

					var after = match.Source.Install.FirstOrDefault(x => x.Key == "AfterInstall");
					if (after != null)
						RunSourceActions(after);
				}
			}
			catch (Exception)
			{
				foreach (var f in extracted)
					File.Delete(f);

				throw;
			}

			// What the game has now.
			var missingRequired = false;
			foreach (var package in content.Packages.Values)
			{
				var ok = package.IsInstalled();
				missingRequired |= package.Required && !ok;
				Console.WriteLine($"  [{(ok ? "x" : " ")}] {package.Identifier}{(package.Required ? " (required)" : "")}");
			}

			if (missingRequired)
				Environment.Exit(2);
		}
	}
}
