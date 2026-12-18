using System;
using Microsoft.Win32;

namespace SoundBar.Helpers
{
    /// <summary>
    /// Windows' own on/off switch for startup apps (Settings > Apps > Startup, and Task Manager's Startup apps).
    /// Switching SoundBar off there doesn't delete its startup shortcut: Windows notes it in the registry and
    /// skips the shortcut at sign-in.
    /// </summary>
    internal static class StartupApproval
    {
        /// <summary>Where Windows keeps the switch for shortcuts in the Startup folder (under HKEY_CURRENT_USER).</summary>
        public const string WindowsKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

        /// <summary>
        /// What Windows' switch says for a shortcut: true for on, false for off, or null if Windows hasn't
        /// recorded anything (then the shortcut simply runs).
        /// </summary>
        /// <param name="keyPath">The key to read, under HKEY_CURRENT_USER. Tests pass a scratch key.</param>
        /// <param name="shortcutName">The shortcut's file name, like SoundBar.lnk.</param>
        public static bool? Read(string keyPath, string shortcutName)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(keyPath);
                return Parse(key?.GetValue(shortcutName) as byte[]);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Couldn't read Windows' startup switch: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Reads Windows' value. Its first byte is even when the app is switched on (usually 02) and odd when it's
        /// off (usually 03, followed by when it was switched off).
        /// </summary>
        public static bool? Parse(byte[]? value) => value is { Length: > 0 } ? (value[0] & 1) == 0 : null;

        /// <summary>
        /// Forgets Windows' switch for a shortcut. SoundBar does this whenever it makes or removes its shortcut
        /// itself, so a shortcut it makes again isn't skipped, and anything recorded later was chosen in Windows.
        /// </summary>
        public static void Clear(string keyPath, string shortcutName)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
                key?.DeleteValue(shortcutName, throwOnMissingValue: false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Couldn't clear Windows' startup switch: {ex.Message}");
            }
        }
    }
}
