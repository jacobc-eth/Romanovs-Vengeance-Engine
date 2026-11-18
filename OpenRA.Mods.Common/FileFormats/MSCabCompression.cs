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
using ICSharpCode.SharpZipLib.Zip.Compression;
using ICSharpCode.SharpZipLib.Zip.Compression.Streams;

namespace OpenRA.Mods.Common.FileFormats
{
	/// <summary>
	/// Reads MSZIP-compressed Microsoft cabinets, including multi-volume cabinet sets
	/// (e.g. Yuri's Revenge Install/Game1.cab..Game6.cab) where folders, files and even single
	/// data blocks continue from one cabinet into the next.
	/// </summary>
	public sealed class MSCabCompression : IDisposable
	{
		const ushort FlagPrevCabinet = 0x1;
		const ushort FlagNextCabinet = 0x2;
		const ushort FlagReservePresent = 0x4;
		const ushort ContinuedFromPrev = 0xFFFD;
		const ushort ContinuedToNext = 0xFFFE;
		const ushort ContinuedPrevAndNext = 0xFFFF;

		// Part of a (logical) folder stored in one cabinet.
		sealed class FolderSegment
		{
			public Stream Stream;
			public uint BlockOffset;
			public ushort BlockCount;
			public byte DataReserve;
		}

		sealed class CabFile
		{
			public string FileName;
			public uint DecompressedLength;
			public uint DecompressedOffset;
			public List<FolderSegment> Folder;
		}

		readonly List<Stream> ownedStreams = [];
		readonly List<CabFile> files = [];

		/// <summary>Open a single, self-contained cabinet.</summary>
		public MSCabCompression(Stream stream)
			: this(stream, null) { }

		/// <summary>
		/// Open a cabinet; if it is the first of a set, <paramref name="openNextCabinet"/> is called with the
		/// file name of each following cabinet. Streams it returns are owned (and disposed) by this instance.
		/// </summary>
		public MSCabCompression(Stream stream, Func<string, Stream> openNextCabinet)
		{
			List<FolderSegment> carriedFolder = null;
			var current = stream;
			while (current != null)
			{
				var nextName = ReadCabinet(current, ref carriedFolder);
				if (nextName == null)
					break;

				if (openNextCabinet == null)
					throw new InvalidDataException($"Cabinet continues in '{nextName}', but no way to open further cabinets was given.");

				current = openNextCabinet(nextName);
				ownedStreams.Add(current);
			}
		}

		// Reads one cabinet's headers. Returns the next cabinet's file name, or null if this is the last one.
		string ReadCabinet(Stream stream, ref List<FolderSegment> carriedFolder)
		{
			var signature = stream.ReadASCII(4);
			if (signature != "MSCF")
				throw new InvalidDataException("Not a Microsoft CAB package!");

			stream.Position += 12;
			var filesOffset = stream.ReadUInt32();
			stream.Position += 6;
			var folderCount = stream.ReadUInt16();
			var fileCount = stream.ReadUInt16();
			var flags = stream.ReadUInt16();
			stream.Position += 4; // setID, iCabinet

			byte folderReserve = 0, dataReserve = 0;
			if ((flags & FlagReservePresent) != 0)
			{
				var headerReserve = stream.ReadUInt16();
				folderReserve = stream.ReadUInt8();
				dataReserve = stream.ReadUInt8();
				stream.Position += headerReserve;
			}

			if ((flags & FlagPrevCabinet) != 0)
			{
				stream.ReadASCIIZ(); // previous cabinet name
				stream.ReadASCIIZ(); // previous disk name
			}

			string nextCabinet = null;
			if ((flags & FlagNextCabinet) != 0)
			{
				nextCabinet = stream.ReadASCIIZ();
				stream.ReadASCIIZ(); // next disk name
			}

			// Physical folders in this cabinet. The first one continues the previous cabinet's last
			// folder when that folder was marked as continuing.
			var folders = new List<FolderSegment>[folderCount];
			for (var i = 0; i < folderCount; i++)
			{
				var segment = new FolderSegment
				{
					Stream = stream,
					BlockOffset = stream.ReadUInt32(),
					BlockCount = stream.ReadUInt16(),
					DataReserve = dataReserve
				};

				if (stream.ReadUInt16() != 1)
					throw new InvalidDataException("Compression type is not supported");

				stream.Position += folderReserve;

				if (i == 0 && carriedFolder != null)
				{
					carriedFolder.Add(segment);
					folders[i] = carriedFolder;
				}
				else
					folders[i] = [segment];
			}

			carriedFolder = null;
			stream.Seek(filesOffset, SeekOrigin.Begin);
			for (var i = 0; i < fileCount; i++)
			{
				var length = stream.ReadUInt32();
				var offset = stream.ReadUInt32();
				var folderIndex = stream.ReadUInt16();
				stream.Position += 6;
				var name = stream.ReadASCIIZ();

				List<FolderSegment> folder;
				if (folderIndex == ContinuedFromPrev)
					folder = folders[0];
				else if (folderIndex == ContinuedToNext || folderIndex == ContinuedPrevAndNext)
				{
					folder = folders[folderCount - 1];
					carriedFolder = folder;
				}
				else
					folder = folders[folderIndex];

				// A continued file is listed in every cabinet it spans; keep the first entry.
				if (!files.Any(f => f.FileName == name))
					files.Add(new CabFile { FileName = name, DecompressedLength = length, DecompressedOffset = offset, Folder = folder });
			}

			return nextCabinet;
		}

		public void ExtractFile(string filename, Stream output, Action<int> onProgress = null)
		{
			var file = files.FirstOrDefault(f => f.FileName == filename)
				?? throw new FileNotFoundException(filename);

			var inflater = new Inflater(true);
			var buffer = new byte[4096];
			long decompressedBytes = 0;
			var fileStart = (long)file.DecompressedOffset;
			var fileEnd = fileStart + file.DecompressedLength;
			byte[] pending = null;

			foreach (var segment in file.Folder)
			{
				var stream = segment.Stream;
				stream.Seek(segment.BlockOffset, SeekOrigin.Begin);
				for (var i = 0; i < segment.BlockCount; i++)
				{
					if (decompressedBytes >= fileEnd)
						return;

					if (file.DecompressedLength > 0)
						onProgress?.Invoke((int)(100 * Math.Max(0, decompressedBytes - fileStart) / file.DecompressedLength));

					stream.Position += 4; // checksum (ignored)
					var compressedLength = stream.ReadUInt16();
					var uncompressedLength = stream.ReadUInt16();
					stream.Position += segment.DataReserve;
					var data = stream.ReadBytes(compressedLength);

					// A block split across cabinets: the first part has an uncompressed length of 0 and
					// continues at the start of the next cabinet's first folder.
					if (pending != null)
					{
						data = [.. pending, .. data];
						pending = null;
					}

					if (uncompressedLength == 0)
					{
						pending = data;
						continue;
					}

					// Skip the "CK" MSZIP block signature.
					using (var batch = new MemoryStream(data, 2, data.Length - 2))
					using (var inflaterStream = new InflaterInputStream(batch, inflater))
					{
						int n;
						while ((n = inflaterStream.Read(buffer, 0, buffer.Length)) > 0)
						{
							// Copy the part of this output chunk that lies inside the file.
							var start = Math.Max(0, fileStart - decompressedBytes);
							var end = Math.Min(n, fileEnd - decompressedBytes);
							if (start < end)
								output.Write(buffer, (int)start, (int)(end - start));

							decompressedBytes += n;
						}
					}

					inflater.Reset();
				}
			}
		}

		public IEnumerable<string> Contents { get { return files.Select(f => f.FileName); } }

		public void Dispose()
		{
			foreach (var s in ownedStreams)
				s.Dispose();
		}
	}
}
