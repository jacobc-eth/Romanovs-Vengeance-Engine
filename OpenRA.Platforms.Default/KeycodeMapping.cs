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

namespace OpenRA.Platforms.Default
{
	/// <summary>
	/// Maps an SDL key event to the <see cref="Keycode"/> used for hotkeys.
	/// SDL reports the character the active keyboard layout produces. On non-Latin layouts (Cyrillic,
	/// Greek, Hebrew, ...) letter keys report characters such as U+0440 that no hotkey can match, and the
	/// hotkey dialog shows them as raw numbers. A binding made that way only works while that layout is
	/// active. For such characters, fall back to the US-layout key at the same physical position.
	/// </summary>
	public static class KeycodeMapping
	{
		const int ScancodeMask = 1 << 30; // SDLK_SCANCODE_MASK: non-character keys (F1, arrows, ...)

		// USB HID usage ids, which SDL uses as scancodes.
		const int ScancodeA = 4;
		const int ScancodeZ = 29;
		const int Scancode1 = 30;
		const int Scancode9 = 38;
		const int Scancode0 = 39;

		static readonly (int Scancode, char Key)[] Punctuation =
		[
			(45, '-'), (46, '='), (47, '['), (48, ']'), (49, '\\'), (51, ';'),
			(52, '\''), (53, '`'), (54, ','), (55, '.'), (56, '/'),
		];

		public static Keycode FromSdl(int sym, int scancode)
		{
			// Plain ASCII characters and non-character keys are already layout-correct.
			if (sym < 0x80 || (sym & ScancodeMask) != 0)
				return (Keycode)sym;

			if (scancode >= ScancodeA && scancode <= ScancodeZ)
				return (Keycode)('a' + scancode - ScancodeA);

			if (scancode >= Scancode1 && scancode <= Scancode9)
				return (Keycode)('1' + scancode - Scancode1);

			if (scancode == Scancode0)
				return Keycode.NUMBER_0;

			foreach (var (sc, key) in Punctuation)
				if (sc == scancode)
					return (Keycode)key;

			return (Keycode)sym;
		}
	}
}
