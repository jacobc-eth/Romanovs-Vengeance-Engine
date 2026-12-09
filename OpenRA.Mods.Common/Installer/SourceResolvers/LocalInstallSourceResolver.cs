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

namespace OpenRA.Mods.Common.Installer
{
	/// <summary>
	/// Finds an installed copy of a game by searching the places where games end up on a desktop, instead of
	/// a registry key or Steam app id: Steam libraries (including Proton prefixes), Wine prefixes (plain Wine,
	/// Lutris, Bottles, Heroic, PlayOnLinux: EA App/Origin/The First Decade installs on Linux), mounted drives
	/// and ~/Games. A user can also point it at any folder with an environment variable or a hint file.
	///
	///   Type: LocalInstall
	///       Files: ra2.mix, language.mix        # all must be present (case-insensitive) and larger than MinSize
	///       MinSize: 1024                         # rejects the placeholder files some digital editions ship
	///       HintVariable: OPENRA2_GAME_DIR        # optional
	///       HintFile: ra2-game-dir                # optional, in the support dir; first line = folder
	/// </summary>
	public class LocalInstallSourceResolver : ISourceResolver
	{
		const int MaxDepth = 8;
		const int MaxDirectories = 40000;

		static readonly object CacheLock = new();
		static readonly Dictionary<string, (DateTime Time, string Path)> Cache = [];

		public string FindSourcePath(ModContent.ModSource source)
		{
			var files = RequiredFiles(source);
			if (files.Length == 0)
				return null;

			var key = string.Join(",", files);
			lock (CacheLock)
				if (Cache.TryGetValue(key, out var cached) && cached.Path != null
						&& DateTime.UtcNow - cached.Time < TimeSpan.FromSeconds(30) && IsValidSourcePath(cached.Path, source))
					return cached.Path;

			string found = null;
			foreach (var hint in HintFolders(source))
			{
				if (IsValidSourcePath(hint, source))
				{
					found = hint;
					break;
				}

				// A hint may point at a parent folder (e.g. a Wine prefix or a drive).
				found = Search([hint], source, MaxDepth);
				if (found != null)
					break;
			}

			found ??= Search(CandidateRoots(), source, MaxDepth);

			lock (CacheLock)
				Cache[key] = (DateTime.UtcNow, found);

			if (found != null)
				Log.Write("install", $"LocalInstall: found {source.Title} in {found}");

			return found;
		}

		public Availability GetAvailability()
		{
			return Availability.DigitalInstall;
		}

		/// <summary>Whether `path` holds the source's files (and passes its IDFiles, if any).</summary>
		public static bool IsValidSourcePath(string path, ModContent.ModSource source)
		{
			if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
				return false;

			var minSize = MinSize(source);
			foreach (var file in RequiredFiles(source))
			{
				var resolved = ResolvePath(Path.Combine(path, file));
				if (resolved == null || !File.Exists(resolved) || FileLength(resolved) < minSize)
					return false;
			}

			return InstallerUtils.IsValidSourcePath(path, source);
		}

		/// <summary>Size of a file, following symbolic links (FileInfo.Length is the link's own size).</summary>
		public static long FileLength(string path)
		{
			var info = new FileInfo(path);
			if (info.LinkTarget != null && info.ResolveLinkTarget(true) is FileInfo target)
				info = target;

			return info.Exists ? info.Length : 0;
		}

		static string ResolvePath(string path)
		{
			try
			{
				return OpenRA.FileSystem.FileSystem.ResolveCaseInsensitivePath(path);
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				return null;
			}
		}

		static string[] RequiredFiles(ModContent.ModSource source)
		{
			var value = source.Type?.NodeWithKeyOrDefault("Files")?.Value.Value;
			return string.IsNullOrEmpty(value) ? [] :
				value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		}

		static long MinSize(ModContent.ModSource source)
		{
			var value = source.Type?.NodeWithKeyOrDefault("MinSize")?.Value.Value;
			return long.TryParse(value, out var v) ? v : 1024;
		}

		static IEnumerable<string> HintFolders(ModContent.ModSource source)
		{
			var variable = source.Type?.NodeWithKeyOrDefault("HintVariable")?.Value.Value;
			if (!string.IsNullOrEmpty(variable))
			{
				var value = Environment.GetEnvironmentVariable(variable);
				if (!string.IsNullOrWhiteSpace(value))
					yield return ExpandHome(value.Trim());
			}

			var hintFile = source.Type?.NodeWithKeyOrDefault("HintFile")?.Value.Value;
			if (!string.IsNullOrEmpty(hintFile))
			{
				var path = Path.Combine(Platform.SupportDir, hintFile);
				string line = null;
				try
				{
					if (File.Exists(path))
						line = File.ReadLines(path).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim();
				}
				catch (IOException)
				{
				}

				if (line != null)
					yield return ExpandHome(line);
			}
		}

		static string ExpandHome(string path)
		{
			var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			return path == "~" ? home : path.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(home, path[2..]) : path;
		}

		/// <summary>Folders to search, most likely first. Each is searched up to MaxDepth levels.</summary>
		static IEnumerable<string> CandidateRoots()
		{
			var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			var roots = new List<string>();
			void Add(string p)
			{
				if (!string.IsNullOrEmpty(p) && !roots.Contains(p))
					roots.Add(p);
			}

			// Steam libraries: native games in steamapps/common, and Proton prefixes in steamapps/compatdata
			// (e.g. the EA App added to Steam as a non-Steam game).
			foreach (var steam in new[]
			{
				Path.Combine(home, ".steam", "root"),
				Path.Combine(home, ".steam", "steam"),
				Path.Combine(home, ".local", "share", "Steam"),
				Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
				Path.Combine(home, "Library", "Application Support", "Steam"),
			})
			{
				if (!Directory.Exists(steam))
					continue;

				foreach (var library in SteamLibraries(steam))
				{
					Add(Path.Combine(library, "steamapps", "common"));
					Add(Path.Combine(library, "steamapps", "compatdata"));
				}
			}

			// Wine prefixes and game managers.
			Add(Path.Combine(home, ".wine", "drive_c"));
			Add(Path.Combine(home, "Games"));
			Add(Path.Combine(home, ".local", "share", "lutris"));
			Add(Path.Combine(home, ".local", "share", "wineprefixes"));
			Add(Path.Combine(home, ".local", "share", "bottles", "bottles"));
			Add(Path.Combine(home, ".var", "app", "com.usebottles.bottles", "data", "bottles", "bottles"));
			Add(Path.Combine(home, ".var", "app", "net.lutris.Lutris", "data", "lutris"));
			Add(Path.Combine(home, ".var", "app", "com.heroicgameslauncher.hgl", "config", "heroic"));
			Add(Path.Combine(home, ".PlayOnLinux", "wineprefix"));
			Add(Path.Combine(home, ".cxoffice"));

			// Copies a user made by hand, and Windows installs.
			Add(Path.Combine(home, "Downloads"));
			Add(Path.Combine(home, "Desktop"));
			if (Platform.CurrentPlatform == PlatformType.Windows)
			{
				Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
				Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
			}

			// Mounted drives (e.g. a Windows partition with the game installed).
			var user = Environment.UserName;
			foreach (var mounts in new[] { $"/run/media/{user}", $"/media/{user}", "/media", "/mnt" })
				if (Directory.Exists(mounts))
					foreach (var d in SafeDirectories(mounts))
						Add(d);

			return roots.Where(Directory.Exists);
		}

		static IEnumerable<string> SteamLibraries(string steamRoot)
		{
			yield return steamRoot;
			var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
			if (!File.Exists(vdf))
				yield break;

			string[] lines;
			try
			{
				lines = File.ReadAllLines(vdf);
			}
			catch (IOException)
			{
				yield break;
			}

			foreach (var line in lines)
			{
				var parts = line.Trim().Split('"', StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length >= 3 && parts[0] == "path")
					yield return parts[^1].Replace(@"\\", @"\");
			}
		}

		static string[] SafeDirectories(string path)
		{
			try
			{
				return Directory.GetDirectories(path);
			}
			catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
			{
				return [];
			}
		}

		// Directories that never hold a game install but can be huge.
		static readonly HashSet<string> SkippedNames = new(StringComparer.OrdinalIgnoreCase)
		{
			"windows", "proc", "sys", "dev", "node_modules", "shadercache", "temp", "tmp", "$recycle.bin",
			"system volume information", "programdata", "appdata", "users", "dosdevices", "proton", "shared",
		"depotcache", "downloading", "workshop", "music", "pictures", "videos", "photos",
		};

		static string Search(IEnumerable<string> roots, ModContent.ModSource source, int maxDepth)
		{
			var first = RequiredFiles(source)[0];
			var visited = 0;
			var watch = System.Diagnostics.Stopwatch.StartNew();
			var queue = new Queue<(string Path, int Depth)>(roots.Select(r => (r, 0)));
			var seen = new HashSet<string>();
			while (queue.Count > 0 && visited < MaxDirectories)
			{
				var (dir, depth) = queue.Dequeue();
				string real;
				try
				{
					real = new DirectoryInfo(dir).ResolveLinkTarget(true)?.FullName ?? Path.GetFullPath(dir);
				}
				catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
				{
					continue;
				}

				if (!seen.Add(real))
					continue;

				visited++;
				if (ResolvePath(Path.Combine(dir, first)) is string f && File.Exists(f)
						&& IsValidSourcePath(dir, source))
					return dir;

				if (depth >= maxDepth)
					continue;

				foreach (var sub in SafeDirectories(dir))
				{
					var name = Path.GetFileName(sub);
					if (name.StartsWith('.') || SkippedNames.Contains(name))
						continue;

					// Don't follow directory links below a root: Wine's dosdevices (z: is /) and the users' folders
					// link back into the whole file system.
					try
					{
						if (new DirectoryInfo(sub).LinkTarget != null)
							continue;
					}
					catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
					{
						continue;
					}

					queue.Enqueue((sub, depth + 1));
				}
			}

			Log.Write("install", $"LocalInstall: searched {visited} folders in {watch.ElapsedMilliseconds} ms");
			return null;
		}
	}
}
