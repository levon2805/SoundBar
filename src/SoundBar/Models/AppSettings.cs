namespace SoundBar.Models
{
    /// <summary>
    /// Represents the core settings for the application. 
    /// Everything here is saved so you don't lose your setup when you close the app.
    /// </summary>
    public class AppSettings
    {
        // We set some sensible defaults just in case there isn't a config file yet.
        public double WindowTop { get; set; } = 100;
        public double WindowLeft { get; set; } = 100;
        public int WindowWidth { get; set; } = 400;
        public int WindowHeight { get; set; } = 500;
        
        /// <summary>
        /// Keeps the window pinned always on top of other windows.
        /// </summary>
        public bool IsPinned { get; set; } = false;

        /// <summary>
        /// Mutes system sounds when enabled, brilliant for avoiding interruptions.
        /// </summary>
        public bool IsDoNotDisturbEnabled { get; set; } = false;

        /// <summary>
        /// Shows a warning if the master volume gets worryingly loud.
        /// </summary>
        public bool IsLoudnessWarningEnabled { get; set; } = true;

        /// <summary>
        /// Whether the media playback controls should be visible.
        /// </summary>
        public bool ShowMediaControls { get; set; } = true;

        /// <summary>
        /// Whether the application should run automatically when Windows starts.
        /// </summary>
        public bool RunAtStartup { get; set; } = false;

        /// <summary>
        /// A list of application names that the user prefers to keep hidden from the main view.
        /// </summary>
        public System.Collections.Generic.List<string> HiddenApps { get; set; } = new System.Collections.Generic.List<string>();

        /// <summary>
        /// A list of background applications that the user explicitly wants to see in the mixer.
        /// </summary>
        public System.Collections.Generic.List<string> AllowedBackgroundApps { get; set; } = new System.Collections.Generic.List<string>();

        /// <summary>
        /// Any custom nicknames the user has given to their apps (e.g. renaming 'chrome' to 'Browser').
        /// </summary>
        public System.Collections.Generic.Dictionary<string, string> AppAliases { get; set; } = new System.Collections.Generic.Dictionary<string, string>();

        /// <summary>
        /// The visual theme of the application (Light, Dark, or System).
        /// </summary>
        public AppTheme Theme { get; set; } = AppTheme.System;

        /// <summary>
        /// The lowest window opacity allowed, so the window can never become invisible.
        /// </summary>
        public const int MinWindowOpacity = 30;

        /// <summary>
        /// How see-through the whole window is, as a percentage (30–100). 100 is fully solid.
        /// </summary>
        public int WindowOpacity { get; set; } = 100;

        /// <summary>
        /// Whether we've already made a desktop shortcut once. If the user deletes it, we leave it deleted.
        /// </summary>
        public bool HasCreatedDesktopShortcut { get; set; } = false;

        /// <summary>
        /// Whether we've already turned on the taskbar info and told the user about it (new in v4.5.0). Settings
        /// files from older versions don't have this, so everyone sees it once, whichever version they came from.
        /// </summary>
        public bool HasSeenTaskbarOffer { get; set; } = false;

        /// <summary>
        /// Whether to show a visual highlight outline around the currently focused application.
        /// </summary>
        public bool EnableFocusHighlight { get; set; } = true;

        /// <summary>
        /// Hotkey configuration string for increasing the focused app's volume. Format: "Ctrl+Alt+Up"
        /// </summary>
        public string VolumeUpHotkey { get; set; } = "Control+Alt+Up";

        /// <summary>
        /// Hotkey configuration string for decreasing the focused app's volume. Format: "Ctrl+Alt+Down"
        /// </summary>
        public string VolumeDownHotkey { get; set; } = "Control+Alt+Down";

        /// <summary>
        /// Hotkey configuration string for muting/unmuting the focused app. Format: "Ctrl+Alt+M"
        /// </summary>
        public string MuteHotkey { get; set; } = "Control+Alt+M";

        /// <summary>
        /// Hotkey configuration string for muting/unmuting the microphone. Format: "Ctrl+Alt+I"
        /// </summary>
        public string InputMuteHotkey { get; set; } = "Control+Alt+I";

        /// <summary>
        /// Whether the companion web server should be enabled for remote control from a phone.
        /// </summary>
        public bool EnableCompanionServer { get; set; } = false;

        /// <summary>
        /// The port number for the companion web server.
        /// </summary>
        public int CompanionServerPort { get; set; } = 6767;

        // --- Layout Visibility Settings ---
        // These let the user customise which sections appear on the main page.

        /// <summary>
        /// Whether the output device picker is visible on the main page.
        /// </summary>
        public bool ShowOutputDevice { get; set; } = true;

        /// <summary>
        /// Whether the input device (microphone) controls are visible on the main page.
        /// </summary>
        public bool ShowInputDevice { get; set; } = true;

        /// <summary>
        /// Whether the master volume slider is visible on the main page.
        /// </summary>
        public bool ShowMasterVolume { get; set; } = true;

        /// <summary>
        /// Whether the active apps list is visible on the main page.
        /// </summary>
        public bool ShowActiveApps { get; set; } = true;

        /// <summary>
        /// Whether each app's name shows above its slider (true), or only when you hover over its icon (false),
        /// which fits more apps in the window.
        /// </summary>
        public bool ShowAppNames { get; set; } = true;

        /// <summary>
        /// Lightweight mode: checks for changes less often, and turns off the background picture, see-through
        /// window and active app highlight, to save battery. Those settings are kept and come back when it's off.
        /// </summary>
        public bool LightweightMode { get; set; } = false;

        /// <summary>
        /// How the media controls at the bottom look: 0 is Simple (one clear play button), 1 is Grouped
        /// (the track buttons share a pill), 2 is Now playing (the song's artwork and title, then the buttons).
        /// </summary>
        public int MediaBarStyle { get; set; } = 0;

        /// <summary>
        /// Whether Always on Top is offered in the title bar's ⋯ menu.
        /// (It was its own title bar button before v4.3.0, hence the name.)
        /// </summary>
        public bool ShowPinButton { get; set; } = true;

        /// <summary>
        /// Whether Mobile Companion is offered in the title bar's ⋯ menu.
        /// (It was its own title bar button before v4.3.0, hence the name.)
        /// </summary>
        public bool ShowCompanionButton { get; set; } = true;

        /// <summary>
        /// Whether Bluetooth is offered in the title bar's ⋯ menu.
        /// </summary>
        public bool ShowBluetoothButton { get; set; } = true;

        /// <summary>
        /// Whether Full Screen is offered in the title bar's ⋯ menu.
        /// </summary>
        public bool ShowFullScreenButton { get; set; } = true;

        /// <summary>
        /// Puts Always on Top, Mobile Companion, Bluetooth and Full Screen back on the title bar as separate buttons
        /// (how it looked before v4.3.0) instead of in the ⋯ menu. The Show... settings above still apply.
        /// </summary>
        public bool UseClassicTitleBar { get; set; } = false;

        /// <summary>
        /// Settings page groups (Look, Sound...) the user has folded away. Everything starts open.
        /// </summary>
        public System.Collections.Generic.List<string> FoldedSettingsGroups { get; set; } = new System.Collections.Generic.List<string>();
    }

    /// <summary>
    /// Represents the different visual themes available in the app.
    /// </summary>
    public enum AppTheme
    {
        System,
        Light,
        Dark
    }

}