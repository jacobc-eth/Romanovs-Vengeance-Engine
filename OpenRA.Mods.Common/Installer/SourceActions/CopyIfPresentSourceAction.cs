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
using FS = OpenRA.FileSystem.FileSystem;

namespace OpenRA.Mods.Common.Installer
{
	/// <summary>
	/// Like Copy, but skips source files that are missing or smaller than 1 KiB: optional files a digital edition
	/// may lack or ship as placeholders (e.g. some RA2 editions have 4-byte campaign movie archives).
	/// </summary>
	public class CopyIfPresentSourceAction : ISourceAction
	{
		const long MinSize = 1024;

		public void RunActionOnSource(MiniYaml actionYaml, string path, ModData modData, List<string> extracted, Action<string> updateMessage)
		{
			var sourceDir = Path.Combine(path, actionYaml.Value);
			var present = new List<MiniYamlNode>();
			foreach (var node in actionYaml.Nodes)
			{
				var sourcePath = FS.ResolveCaseInsensitivePath(Path.Combine(sourceDir, node.Value.Value));
				if (sourcePath == null || !File.Exists(sourcePath) || LocalInstallSourceResolver.FileLength(sourcePath) < MinSize)
				{
					Log.Write("install", $"Skipping {node.Value.Value}: not in {sourceDir} or a placeholder");
					continue;
				}

				present.Add(node);
			}

			if (present.Count > 0)
				new CopySourceAction().RunActionOnSource(new MiniYaml(actionYaml.Value, present), path, modData, extracted, updateMessage);
		}
	}
}
