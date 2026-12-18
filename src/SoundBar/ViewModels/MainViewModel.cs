using SoundBar.Models;
using SoundBar.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using SoundBar.Helpers;
using Microsoft.UI.Xaml;

namespace SoundBar.ViewModels
{
    /// <summary>
    /// The grand orchestrator of the entire application.
    /// It brings together the audio services, media controls, and settings,
    /// serving everything up on a silver platter for the user interface.
    /// </summary>
    public class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly IAudioMixerService _audioService;
        private readonly SettingsService _settingsService;
        private readonly UpdateService _updateService;
        private readonly MediaInfoService _mediaInfoService;
        private readonly HotkeyService _hotkeyService;
        private CompanionServerService? _companionServer;

        /// <summary>
        /// Applications that the user explicitly wants hidden.
        /// </summary>
        public ObservableCollection<string> HiddenApps { get; set; } = new();

        /// <summary>
        /// Background applications that the user explicitly wants to control the volume of.
        /// </summary>
        public ObservableCollection<string> AllowedBackgroundApps { get; set; } = new();

        /// <summary>
        /// Background applications currently running but not shown in the main view.
        /// </summary>
        public ObservableCollection<string> SystemBackgroundApps { get; set; } = new();

        /// <summary>
        /// The main collection of active audio applications presented to the user.
        /// </summary>
        public ObservableCollection<AudioAppModel> Apps { get; set; } = new();
        public IEnumerable<AudioAppModel> AppsSnapshot { get; private set; } = Array.Empty<AudioAppModel>();

        /// <summary>
        /// Hardware playback devices (e.g. Speakers, Headphones).
        /// </summary>
        public ObservableCollection<AudioDeviceModel> AudioDevices { get; private set; } = new();
        public IEnumerable<AudioDeviceModel> AudioDevicesSnapshot { get; private set; } = Array.Empty<AudioDeviceModel>();

        private AudioDeviceModel? _selectedAudioDevice;
        public AudioDeviceModel? SelectedAudioDevice
        {
            get => _selectedAudioDevice;
            set
            {
                if (_selectedAudioDevice != value)
                {
                    _selectedAudioDevice = value;
                    OnPropertyChanged();

                    if (_selectedAudioDevice != null && !_isUpdatingDeviceFromSystem)
                    {
                        if (!_audioService.SetDefaultAudioDevice(_selectedAudioDevice.Id))
                            DeviceSwitchFailed?.Invoke(this, _selectedAudioDevice.Name ?? "that device");
                    }
                }
            }
        }
        private bool _isUpdatingDeviceFromSystem = false;

        /// <summary>
        /// Windows didn't accept a new default device. Carries the device's name, so the window can say so.
        /// </summary>
        public event EventHandler<string>? DeviceSwitchFailed;



        public List<AppTheme> AvailableThemes { get; } = new List<AppTheme>
        {
            AppTheme.System,
            AppTheme.Light,
            AppTheme.Dark
        };

        public event EventHandler<AppTheme>? ThemeChanged;

        public AppTheme SelectedTheme
        {
            get => _settingsService.Settings.Theme;
            set
            {
                if (_settingsService.Settings.Theme != value)
                {
                    _settingsService.Settings.Theme = value;
                    _settingsService.SaveSettings();
                    OnPropertyChanged();
                    ThemeChanged?.Invoke(this, value);
                }
            }
        }

        // Update properties
        private bool _updateAvailable;
        public bool UpdateAvailable
        {
            get => _updateAvailable;
            set
            {
                if (_updateAvailable != value)
                {
                    _updateAvailable = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(UpdateBannerVisibility));
                    RaiseTitleBarChanged();
                }
            }
        }

        private string _latestVersion = string.Empty;
        public string LatestVersion
        {
            get => _latestVersion;
            set
            {
                if (_latestVersion != value)
                {
                    _latestVersion = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(UpdateBannerText));
                    OnPropertyChanged(nameof(UpdateMenuText));
                }
            }
        }

        private bool _isUpdating;
        public bool IsUpdating
        {
            get => _isUpdating;
            set
            {
                if (_isUpdating != value)
                {
                    _isUpdating = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(UpdateBannerText));
                }
            }
        }

        public Microsoft.UI.Xaml.Visibility UpdateBannerVisibility => UpdateAvailable ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        public string UpdateBannerText => IsUpdating ? "Downloading Update..." : $"Update Available ({LatestVersion}) - Click to Install";

        /// <summary>The update's entry in the ⋯ menu (where it lives unless the classic title bar is on).</summary>
        public string UpdateMenuText => string.IsNullOrEmpty(LatestVersion) ? "Update SoundBar" : $"Update to {LatestVersion}";

        /// <summary>The release page for the new version, for downloading it by hand if the update stalls.</summary>
        public string UpdateDownloadPageUrl => string.IsNullOrEmpty(LatestVersion)
            ? "https://github.com/levon2805/SoundBar/releases/latest"
            : $"https://github.com/levon2805/SoundBar/releases/tag/{LatestVersion}";

        public string AppVersionText => $"SoundBar {UpdateService.CurrentVersion}";
        public string AppVersionShortText => UpdateService.CurrentVersion;

        // Background Image Property
        private string? _backgroundImage;
        public string? BackgroundImage
        {
            get => _backgroundImage;
            private set
            {
                // Always announce it, even if the path is the same. The Reload button needs to pick up a
                // picture that was replaced with one of the same name.
                _backgroundImage = value;
                OnPropertyChanged();
            }
        }

        // Do Not Disturb Property
        private bool _isDoNotDisturbEnabled;
        public bool IsDoNotDisturbEnabled
        {
            get => _isDoNotDisturbEnabled;
            set
            {
                if (_isDoNotDisturbEnabled != value)
                {
                    _isDoNotDisturbEnabled = value;
                    OnPropertyChanged();

                    if (!_isUpdatingDndFromSystem)
                    {
                        _lastDndChange = DateTime.UtcNow;
                        _audioService.SetSystemSoundsMute(_isDoNotDisturbEnabled);
                        
                        // Save setting
                        _settingsService.Settings.IsDoNotDisturbEnabled = _isDoNotDisturbEnabled;
                        _settingsService.SaveSettings();
                    }
                }
            }
        }
        private bool _isUpdatingDndFromSystem = false;
        private DateTime _lastDndChange = DateTime.MinValue;

        // Loudness Warning Properties
        private bool _isLoudnessWarningEnabled;
        public bool IsLoudnessWarningEnabled
        {
            get => _isLoudnessWarningEnabled;
            set
            {
                if (_isLoudnessWarningEnabled != value)
                {
                    _isLoudnessWarningEnabled = value;
                    OnPropertyChanged();
                    _settingsService.Settings.IsLoudnessWarningEnabled = value;
                    _settingsService.SaveSettings();

                    if (!value)
                    {
                        ShowLoudnessWarning = false;
                        _highVolumeStartTime = null;
                    }
                }
            }
        }

        private bool _showLoudnessWarning;
        public bool ShowLoudnessWarning
        {
            get => _showLoudnessWarning;
            set
            {
                if (_showLoudnessWarning != value)
                {
                    _showLoudnessWarning = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(LoudnessWarningVisibility));
                }
            }
        }

        public Microsoft.UI.Xaml.Visibility LoudnessWarningVisibility => ShowLoudnessWarning ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        private DateTime? _highVolumeStartTime = null;
        private bool _isLoudnessWarningDismissed = false;

        public void DismissLoudnessWarning()
        {
            ShowLoudnessWarning = false;
            _isLoudnessWarningDismissed = true;
        }

        public bool EnableFocusHighlight
        {
            get => _settingsService.Settings.EnableFocusHighlight;
            set
            {
                if (_settingsService.Settings.EnableFocusHighlight != value)
                {
                    _settingsService.Settings.EnableFocusHighlight = value;
                    OnPropertyChanged();
                    _settingsService.SaveSettings();

                    // Update all apps immediately so the UI reflects the toggle
                    bool highlight = value && !LightweightMode;
                    foreach (var app in Apps)
                    {
                        app.IsHighlightVisible = app.IsFocused && highlight;
                    }
                }
            }
        }

        /// <summary>
        /// How see-through the window is (30–100%). Bound to the slider in Appearance settings.
        /// </summary>
        public double WindowOpacity
        {
            get => _settingsService.Settings.WindowOpacity;
            set
            {
                int clamped = (int)Math.Round(Math.Clamp(value, AppSettings.MinWindowOpacity, 100));
                if (_settingsService.Settings.WindowOpacity != clamped)
                {
                    _settingsService.Settings.WindowOpacity = clamped;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(WindowOpacityText));
                    OnPropertyChanged(nameof(EffectiveWindowOpacity));
                    ScheduleSettingsSave();
                }
            }
        }

        // Dragging the slider changes the value on every step. The window updates live (that's cheap), but
        // writing config.json each time isn't, so we save once the slider's been still for a moment.
        private const int SettingsSaveDelayMs = 500;
        private int _settingsSaveVersion;
        private volatile bool _isSettingsSavePending;

        private void ScheduleSettingsSave()
        {
            int version = Interlocked.Increment(ref _settingsSaveVersion);
            _isSettingsSavePending = true;

            _ = Task.Run(async () =>
            {
                await Task.Delay(SettingsSaveDelayMs);

                // Another change came in while we waited, so leave the saving to that one
                if (version != Volatile.Read(ref _settingsSaveVersion) || _isDisposed) return;

                _isSettingsSavePending = false;
                _settingsService.SaveSettings();
            });
        }

        public string WindowOpacityText => $"{_settingsService.Settings.WindowOpacity}%";

        public void ResetWindowOpacity() => WindowOpacity = 100;

        // Companion Server Properties
        public bool IsCompanionServerRunning => _companionServer?.IsRunning ?? false;

        public string CompanionServerUrl => _companionServer?.GetConnectionUrl() ?? $"http://localhost:{_settingsService.Settings.CompanionServerPort}";

        public string CompanionPairingCode => _companionServer?.PairingCode ?? "--";

        public int CompanionConnectedClients => _companionServer?.ConnectedClientCount ?? 0;
        public string CompanionClientText => CompanionConnectedClients > 0 ? $"{CompanionConnectedClients} client(s) connected" : "Waiting for connection...";

        // We make the QR code ourselves, so no online service ever sees the user's local address.
        // It's cached too, so we only rebuild it when the URL actually changes.
        private string? _qrCodeUrl;
        private Microsoft.UI.Xaml.Media.ImageSource? _qrCodeImage;

        public Microsoft.UI.Xaml.Media.ImageSource? CompanionQrImage
        {
            get
            {
                if (!IsCompanionServerRunning) return null;

                string url = CompanionServerUrl;
                if (url == _qrCodeUrl && _qrCodeImage != null) return _qrCodeImage;

                try
                {
                    byte[] png = QrCodeHelper.GeneratePng(url);
                    var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                    using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                    using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
                    {
                        writer.WriteBytes(png);
                        writer.StoreAsync().AsTask().GetAwaiter().GetResult();
                        writer.FlushAsync().AsTask().GetAwaiter().GetResult();
                        writer.DetachStream();
                    }
                    stream.Seek(0);
                    bitmap.SetSource(stream);

                    _qrCodeUrl = url;
                    _qrCodeImage = bitmap;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to generate QR code: {ex.Message}");
                    _qrCodeImage = null;
                }

                return _qrCodeImage;
            }
        }

        private string? _companionErrorMessage;
        /// <summary>
        /// A friendly message shown on the companion screen when the server couldn't start.
        /// </summary>
        public string? CompanionErrorMessage
        {
            get => _companionErrorMessage;
            private set
            {
                if (_companionErrorMessage != value)
                {
                    _companionErrorMessage = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CompanionErrorVisibility));
                }
            }
        }

        public Microsoft.UI.Xaml.Visibility CompanionErrorVisibility => string.IsNullOrEmpty(CompanionErrorMessage) ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

        public bool EnableCompanionServer
        {
            get => _settingsService.Settings.EnableCompanionServer;
            set
            {
                bool changed = _settingsService.Settings.EnableCompanionServer != value;
                if (changed)
                {
                    _settingsService.Settings.EnableCompanionServer = value;
                    OnPropertyChanged();
                    _settingsService.SaveSettings();
                }

                // Always act on the click, even if the saved setting hasn't changed. The setting can say
                // "on" while the server's actually off (say it failed to start last time), and the power
                // button still needs to work then.
                if (value)
                    _ = StartCompanionServerAsync();
                else
                    StopCompanionServer(userExplicit: true);
            }
        }

        private void RaiseCompanionStateChanged()
        {
            OnPropertyChanged(nameof(IsCompanionServerRunning));
            OnPropertyChanged(nameof(CompanionServerUrl));
            OnPropertyChanged(nameof(CompanionPairingCode));
            OnPropertyChanged(nameof(CompanionConnectedClients));
            OnPropertyChanged(nameof(CompanionClientText));
            OnPropertyChanged(nameof(CompanionQrImage));
            OnPropertyChanged(nameof(CompanionPowerButtonVisibility));
            OnPropertyChanged(nameof(CompanionActiveUiVisibility));
        }

        private bool _isCompanionStarting;
        /// <summary>
        /// True while we're waiting for the user to answer the Windows admin prompt (first start only).
        /// </summary>
        public bool IsCompanionStarting
        {
            get => _isCompanionStarting;
            private set
            {
                if (_isCompanionStarting != value)
                {
                    _isCompanionStarting = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CanStartCompanion));
                    OnPropertyChanged(nameof(CompanionStartingVisibility));
                    OnPropertyChanged(nameof(CompanionPowerHintVisibility));
                }
            }
        }

        public bool CanStartCompanion => !_isCompanionStarting;
        public Microsoft.UI.Xaml.Visibility CompanionStartingVisibility => _isCompanionStarting ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        public Microsoft.UI.Xaml.Visibility CompanionPowerHintVisibility => _isCompanionStarting ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

        public async Task StartCompanionServerAsync()
        {
            if (_isCompanionStarting) return;
            if (_companionServer != null && _companionServer.IsRunning) return;

            // Clean up any half-started server from a previous failed attempt
            _companionServer?.Dispose();
            CompanionErrorMessage = null;

            var server = new CompanionServerService(
                _audioService,
                _mediaInfoService,
                () => AppsSnapshot,
                () => AudioDevicesSnapshot,
                () => SelectedAudioDevice,
                (deviceId) =>
                {
                    RunOnUIThread(() =>
                    {
                        var device = AudioDevices.FirstOrDefault(d => d.Id == deviceId);
                        if (device != null)
                        {
                            SelectedAudioDevice = device;
                        }
                    });
                },
                () => InputDevicesSnapshot,
                () => SelectedInputDevice,
                (deviceId) =>
                {
                    RunOnUIThread(() =>
                    {
                        var device = InputDevices.FirstOrDefault(d => d.Id == deviceId);
                        if (device != null)
                        {
                            SelectedInputDevice = device;
                        }
                    });
                },
                _settingsService.Settings.CompanionServerPort
            );

            _companionServer = server;
            server.StateChanged += () =>
            {
                WakePolling(); // A phone that's just connected should get the live state, even while minimised
                RunOnUIThread(RaiseCompanionStateChanged);
            };

            // Only actually waits if Windows needs admin permission, and then it waits without freezing the window
            IsCompanionStarting = true;
            try
            {
                await server.StartAsync();
            }
            finally
            {
                IsCompanionStarting = false;
            }

            // The server was turned off, or the window closed, while the admin prompt was up
            if (!ReferenceEquals(_companionServer, server))
            {
                server.Dispose();
                return;
            }

            if (!server.IsRunning)
            {
                CompanionErrorMessage = server.LastError ?? "Couldn't start the server. Please try again.";
                server.Dispose();
                _companionServer = null;
            }

            RaiseCompanionStateChanged();
        }

        public void StopCompanionServer()
        {
            StopCompanionServer(userExplicit: false);
        }

        public void StopCompanionServer(bool userExplicit)
        {
            if (_companionServer != null)
            {
                _companionServer.Dispose();
                _companionServer = null;
            }

            // Only forget the saved setting if the user switched it off themselves,
            // not if the server crashed or the port was taken.
            // The server never starts by itself when the app opens - that's always the user's call.
            if (userExplicit && _settingsService.Settings.EnableCompanionServer)
            {
                _settingsService.Settings.EnableCompanionServer = false;
                _settingsService.SaveSettings();
                OnPropertyChanged(nameof(EnableCompanionServer));
            }

            if (userExplicit) CompanionErrorMessage = null;

            RaiseCompanionStateChanged();
        }

        // Timestamp for Master Volume
        private DateTime _lastMasterVolumeChange = DateTime.MinValue;
        private System.Threading.CancellationTokenSource? _masterVolumeDebounce;

        private bool _showMediaControls;
        public bool ShowMediaControls
        {
            get => _showMediaControls;
            set
            {
                if (_showMediaControls != value)
                {
                    _showMediaControls = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MediaControlsVisibility));
                    _settingsService.Settings.ShowMediaControls = value;
                    _settingsService.SaveSettings();
                }
            }
        }

        public Microsoft.UI.Xaml.Visibility MediaControlsVisibility => ShowMediaControls ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        // --- Input Device (Microphone) Properties ---

        /// <summary>
        /// The list of audio input devices (like microphones) currently detected by the system.
        /// </summary>
        public ObservableCollection<AudioDeviceModel> InputDevices { get; } = new();
        public IEnumerable<AudioDeviceModel> InputDevicesSnapshot { get; private set; } = Array.Empty<AudioDeviceModel>();

        private AudioDeviceModel? _selectedInputDevice;
        public AudioDeviceModel? SelectedInputDevice
        {
            get => _selectedInputDevice;
            set
            {
                if (_selectedInputDevice != value)
                {
                    _selectedInputDevice = value;
                    OnPropertyChanged();

                    if (_selectedInputDevice != null && !_isUpdatingInputDeviceFromSystem)
                    {
                        if (!_audioService.SetDefaultInputDevice(_selectedInputDevice.Id))
                            DeviceSwitchFailed?.Invoke(this, _selectedInputDevice.Name ?? "that device");
                    }
                }
            }
        }
        private bool _isUpdatingInputDeviceFromSystem = false;

        private bool _isInputMuted;
        public bool IsInputMuted
        {
            get => _isInputMuted;
            set
            {
                if (_isInputMuted != value)
                {
                    _isInputMuted = value;
                    OnPropertyChanged();
                }
            }
        }

        public void ToggleInputMute()
        {
            bool newState = !_isInputMuted;
            _audioService.SetInputMute(newState);
            IsInputMuted = newState;
        }

        private void UpdateInputDevices(List<AudioDeviceModel> inputDevices)
        {
            // Only rebuild if the device list actually changed
            var currentIds = InputDevices.Select(d => d.Id).ToList();
            var newIds = inputDevices.Select(d => d.Id).ToList();

            if (!currentIds.SequenceEqual(newIds))
            {
                _isUpdatingInputDeviceFromSystem = true;
                InputDevices.Clear();
                foreach (var device in inputDevices)
                {
                    InputDevices.Add(device);
                }
                _isUpdatingInputDeviceFromSystem = false;
                InputDevicesSnapshot = InputDevices.ToArray();
            }

            // Sync the selected device
            var defaultDevice = inputDevices.FirstOrDefault(d => d.IsDefault);
            if (defaultDevice != null && (_selectedInputDevice == null || _selectedInputDevice.Id != defaultDevice.Id))
            {
                _isUpdatingInputDeviceFromSystem = true;
                SelectedInputDevice = InputDevices.FirstOrDefault(d => d.Id == defaultDevice.Id);
                _isUpdatingInputDeviceFromSystem = false;
            }
            else if (inputDevices.Count == 0 && _selectedInputDevice != null)
            {
                // No devices available — clear selection so placeholder text is shown
                _isUpdatingInputDeviceFromSystem = true;
                SelectedInputDevice = null;
                _isUpdatingInputDeviceFromSystem = false;
            }
        }

        // --- Layout Visibility Properties ---

        public bool ShowOutputDevice
        {
            get => _settingsService.Settings.ShowOutputDevice;
            set
            {
                if (_settingsService.Settings.ShowOutputDevice != value)
                {
                    _settingsService.Settings.ShowOutputDevice = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(OutputDeviceVisibility));
                    _settingsService.SaveSettings();
                }
            }
        }
        public Microsoft.UI.Xaml.Visibility OutputDeviceVisibility => ShowOutputDevice ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        public bool ShowInputDevice
        {
            get => _settingsService.Settings.ShowInputDevice;
            set
            {
                if (_settingsService.Settings.ShowInputDevice != value)
                {
                    _settingsService.Settings.ShowInputDevice = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(InputDeviceVisibility));
                    _settingsService.SaveSettings();
                }
            }
        }
        public Microsoft.UI.Xaml.Visibility InputDeviceVisibility => ShowInputDevice ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        public bool ShowMasterVolume
        {
            get => _settingsService.Settings.ShowMasterVolume;
            set
            {
                if (_settingsService.Settings.ShowMasterVolume != value)
                {
                    _settingsService.Settings.ShowMasterVolume = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MasterVolumeVisibility));
                    _settingsService.SaveSettings();
                }
            }
        }
        public Microsoft.UI.Xaml.Visibility MasterVolumeVisibility => ShowMasterVolume ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        /// <summary>
        /// Whether each app's name shows above its slider, or only when hovering over its icon.
        /// </summary>
        public bool ShowAppNames
        {
            get => _settingsService.Settings.ShowAppNames;
            set
            {
                if (_settingsService.Settings.ShowAppNames != value)
                {
                    _settingsService.Settings.ShowAppNames = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(AppNamesModeIndex));
                    _settingsService.SaveSettings();
                    ApplyAppNames();
                }
            }
        }

        /// <summary>The "App names" drop-down in Settings: 0 is "Above the slider", 1 is "On hover only".</summary>
        public int AppNamesModeIndex
        {
            get => ShowAppNames ? 0 : 1;
            set { if (value >= 0) ShowAppNames = value == 0; }
        }

        private void ApplyAppNames()
        {
            bool show = _settingsService.Settings.ShowAppNames;
            foreach (var app in Apps) app.ShowName = show;
        }

        /// <summary>
        /// Lightweight mode: checks for changes every few seconds instead of every second, and turns off the
        /// background picture, see-through window and active app highlight. Their own settings are left alone,
        /// so turning it off brings them straight back.
        /// </summary>
        public bool LightweightMode
        {
            get => _settingsService.Settings.LightweightMode;
            set
            {
                if (_settingsService.Settings.LightweightMode != value)
                {
                    _settingsService.Settings.LightweightMode = value;
                    _settingsService.SaveSettings();
                    ApplyLightweightMode();
                }
            }
        }

        /// <summary>
        /// Settings > Main page > Media controls: 0 is Simple, 1 is Grouped, 2 is Now playing.
        /// </summary>
        public int MediaBarStyleIndex
        {
            get => Math.Clamp(_settingsService.Settings.MediaBarStyle, 0, 2); // A hand-edited config.json could say anything
            set
            {
                if (value < 0) return; // The drop-down briefly reports -1 while it's being rebuilt
                value = Math.Clamp(value, 0, 2);
                if (_settingsService.Settings.MediaBarStyle == value) return;
                _settingsService.Settings.MediaBarStyle = value;
                _settingsService.SaveSettings();
                RaiseMediaBarStyleChanged();
            }
        }

        public Microsoft.UI.Xaml.Visibility SimpleMediaBarVisibility => MediaBarStyleIndex == 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        public Microsoft.UI.Xaml.Visibility GroupedMediaBarVisibility => MediaBarStyleIndex == 1 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        public Microsoft.UI.Xaml.Visibility NowPlayingMediaBarVisibility => MediaBarStyleIndex == 2 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        private void RaiseMediaBarStyleChanged()
        {
            OnPropertyChanged(nameof(MediaBarStyleIndex));
            OnPropertyChanged(nameof(SimpleMediaBarVisibility));
            OnPropertyChanged(nameof(GroupedMediaBarVisibility));
            OnPropertyChanged(nameof(NowPlayingMediaBarVisibility));
        }

        private bool _isMediaPlaying;

        /// <summary>Whether music is playing, so the play button can show play or pause rather than both.</summary>
        public bool IsMediaPlaying
        {
            get => _isMediaPlaying;
            private set
            {
                if (_isMediaPlaying == value) return;
                _isMediaPlaying = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PlayPauseGlyph));
                OnPropertyChanged(nameof(PlayPauseLabel));
            }
        }

        // Play (E768) and Pause (E769) are in Segoe MDL2 Assets on Windows 10 as well as Segoe Fluent Icons on 11
        public string PlayPauseGlyph => IsMediaPlaying ? "\uE769" : "\uE768";
        public string PlayPauseLabel => IsMediaPlaying ? "Pause" : "Play";

        /// <summary>The background picture and see-through window settings can't be changed while it's on.</summary>
        public bool CanChangeLookEffects => !LightweightMode;

        /// <summary>How see-through the window actually is: Lightweight mode keeps it solid.</summary>
        public double EffectiveWindowOpacity => LightweightMode ? 100 : WindowOpacity;

        private void ApplyLightweightMode()
        {
            OnPropertyChanged(nameof(LightweightMode));
            OnPropertyChanged(nameof(CanChangeLookEffects));
            OnPropertyChanged(nameof(EffectiveWindowOpacity));

            bool highlight = EnableFocusHighlight && !LightweightMode;
            foreach (var app in Apps) app.IsHighlightVisible = app.IsFocused && highlight;

            _ = LoadBackgroundImageAsync();
            UpdateProgressTimer();
            WakePolling(); // Go to the new speed straight away rather than after the current wait
        }

        // How often SoundBar checks Windows for changes (apps starting and stopping, volume and devices changed
        // elsewhere). Waking up less often is what saves battery: the work itself is small, but every wake-up
        // stops the processor resting. While minimised nothing's on screen, so it can wait longer.
        internal const int RefreshIntervalMs = 1000;
        internal const int LightweightRefreshIntervalMs = 3000;
        internal const int MinimisedRefreshIntervalMs = 5000;
        internal const int LightweightMinimisedRefreshIntervalMs = 10000;

        // When Windows is telling us about changes (see AudioChangeWatcher), the regular check is only a safety
        // net for what it doesn't announce, like another mixer changing one app's volume, so it can be slower
        internal const int WatchedRefreshIntervalMs = 3000;
        internal const int WatchedLightweightRefreshIntervalMs = 5000;
        internal const int WatchedMinimisedRefreshIntervalMs = 15000;
        internal const int WatchedLightweightMinimisedRefreshIntervalMs = 30000;

        /// <summary>
        /// The shortest gap between two checks. Dragging the master volume sends Windows' change notification many
        /// times a second, and each would otherwise start a full check.
        /// </summary>
        internal const int MinimumCheckGapMs = 250;

        private AudioChangeWatcher? _changeWatcher;

        private volatile bool _isWindowMinimised;

        /// <summary>Set by the window, so the checks slow down while it's minimised and catch up when it's back.</summary>
        public bool IsWindowMinimised
        {
            get => _isWindowMinimised;
            set
            {
                if (_isWindowMinimised == value) return;
                _isWindowMinimised = value;
                if (!value) WakePolling(); // Up to date the moment it's back on screen
                UpdateProgressTimer();
            }
        }

        /// <summary>How long the loop waits before checking again.</summary>
        internal int RefreshIntervalNowMs
        {
            get
            {
                bool lightweight = _settingsService.Settings.LightweightMode;

                // A phone using the companion shows the live state, so it counts as being on screen
                bool phoneConnected = (_companionServer?.ConnectedClientCount ?? 0) > 0;

                bool minimised = _isWindowMinimised && !phoneConnected;
                if (_changeWatcher != null)
                {
                    if (minimised) return lightweight ? WatchedLightweightMinimisedRefreshIntervalMs : WatchedMinimisedRefreshIntervalMs;
                    return lightweight ? WatchedLightweightRefreshIntervalMs : WatchedRefreshIntervalMs;
                }

                if (minimised)
                    return lightweight ? LightweightMinimisedRefreshIntervalMs : MinimisedRefreshIntervalMs;
                return lightweight ? LightweightRefreshIntervalMs : RefreshIntervalMs;
            }
        }

        // Released to cut the loop's wait short. It holds at most one, so several wake-ups only cause one check.
        private readonly SemaphoreSlim _pollingWake = new(0, 1);

        private void WakePolling()
        {
            try { _pollingWake.Release(); }
            catch (SemaphoreFullException) { } // Already due to wake
        }

        public bool ShowActiveApps
        {
            get => _settingsService.Settings.ShowActiveApps;
            set
            {
                if (_settingsService.Settings.ShowActiveApps != value)
                {
                    _settingsService.Settings.ShowActiveApps = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(ActiveAppsVisibility));
                    _settingsService.SaveSettings();
                }
            }
        }
        public Microsoft.UI.Xaml.Visibility ActiveAppsVisibility => ShowActiveApps ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        public bool ShowPinButton
        {
            get => _settingsService.Settings.ShowPinButton;
            set
            {
                if (_settingsService.Settings.ShowPinButton != value)
                {
                    _settingsService.Settings.ShowPinButton = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(PinButtonVisibility));
                    RaiseTitleBarChanged();
                    _settingsService.SaveSettings();
                }
            }
        }
        public Microsoft.UI.Xaml.Visibility PinButtonVisibility => ShowPinButton ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        public bool ShowCompanionButton
        {
            get => _settingsService.Settings.ShowCompanionButton;
            set
            {
                if (_settingsService.Settings.ShowCompanionButton != value)
                {
                    _settingsService.Settings.ShowCompanionButton = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CompanionButtonVisibility));
                    RaiseTitleBarChanged();
                    _settingsService.SaveSettings();
                }
            }
        }
        public Microsoft.UI.Xaml.Visibility CompanionButtonVisibility => ShowCompanionButton ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        public bool ShowBluetoothButton
        {
            get => _settingsService.Settings.ShowBluetoothButton;
            set
            {
                if (_settingsService.Settings.ShowBluetoothButton != value)
                {
                    _settingsService.Settings.ShowBluetoothButton = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(BluetoothButtonVisibility));
                    RaiseTitleBarChanged();
                    _settingsService.SaveSettings();
                }
            }
        }
        public Microsoft.UI.Xaml.Visibility BluetoothButtonVisibility => ShowBluetoothButton ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        public bool ShowFullScreenButton
        {
            get => _settingsService.Settings.ShowFullScreenButton;
            set
            {
                if (_settingsService.Settings.ShowFullScreenButton != value)
                {
                    _settingsService.Settings.ShowFullScreenButton = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(FullScreenButtonVisibility));
                    RaiseTitleBarChanged();
                    _settingsService.SaveSettings();
                }
            }
        }
        public Microsoft.UI.Xaml.Visibility FullScreenButtonVisibility => ShowFullScreenButton ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        /// <summary>
        /// Separate title bar buttons (as before v4.3.0) instead of the ⋯ menu.
        /// </summary>
        public bool UseClassicTitleBar
        {
            get => _settingsService.Settings.UseClassicTitleBar;
            set
            {
                if (_settingsService.Settings.UseClassicTitleBar != value)
                {
                    _settingsService.Settings.UseClassicTitleBar = value;
                    OnPropertyChanged();
                    RaiseTitleBarChanged();
                    _settingsService.SaveSettings();
                }
            }
        }

        /// <summary>
        /// The title bar's ⋯ menu only shows up if it's in use and there's something in it.
        /// </summary>
        public Microsoft.UI.Xaml.Visibility MoreMenuVisibility =>
            !UseClassicTitleBar && (HasMoreMenuItems || UpdateAvailable) ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        private bool HasMoreMenuItems => ShowPinButton || ShowCompanionButton || ShowBluetoothButton || ShowFullScreenButton;

        public string MoreButtonToolTip => UpdateAvailable && !UseClassicTitleBar ? "More (update available)" : "More";

        // Only needed between the update and the menu's other items
        public Microsoft.UI.Xaml.Visibility UpdateMenuSeparatorVisibility =>
            UpdateAvailable && HasMoreMenuItems ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        // The classic title bar keeps the big green update button, which sits in place of the app's title
        public Microsoft.UI.Xaml.Visibility ClassicUpdateButtonVisibility => UseClassicTitleBar && UpdateAvailable ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        public Microsoft.UI.Xaml.Visibility AppTitleVisibility => UseClassicTitleBar && UpdateAvailable ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

        // The classic title bar's separate buttons
        public Microsoft.UI.Xaml.Visibility ClassicPinButtonVisibility => UseClassicTitleBar && ShowPinButton ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        public Microsoft.UI.Xaml.Visibility ClassicCompanionButtonVisibility => UseClassicTitleBar && ShowCompanionButton ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        public Microsoft.UI.Xaml.Visibility ClassicBluetoothButtonVisibility => UseClassicTitleBar && ShowBluetoothButton ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        public Microsoft.UI.Xaml.Visibility ClassicFullScreenButtonVisibility => UseClassicTitleBar && ShowFullScreenButton ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        private void RaiseTitleBarChanged()
        {
            OnPropertyChanged(nameof(MoreMenuVisibility));
            OnPropertyChanged(nameof(MoreButtonToolTip));
            OnPropertyChanged(nameof(UpdateMenuSeparatorVisibility));
            OnPropertyChanged(nameof(ClassicUpdateButtonVisibility));
            OnPropertyChanged(nameof(AppTitleVisibility));
            OnPropertyChanged(nameof(ClassicPinButtonVisibility));
            OnPropertyChanged(nameof(ClassicCompanionButtonVisibility));
            OnPropertyChanged(nameof(ClassicBluetoothButtonVisibility));
            OnPropertyChanged(nameof(ClassicFullScreenButtonVisibility));
        }

        // --- Taskbar info (the separate SoundBarTaskbar.exe helper) ---

        /// <summary>Turns the taskbar info on and off.</summary>
        internal TaskbarHelperService TaskbarHelper { get; }

        private bool? _showOnTaskbar;

        /// <summary>
        /// Whether the volume and microphone show on the taskbar. It's read from the helper's startup shortcut,
        /// which the helper itself removes when you choose Hide from Taskbar, so see <see cref="RefreshShowOnTaskbar"/>.
        /// </summary>
        public bool ShowOnTaskbar
        {
            get => _showOnTaskbar ??= TaskbarHelper.IsEnabled;
            set
            {
                if (_showOnTaskbar == value) return;
                if (value)
                {
                    if (!TaskbarHelper.Enable()) value = false; // The helper is missing from this copy
                }
                else
                {
                    TaskbarHelper.Disable();
                }
                _showOnTaskbar = value;
                OnPropertyChanged();
            }
        }

        /// <summary>False when this copy of SoundBar doesn't have the helper next to it, so the switch is greyed out.</summary>
        public bool CanShowOnTaskbar => TaskbarHelper.IsAvailable;

        /// <summary>Reads the switch's state again, in case it was changed from the taskbar.</summary>
        public void RefreshShowOnTaskbar()
        {
            bool enabled = TaskbarHelper.IsEnabled;
            if (_showOnTaskbar != enabled)
            {
                _showOnTaskbar = enabled;
                OnPropertyChanged(nameof(ShowOnTaskbar));
            }
        }

        // Run At Startup Property
        private bool _runAtStartup;
        public bool RunAtStartup
        {
            get => _runAtStartup;
            set
            {
                if (_runAtStartup != value)
                {
                    _runAtStartup = value;
                    OnPropertyChanged();
                    _settingsService.Settings.RunAtStartup = value;
                    _settingsService.SaveSettings();
                    UpdateStartupShortcut(value);
                }
            }
        }

        /// <summary>
        /// Tests point this at a scratch folder, so they never touch the real Startup folder.
        /// </summary>
        internal static string? StartupFolderOverride { get; set; }

        private const string StartupShortcutName = "SoundBar.lnk";

        private static string StartupShortcutPath =>
            System.IO.Path.Combine(StartupFolderOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupShortcutName);

        /// <summary>
        /// Tests that use <see cref="StartupFolderOverride"/> point this at a scratch registry key. With a scratch
        /// folder and no scratch key, Windows' startup switch is never read or changed.
        /// </summary>
        internal static string? StartupApprovedKeyOverride { get; set; }

        /// <summary>Where Windows' own on/off switch for our startup shortcut lives, or null to leave it alone.</summary>
        private static string? StartupApprovedKeyPath =>
            StartupFolderOverride == null ? StartupApproval.WindowsKeyPath : StartupApprovedKeyOverride;

        /// <summary>What Windows' Startup apps switch says for our shortcut (see <see cref="StartupApproval.Read"/>).</summary>
        private static bool? ReadWindowsStartupSwitch() =>
            StartupApprovedKeyPath is string key ? StartupApproval.Read(key, StartupShortcutName) : null;

        /// <summary>
        /// What "Run at startup" should change to, so it matches Windows' own Startup apps switch (issue #170), or
        /// null to leave it. Only this copy's shortcut counts, and only once Windows has recorded a choice: SoundBar
        /// clears it whenever it makes or removes the shortcut, so a recorded choice was made in Windows.
        /// </summary>
        /// <param name="shortcutIsOurs">The startup shortcut exists and opens this copy of SoundBar.</param>
        /// <param name="windowsSwitch">Windows' switch: true on, false off, null if it hasn't recorded one.</param>
        internal static bool? GetRunAtStartupFromWindows(bool runAtStartup, bool shortcutIsOurs, bool? windowsSwitch)
        {
            if (!shortcutIsOurs || windowsSwitch is not bool windowsOn) return null;
            return windowsOn == runAtStartup ? null : windowsOn;
        }

        /// <summary>What <see cref="RefreshRunAtStartup"/> last saw, so it can skip opening an unchanged shortcut.</summary>
        private (bool? Switch, DateTime ShortcutWritten, bool? Result)? _lastStartupCheck;

        /// <summary>True if a shortcut's target is this copy of SoundBar.</summary>
        private static bool IsThisCopy(string? shortcutTarget, string? thisExe)
        {
            if (string.IsNullOrEmpty(shortcutTarget) || string.IsNullOrEmpty(thisExe)) return false;
            try
            {
                return string.Equals(System.IO.Path.GetFullPath(shortcutTarget), System.IO.Path.GetFullPath(thisExe), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Reads Windows' Startup apps switch again, in case it was changed in Settings or Task Manager, and makes
        /// "Run at startup" match. Called when SoundBar opens and whenever its window is brought back.
        /// </summary>
        /// <returns>What Windows' switch says for this copy's shortcut, or null if it doesn't apply.</returns>
        public bool? RefreshRunAtStartup()
        {
            try
            {
                // This runs every time the window is brought back, so the quick registry read goes first. With no
                // choice recorded in Windows there's nothing to follow, and the shortcut needn't be opened at all.
                bool? windowsSwitch = ReadWindowsStartupSwitch();
                if (windowsSwitch == null)
                {
                    _lastStartupCheck = null;
                    return null;
                }

                // Windows keeps its note for good once it's been switched, so skip opening the shortcut again
                // unless the note or the shortcut has changed since last time
                DateTime shortcutWritten = System.IO.File.GetLastWriteTimeUtc(StartupShortcutPath);
                if (_lastStartupCheck is { } last && last.Switch == windowsSwitch && last.ShortcutWritten == shortcutWritten)
                    return last.Result;

                string? target = System.IO.File.Exists(StartupShortcutPath) ? ReadShortcutTarget(StartupShortcutPath) : null;
                bool ours = IsThisCopy(target, Environment.ProcessPath);
                _lastStartupCheck = (windowsSwitch, shortcutWritten, ours ? windowsSwitch : null);
                if (!ours) return null;

                if (GetRunAtStartupFromWindows(_runAtStartup, ours, windowsSwitch) is bool fromWindows)
                {
                    // Straight to the field: the shortcut stays as it is, so it can be switched back on in Windows too
                    _runAtStartup = fromWindows;
                    _settingsService.Settings.RunAtStartup = fromWindows;
                    _settingsService.SaveSettings();
                    OnPropertyChanged(nameof(RunAtStartup));
                }
                return windowsSwitch;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Couldn't check Windows' startup switch: {ex.Message}");
                return null;
            }
        }

        internal enum StartupShortcutFix { None, Create, Delete }

        /// <summary>
        /// What to do with the startup shortcut when SoundBar opens. We only ever repair it here. Another copy
        /// (a test build, or one run straight from Downloads) mustn't take the shortcut over from the copy the
        /// user installed, or delete one that isn't its own. Switching the setting itself still updates it.
        /// </summary>
        /// <param name="shortcutTarget">The program the shortcut opens, "" if it can't be read, or null if there's no shortcut.</param>
        internal static StartupShortcutFix GetStartupShortcutFix(bool runAtStartup, string? shortcutTarget, bool shortcutTargetExists, string? thisExe)
        {
            if (runAtStartup)
            {
                return shortcutTarget == null || !shortcutTargetExists ? StartupShortcutFix.Create : StartupShortcutFix.None;
            }

            return IsThisCopy(shortcutTarget, thisExe) ? StartupShortcutFix.Delete : StartupShortcutFix.None;
        }

        private void RepairStartupShortcut()
        {
            RemoveOldStartupRegistryKey();

            // Switched off in Windows' Startup apps: "Run at startup" now shows off, and the shortcut stays put
            // so it can be switched back on there
            if (RefreshRunAtStartup() == false) return;

            try
            {
                string? target = System.IO.File.Exists(StartupShortcutPath) ? ReadShortcutTarget(StartupShortcutPath) ?? "" : null;
                bool targetExists = !string.IsNullOrEmpty(target) && System.IO.File.Exists(target);

                switch (GetStartupShortcutFix(_runAtStartup, target, targetExists, Environment.ProcessPath))
                {
                    case StartupShortcutFix.Create: UpdateStartupShortcut(true); break;
                    case StartupShortcutFix.Delete: UpdateStartupShortcut(false); break;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Couldn't check the startup shortcut: {ex.Message}");
            }
        }

        /// <summary>
        /// Versions before the startup shortcut ran SoundBar from the registry instead.
        /// </summary>
        private static void RemoveOldStartupRegistryKey()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true);
                if (key != null && key.GetValue("SoundBar") != null)
                {
                    key.DeleteValue("SoundBar", false);
                }
            }
            catch { }
        }

        /// <summary>
        /// The program a shortcut opens, or null if it can't be read.
        /// </summary>
        private static string? ReadShortcutTarget(string shortcutPath)
        {
            object? shell = null;
            try
            {
                Type? wshShellType = Type.GetTypeFromProgID("WScript.Shell");
                if (wshShellType == null) return null;
                shell = Activator.CreateInstance(wshShellType);
                if (shell == null) return null;

                dynamic shortcut = ((dynamic)shell).CreateShortcut(shortcutPath);
                try
                {
                    return (string?)shortcut.TargetPath;
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
                }
            }
            catch
            {
                return null;
            }
            finally
            {
                if (shell != null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }

        /// <summary>
        /// Makes a shortcut to this copy of SoundBar. Windows' shell objects are let go of straight away
        /// rather than whenever the garbage collector gets round to it.
        /// </summary>
        private static void SaveShortcut(string shortcutPath, string? workingDirectory, string? description = null, string? iconLocation = null)
        {
            object? shell = null;
            try
            {
                Type? wshShellType = Type.GetTypeFromProgID("WScript.Shell");
                if (wshShellType == null) return;
                shell = Activator.CreateInstance(wshShellType);
                if (shell == null) return;

                dynamic shortcut = ((dynamic)shell).CreateShortcut(shortcutPath);
                try
                {
                    shortcut.TargetPath = Environment.ProcessPath;
                    shortcut.WorkingDirectory = workingDirectory;
                    if (description != null) shortcut.Description = description;
                    if (iconLocation != null) shortcut.IconLocation = iconLocation;
                    shortcut.Save();
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
                }
            }
            finally
            {
                if (shell != null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }

        private void UpdateStartupShortcut(bool enable)
        {
            try
            {
                RemoveOldStartupRegistryKey();

                string shortcutPath = StartupShortcutPath;

                if (enable)
                {
                    SaveShortcut(shortcutPath, AppContext.BaseDirectory);
                }
                else
                {
                    if (System.IO.File.Exists(shortcutPath))
                    {
                        System.IO.File.Delete(shortcutPath);
                    }
                }

                // Forget any choice made in Windows' Startup apps, so it can't skip the shortcut we just made
                if (StartupApprovedKeyPath is string approvedKey) StartupApproval.Clear(approvedKey, StartupShortcutName);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to update startup shortcut: {ex.Message}");
            }
        }

        // Master Volume Property
        private float _masterVolume;
        private readonly object _masterVolumeSendLock = new();

        public float MasterVolume
        {
            get => _masterVolume;
            set
            {
                if (_masterVolume != value)
                {
                    _masterVolume = value;

                    // Update timestamp on user interaction
                    _lastMasterVolumeChange = DateTime.UtcNow;

                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MasterVolumePercentage));

                    // Send command to Windows (DEBOUNCED to prevent COM/GC pressure when dragging)
                    var oldCts = _masterVolumeDebounce;
                    oldCts?.Cancel();
                    _masterVolumeDebounce = new System.Threading.CancellationTokenSource();
                    var token = _masterVolumeDebounce.Token;
                    var capturedVolume = _masterVolume;

                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        try
                        {
                            await System.Threading.Tasks.Task.Delay(50, token);

                            // Checked and sent together, so an older volume can't be sent after a newer one
                            lock (_masterVolumeSendLock)
                            {
                                if (!token.IsCancellationRequested)
                                {
                                    _audioService.SetMasterVolume(capturedVolume);
                                }
                            }
                        }
                        catch (System.Threading.Tasks.TaskCanceledException) { }
                        finally
                        {
                            // Now safe to dispose — the Task.Delay has completed or been cancelled
                            oldCts?.Dispose();
                        }
                    });
                }
            }
        }

        // The master volume represented as a percentage (0 to 100)
        public int MasterVolumePercentage
        {
            get => (int)Math.Round(_masterVolume * 100);
            set
            {
                MasterVolume = value / 100f;
            }
        }

        // Dispatcher to safely update UI from background threads
        private readonly Microsoft.UI.Dispatching.DispatcherQueue? _dispatcherQueue;

        // Constructor for DI / Testing
        internal MainViewModel(SettingsService settingsService, IAudioMixerService audioService, UpdateService? updateService = null, MediaInfoService? mediaInfoService = null, HotkeyService? hotkeyService = null, TaskbarHelperService? taskbarHelper = null)
        {
            _settingsService = settingsService;
            // Uses the same Startup folder as our own shortcut, so tests never touch the real one
            TaskbarHelper = taskbarHelper ?? new TaskbarHelperService(startupFolder: StartupFolderOverride);
            _updateService = updateService ?? new UpdateService();
            _mediaInfoService = mediaInfoService ?? new MediaInfoService();
            _hotkeyService = hotkeyService ?? new HotkeyService();
            _hotkeyService.KeyPressed += HotkeyService_KeyPressed;
            try { _dispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread(); } catch { _dispatcherQueue = null; }
            _audioService = audioService;

            InitializeInternal();
        }

        private void RunOnUIThread(Microsoft.UI.Dispatching.DispatcherQueueHandler action)
        {
            if (_dispatcherQueue != null)
                _dispatcherQueue.TryEnqueue(action);
            else
                action();
        }

        // Default Constructor
        public MainViewModel(SettingsService settingsService) : this(settingsService, new WindowsAudioMixerService())
        {
        }

        private void InitializeInternal()
        {
            // Setup data container
            Apps = new ObservableCollection<AudioAppModel>();
            HiddenApps = new ObservableCollection<string>(_settingsService.Settings.HiddenApps);
            SystemBackgroundApps = new ObservableCollection<string>();
            AllowedBackgroundApps = new ObservableCollection<string>(_settingsService.Settings.AllowedBackgroundApps);
            AudioDevices = new ObservableCollection<AudioDeviceModel>();

            // Settings shows how many are in each list, so you know before opening it
            HiddenApps.CollectionChanged += HiddenApps_CollectionChanged;
            SystemBackgroundApps.CollectionChanged += SystemBackgroundApps_CollectionChanged;

            try 
            {
                _progressTimer = new DispatcherTimer();
                _progressTimer.Interval = TimeSpan.FromMilliseconds(500);
                _progressTimer.Tick += ProgressTimer_Tick;
            }
            catch { }

            // Tidy up artwork left over from a previous session
            DeleteLeftoverThumbnails();

            // Pick up edits made to config.json by hand while we're running
            _settingsService.ChangedExternally += SettingsService_ChangedExternally;

            _mediaInfoService.MediaInfoChanged += MediaInfoService_MediaInfoChanged;
            _mediaInfoService.TimelineInfoChanged += MediaInfoService_TimelineInfoChanged;
            _ = _mediaInfoService.InitializeAsync();

            // Initial load of master volume
            _masterVolume = _audioService.GetMasterVolume();

            // Initial load of settings
            _isDoNotDisturbEnabled = _settingsService.Settings.IsDoNotDisturbEnabled;
            _isLoudnessWarningEnabled = _settingsService.Settings.IsLoudnessWarningEnabled;
            _showMediaControls = _settingsService.Settings.ShowMediaControls;
            _runAtStartup = _settingsService.Settings.RunAtStartup;
            _audioService.SetSystemSoundsMute(_isDoNotDisturbEnabled);

            // Make sure the startup shortcut is there if it should be (also cleans up old registry keys)
            RepairStartupShortcut();

            // Hear about changes as Windows makes them (only with the real audio service, not in tests)
            if (_audioService is WindowsAudioMixerService)
            {
                try { _changeWatcher = new AudioChangeWatcher(WakePolling); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"No change notifications: {ex.Message}"); }
            }

            // Start the monitoring loop
            StartPolling();

            // Load Custom Background Image
            _ = LoadBackgroundImageAsync();

            // Check for updates, now and then once a day: most people leave SoundBar running for weeks.
            // The timer looks every hour, so a PC that slept through the 24 hours checks soon after it wakes.
            UpdateCheck = CheckForUpdatesAsync();
            _updateCheckTimer = new System.Threading.Timer(_ =>
            {
                if (!UpdateAvailable && IsUpdateCheckDue(_lastUpdateCheck, DateTime.UtcNow)) _ = CheckForUpdatesAsync();
            }, null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));

            // Tidy away app icons that haven't been needed for a while, in the background
            _ = Task.Run(() => AudioAppModel.TidyIconFolder(DateTime.UtcNow));
        }

        private System.Threading.Timer? _updateCheckTimer;
        private DateTime _lastUpdateCheck = DateTime.MinValue;

        /// <summary>How often to look for a new version while SoundBar keeps running.</summary>
        internal static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);

        /// <summary>Whether it's time to look for a new version again.</summary>
        internal static bool IsUpdateCheckDue(DateTime lastCheck, DateTime now) => now - lastCheck >= UpdateCheckInterval;

        /// <summary>The startup update check, so tests can wait for it to finish.</summary>
        internal Task UpdateCheck { get; private set; } = Task.CompletedTask;

        private void SettingsService_ChangedExternally(AppSettings fresh)
        {
            RunOnUIThread(() =>
            {
                if (!_isDisposed) ApplySettingsEditedByHand(fresh);
            });
        }

        /// <summary>
        /// Someone edited config.json and saved it while we're running, so switch over to what they wrote.
        /// Most settings are read straight from the file's values; the rest we keep our own copy of and sync here.
        /// </summary>
        internal void ApplySettingsEditedByHand(AppSettings fresh)
        {
            var old = _settingsService.Settings;
            _settingsService.ReplaceSettings(fresh);

            // Settings we keep our own copy of
            if (_isDoNotDisturbEnabled != fresh.IsDoNotDisturbEnabled)
            {
                _isDoNotDisturbEnabled = fresh.IsDoNotDisturbEnabled;
                _lastDndChange = DateTime.UtcNow;
                _audioService.SetSystemSoundsMute(_isDoNotDisturbEnabled);
            }

            if (_isLoudnessWarningEnabled != fresh.IsLoudnessWarningEnabled)
            {
                _isLoudnessWarningEnabled = fresh.IsLoudnessWarningEnabled;
                if (!_isLoudnessWarningEnabled)
                {
                    ShowLoudnessWarning = false;
                    _highVolumeStartTime = null;
                }
            }

            _showMediaControls = fresh.ShowMediaControls;

            if (_runAtStartup != fresh.RunAtStartup)
            {
                _runAtStartup = fresh.RunAtStartup;
                UpdateStartupShortcut(_runAtStartup);
            }

            SyncList(HiddenApps, fresh.HiddenApps);
            SyncList(AllowedBackgroundApps, fresh.AllowedBackgroundApps);

            // Newly allowed background apps leave the "Background Apps" list. Anything newly hidden or no longer
            // allowed gets moved out of the mixer by the next poll.
            for (int i = SystemBackgroundApps.Count - 1; i >= 0; i--)
            {
                if (fresh.AllowedBackgroundApps.Any(a => string.Equals(a, SystemBackgroundApps[i], StringComparison.OrdinalIgnoreCase)))
                {
                    SystemBackgroundApps.RemoveAt(i);
                }
            }

            // Nicknames
            foreach (var app in Apps)
            {
                string rawName = app.RawProcessName ?? "";
                string name = fresh.AppAliases.TryGetValue(rawName, out var alias) && !string.IsNullOrWhiteSpace(alias)
                    ? alias
                    : app.DisplayName ?? rawName;

                if (app.Name != name)
                {
                    app.AliasChanged -= HandleAliasChanged; // Don't write it straight back to the file
                    app.Name = name;
                    app.AliasChanged += HandleAliasChanged;
                }
            }

            ApplyAppNames();
            if (old.LightweightMode != fresh.LightweightMode) ApplyLightweightMode();
            if (old.MediaBarStyle != fresh.MediaBarStyle) RaiseMediaBarStyleChanged();

            // Everything else is read straight from the settings, so just tell the screen to look again
            OnPropertyChanged(string.Empty);

            // The window listens for these by name
            OnPropertyChanged(nameof(WindowOpacity));
            OnPropertyChanged(nameof(EffectiveWindowOpacity));
            OnPropertyChanged(nameof(ShowOutputDevice));
            OnPropertyChanged(nameof(ShowInputDevice));
            if (old.Theme != fresh.Theme) ThemeChanged?.Invoke(this, fresh.Theme);

            // A new port only matters if the server's on, in which case move it over
            if (old.CompanionServerPort != fresh.CompanionServerPort && _companionServer != null && _companionServer.IsRunning)
            {
                StopCompanionServer();
                _ = StartCompanionServerAsync();
            }
            RaiseCompanionStateChanged();
        }

        private static void SyncList(ObservableCollection<string> target, List<string> source)
        {
            if (target.SequenceEqual(source)) return;

            target.Clear();
            foreach (var item in source) target.Add(item);
        }

        private void HotkeyService_KeyPressed(object? sender, HotkeyEventArgs e)
        {
            // Called on the keyboard hook's own thread, once for every key pressed anywhere in Windows.
            // Decide here, straight away, whether the key is ours (that's what lets e.Handled stop it reaching
            // the app you're in), but leave the actual change to the window's thread.
            HandleHotkey(e);
        }

        private void HandleHotkey(HotkeyEventArgs e)
        {
            string pressedString = ParseHotkeyToString(e.Key, e.Modifiers);

            if (IsRecordingHotkey)
            {
                // Deliberately not marked as handled, so Escape still closes the recording dialog
                RunOnUIThread(() => RecordedHotkeyString = pressedString);
                return;
            }

            // Typing a character with AltGr, or a Windows shortcut, isn't meant for us
            if (e.IsNotForHotkeys) return;

            if (pressedString == InputMuteHotkey)
            {
                RunOnUIThread(ToggleInputMute);
                e.Handled = true;
                return;
            }

            bool isVolumeUp = pressedString == VolumeUpHotkey;
            bool isVolumeDown = pressedString == VolumeDownHotkey;
            bool isMute = pressedString == MuteHotkey;
            if (!isVolumeUp && !isVolumeDown && !isMute) return; // Almost every keystroke stops here

            // Look up the app in front now, rather than trusting the last check: that can be a few
            // seconds old while SoundBar is minimised or in Lightweight mode
            uint activePid = Helpers.WindowHelper.GetForegroundProcessId();
            string activeName = "";
            try
            {
                if (activePid > 0)
                {
                    using var proc = System.Diagnostics.Process.GetProcessById((int)activePid);
                    activeName = proc.ProcessName;
                }
            }
            catch { }

            // The snapshot is a plain copy of the list, so it's safe to read from this thread
            var matches = AppsSnapshot.Where(app => BelongsToProcess(app, activePid, activeName)).ToArray();
            if (matches.Length == 0)
            {
                // The app may have only just started playing, so check now rather than waiting for the next look
                WakePolling();
                return;
            }

            e.Handled = true;
            RunOnUIThread(() =>
            {
                foreach (var activeApp in matches)
                {
                    if (isVolumeUp)
                        activeApp.VolumePercentage = Math.Min(100, activeApp.VolumePercentage + 5);
                    else if (isVolumeDown)
                        activeApp.VolumePercentage = Math.Max(0, activeApp.VolumePercentage - 5);
                    else
                        activeApp.IsMuted = !activeApp.IsMuted;
                }
            });
        }

        private string ParseHotkeyToString(Windows.System.VirtualKey key, HotkeyModifiers modifiers)
        {
            string modStr = "";
            if (modifiers.HasFlag(HotkeyModifiers.Control)) modStr += "Control+";
            if (modifiers.HasFlag(HotkeyModifiers.Alt)) modStr += "Alt+";
            if (modifiers.HasFlag(HotkeyModifiers.Shift)) modStr += "Shift+";

            return modStr + key.ToString();
        }

        public void SetHotkey(string propertyName, string hotkeyString)
        {
            switch (propertyName)
            {
                case "VolumeUpHotkey": VolumeUpHotkey = hotkeyString; break;
                case "VolumeDownHotkey": VolumeDownHotkey = hotkeyString; break;
                case "MuteHotkey": MuteHotkey = hotkeyString; break;
                case "InputMuteHotkey": InputMuteHotkey = hotkeyString; break;
            }
        }

        public string VolumeUpHotkey
        {
            get => _settingsService.Settings.VolumeUpHotkey;
            set
            {
                if (_settingsService.Settings.VolumeUpHotkey != value)
                {
                    _settingsService.Settings.VolumeUpHotkey = value;
                    _settingsService.SaveSettings();
                    OnPropertyChanged();
                }
            }
        }

        public string VolumeDownHotkey
        {
            get => _settingsService.Settings.VolumeDownHotkey;
            set
            {
                if (_settingsService.Settings.VolumeDownHotkey != value)
                {
                    _settingsService.Settings.VolumeDownHotkey = value;
                    _settingsService.SaveSettings();
                    OnPropertyChanged();
                }
            }
        }

        public string MuteHotkey
        {
            get => _settingsService.Settings.MuteHotkey;
            set
            {
                if (_settingsService.Settings.MuteHotkey != value)
                {
                    _settingsService.Settings.MuteHotkey = value;
                    _settingsService.SaveSettings();
                    OnPropertyChanged();
                }
            }
        }

        public string InputMuteHotkey
        {
            get => _settingsService.Settings.InputMuteHotkey;
            set
            {
                if (_settingsService.Settings.InputMuteHotkey != value)
                {
                    _settingsService.Settings.InputMuteHotkey = value;
                    _settingsService.SaveSettings();
                    OnPropertyChanged();
                }
            }
        }

        // Read by the keyboard hook's thread too
        private volatile bool _isRecordingHotkey;
        public bool IsRecordingHotkey
        {
            get => _isRecordingHotkey;
            set
            {
                if (_isRecordingHotkey != value)
                {
                    _isRecordingHotkey = value;
                    OnPropertyChanged();
                    if (value) RecordedHotkeyString = "Listening...";
                }
            }
        }

        private string _recordedHotkeyString = "Listening...";
        public string RecordedHotkeyString
        {
            get => _recordedHotkeyString;
            set
            {
                if (_recordedHotkeyString != value)
                {
                    _recordedHotkeyString = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CanSaveRecordedHotkey));
                    OnPropertyChanged(nameof(RecordedHotkeyHint));
                }
            }
        }

        /// <summary>
        /// Whether the keys just pressed in the hotkey dialog can be saved (they need Ctrl or Alt).
        /// </summary>
        public bool CanSaveRecordedHotkey => IsRecordingHotkey && RecordedHotkeyString != "Listening..." && HotkeyRules.IsAllowed(RecordedHotkeyString);

        /// <summary>
        /// Shown under the keys in the hotkey dialog when they can't be saved.
        /// </summary>
        public string RecordedHotkeyHint =>
            RecordedHotkeyString == "Listening..." || CanSaveRecordedHotkey
                ? ""
                : "Add Ctrl or Alt, so the key still types normally in your apps.";

        private async Task CheckForUpdatesAsync()
        {
            _lastUpdateCheck = DateTime.UtcNow;
            bool hasUpdate = await _updateService.CheckForUpdatesAsync();
#if DEBUG
            // To try out the update dot and dialog, set SOUNDBAR_FAKE_UPDATE=1 before starting a Debug build.
            // It used to always be on, so a Debug build left running offered an update to the version it already was.
            if (Environment.GetEnvironmentVariable("SOUNDBAR_FAKE_UPDATE") == "1") hasUpdate = true;
#endif
            if (hasUpdate)
            {
                RunOnUIThread(() =>
                {
                    LatestVersion = _updateService.LatestVersion;
                    UpdateAvailable = true;
                });
            }
        }

        /// <summary>
        /// Downloads and installs the update. If it works, the app closes and restarts itself.
        /// </summary>
        /// <param name="progress">Told how much has downloaded, from 0 to 1.</param>
        /// <param name="cancellationToken">Cancels the download.</param>
        /// <returns>Null on success or if it was cancelled, otherwise a friendly message explaining what went wrong.</returns>
        public async Task<string?> ApplyUpdate(IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            if (IsUpdating) return null;

            IsUpdating = true;
            try
            {
                await _updateService.DownloadAndApplyUpdateAsync(progress, cancellationToken);
                return null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The user cancelled, so there's nothing to tell them
                return null;
            }
            catch (UpdateFailedException ex)
            {
                System.Diagnostics.Debug.WriteLine($"Update failed: {ex.Message}");
                return ex.Message;
            }
            catch (System.Net.Http.HttpRequestException ex)
            {
                System.Diagnostics.Debug.WriteLine($"Update download failed: {ex.Message}");
                return "Couldn't download the update. Check your internet connection and try again.";
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Update failed: {ex.Message}");
                return "Something went wrong while installing the update. Your current version is untouched.";
            }
            finally
            {
                IsUpdating = false;
            }
        }
        public async Task LoadBackgroundImageAsync()
        {
            try
            {
                // Lightweight mode leaves the picture out, which saves the memory it takes up
                if (LightweightMode)
                {
                    RunOnUIThread(() => BackgroundImage = null);
                    return;
                }

                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string folder = System.IO.Path.Combine(appData, "SoundBar", "Backgrounds");

                if (!System.IO.Directory.Exists(folder))
                {
                    System.IO.Directory.CreateDirectory(folder);
                    RunOnUIThread(() => BackgroundImage = null);
                    return; 
                }

                // Run disk I/O on a background thread
                string? imagePath = await System.Threading.Tasks.Task.Run(() =>
                {
                    var files = System.IO.Directory.GetFiles(folder);
                    return files.FirstOrDefault(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                                     f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                                                     f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                                                     f.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ||
                                                     f.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ||
                                                     f.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase));
                });

                // Lightweight mode may have come on while we were looking
                RunOnUIThread(() => BackgroundImage = LightweightMode ? null : imagePath);
            }
            catch
            {
                RunOnUIThread(() => BackgroundImage = null);
            }
        }

        public void ForceRefreshAudioSessions()
        {
            _audioService.ClearCache();
            AudioAppModel.ClearIconCache();

            // Rebuild every icon from scratch, so a blank one always comes back
            foreach (var app in Apps) app.ReloadIcon();
        }

        public void OpenBackgroundFolder()
        {
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string folder = System.IO.Path.Combine(appData, "SoundBar", "Backgrounds");

                if (!System.IO.Directory.Exists(folder))
                {
                    System.IO.Directory.CreateDirectory(folder);
                }

                using var started = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo()
                {
                    FileName = folder,
                    UseShellExecute = true,
                    Verb = "open"
                });
            }
            catch { }
        }

        public void ReloadBackground()
        {
            _ = LoadBackgroundImageAsync();
        }



        private System.Threading.CancellationTokenSource? _pollingCts;

        // Only touched by the polling loop, which runs one tick at a time
        private uint _lastForegroundPid;
        private string _lastForegroundName = "";

        public void StartPolling()
        {
            _pollingCts = new System.Threading.CancellationTokenSource();
            var token = _pollingCts.Token;

            // Use the .NET Thread Pool instead of dedicating a raw OS thread
            _ = Task.Run(async () =>
            {
                // Loop forever to keep checking for changes
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        // Get lightweight session snapshots from the backend (zero side effects)
                        var sessions = _audioService.GetActiveAudioSessions();

                        // Get System Volume
                        var systemVol = _audioService.GetMasterVolume();

                        // Get Audio Devices
                        var audioDevices = _audioService.GetAudioDevices();

                        // Get Input Devices and Mic Mute status
                        var inputDevices = _audioService.GetInputDevices();
                        bool inputMuted = _audioService.GetInputMute();

                        // Get Do Not Disturb status
                        bool systemDnd = _audioService.GetSystemSoundsMute();

                        // Resolve foreground process name on the background thread (avoids UI-thread Process allocations).
                        // The focused app rarely changes between ticks, so only look the name up when the PID does.
                        uint activePid = Helpers.WindowHelper.GetForegroundProcessId();
                        if (activePid != _lastForegroundPid)
                        {
                            _lastForegroundPid = activePid;
                            _lastForegroundName = "";
                            try
                            {
                                if (activePid > 0)
                                {
                                    using var proc = System.Diagnostics.Process.GetProcessById((int)activePid);
                                    _lastForegroundName = proc.ProcessName;
                                }
                            }
                            catch { }
                        }
                        string activeProcessName = _lastForegroundName;

                        // Pre-calculate dead processes to avoid blocking the UI thread
                        var deadProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var currentAppsSnapshot = AppsSnapshot.ToList();
                        foreach(var app in currentAppsSnapshot)
                        {
                            if (!sessions.Any(x => string.Equals(x.RawProcessName, app.RawProcessName, StringComparison.OrdinalIgnoreCase)))
                            {
                                bool isProcessDead = true;
                                try
                                {
                                    using var p = System.Diagnostics.Process.GetProcessById(app.ProcessId);
                                    if (!p.HasExited && string.Equals(p.ProcessName, app.RawProcessName, StringComparison.OrdinalIgnoreCase))
                                    {
                                        isProcessDead = false;
                                    }
                                }
                                catch { isProcessDead = true; }
                                
                                if (isProcessDead) deadProcesses.Add(app.RawProcessName ?? "");
                            }
                        }

                        // Update UI thread safely
                        RunOnUIThread(() =>
                        {
                            // The window may have closed while this tick was queued
                            if (token.IsCancellationRequested) return;

                            UpdateCollection(sessions, deadProcesses);

                            // Only update Master Volume if user hasn't touched it for 2 seconds
                            if ((DateTime.UtcNow - _lastMasterVolumeChange).TotalSeconds > 2)
                            {
                                // Sync Master Volume (Update backing field to avoid triggering setter loop)
                                if (_masterVolume != systemVol)
                                {
                                    _masterVolume = systemVol;
                                    OnPropertyChanged(nameof(MasterVolume));
                                    OnPropertyChanged(nameof(MasterVolumePercentage));
                                }
                            }

                            // Loudness Warning Logic
                            if (_isLoudnessWarningEnabled)
                            {
                                if (_masterVolume > 0.85f)
                                {
                                    if (_highVolumeStartTime == null)
                                    {
                                        _highVolumeStartTime = DateTime.UtcNow;
                                        _isLoudnessWarningDismissed = false;
                                    }
                                    else if (!_isLoudnessWarningDismissed && !_showLoudnessWarning)
                                    {
                                        // 1 hour (3600 seconds)
                                        if ((DateTime.UtcNow - _highVolumeStartTime.Value).TotalSeconds >= 3600)
                                        {
                                            ShowLoudnessWarning = true;
                                        }
                                    }
                                }
                                else
                                {
                                    _highVolumeStartTime = null;
                                    ShowLoudnessWarning = false;
                                    _isLoudnessWarningDismissed = false;
                                }
                            }

                            // Sync Do Not Disturb status from system (unless the user just flipped it and
                            // Windows hasn't caught up yet, which would make the toggle bounce back)
                            if (_isDoNotDisturbEnabled != systemDnd && (DateTime.UtcNow - _lastDndChange).TotalSeconds > 2)
                            {
                                _isUpdatingDndFromSystem = true;
                                IsDoNotDisturbEnabled = systemDnd;
                                _isUpdatingDndFromSystem = false;

                                // Remember what Windows says, otherwise the next launch would put the old value back
                                _settingsService.Settings.IsDoNotDisturbEnabled = systemDnd;
                                _settingsService.SaveSettings();
                            }

                            // Sync Audio Devices
                            UpdateAudioDevices(audioDevices);

                            // Sync Input Devices
                            UpdateInputDevices(inputDevices);

                            // Sync Mic Mute status from system
                            if (_isInputMuted != inputMuted)
                            {
                                IsInputMuted = inputMuted;
                            }

                            // Update Focus Outline (support multi-process apps like Discord)
                            bool highlight = EnableFocusHighlight && !LightweightMode;
                            foreach (var app in Apps)
                            {
                                bool isMatch = BelongsToProcess(app, activePid, activeProcessName);
                                app.IsFocused = isMatch;
                                app.IsHighlightVisible = isMatch && highlight;
                            }
                        });
                    }
                    catch (System.Exception)
                    {
                        // Ignore errors for now
                    }

                    try
                    {
                        // Wait until the next check is due, or until something needs it sooner
                        // (Windows announcing a change, the window coming back from minimised, a phone connecting,
                        // a setting changing). Several wake-ups close together only cause one check.
                        long checkedAt = Environment.TickCount64;
                        if (await _pollingWake.WaitAsync(RefreshIntervalNowMs, token))
                        {
                            long sinceLast = Environment.TickCount64 - checkedAt;
                            if (sinceLast < MinimumCheckGapMs) await Task.Delay((int)(MinimumCheckGapMs - sinceLast), token);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            });
        }

        /// <summary>
        /// Whether a listed app belongs to the given process. Apps like Discord play sound from a helper
        /// process, so a matching name counts as well as the same process ID.
        /// </summary>
        internal static bool BelongsToProcess(AudioAppModel app, uint processId, string processName)
        {
            if (processId == 0) return false;
            if (app.ProcessId == processId) return true;
            if (string.IsNullOrEmpty(processName) || string.IsNullOrEmpty(app.RawProcessName)) return false;

            string rawNoExt = app.RawProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? app.RawProcessName.Substring(0, app.RawProcessName.Length - 4)
                : app.RawProcessName;
            return rawNoExt.Equals(processName, StringComparison.OrdinalIgnoreCase);
        }

        private void HandleAliasChanged(string rawProcessName, string newAlias)
        {
            if (string.IsNullOrEmpty(rawProcessName)) return;

            if (string.IsNullOrWhiteSpace(newAlias))
            {
                // Revert to original display name if cleared
                _settingsService.Settings.AppAliases.Remove(rawProcessName);
                
                var app = Apps.FirstOrDefault(a => string.Equals(a.RawProcessName, rawProcessName, StringComparison.OrdinalIgnoreCase));
                if (app != null)
                {
                    // Execute on the next UI tick so the TextBox has finished its TwoWay update
                    RunOnUIThread(() =>
                    {
                        app.AliasChanged -= HandleAliasChanged; // Temporarily unsubscribe to prevent loop
                        app.Name = app.DisplayName;
                        app.AliasChanged += HandleAliasChanged;
                    });
                }
            }
            else
            {
                _settingsService.Settings.AppAliases[rawProcessName] = newAlias;
            }
            _settingsService.SaveSettings();
        }

        private void UpdateCollection(List<AudioSessionData> latestSessions, HashSet<string> deadProcesses)
        {
            // Remove apps that are no longer running
            // Loop backwards so we can remove items safely
            for (int i = Apps.Count - 1; i >= 0; i--)
            {
                var existingApp = Apps[i];

                // If existing app is not in the new list (match by RawProcessName since DisplayName can change and Name is now an alias)
                if (!latestSessions.Any(x => string.Equals(x.RawProcessName, existingApp.RawProcessName, StringComparison.OrdinalIgnoreCase)))
                {
                    bool isProcessDead = deadProcesses.Contains(existingApp.RawProcessName ?? "");

                    if (isProcessDead)
                    {
                        var appToRemove = Apps[i];
                        appToRemove.AliasChanged -= HandleAliasChanged;
                        Apps.RemoveAt(i);
                        appToRemove.Dispose();
                    }
                    else
                    {
                        existingApp.IsSessionAlive = false;
                    }
                }
            }

            // Add new apps or update existing ones
            foreach (var sessionData in latestSessions)
            {
                if (string.IsNullOrEmpty(sessionData.DisplayName)) continue;

                if (sessionData.IsBackgroundApp)
                {
                    // If it's a background app but not allowed, add to system list and skip
                    if (!AllowedBackgroundApps.Any(a => string.Equals(a, sessionData.DisplayName, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!SystemBackgroundApps.Any(a => string.Equals(a, sessionData.DisplayName, StringComparison.OrdinalIgnoreCase)))
                        {
                            SystemBackgroundApps.Add(sessionData.DisplayName);
                        }
                        
                        // Remove from active Apps if it was previously there
                        var existingBg = Apps.FirstOrDefault(a => string.Equals(a.RawProcessName, sessionData.RawProcessName, StringComparison.OrdinalIgnoreCase));
                        if (existingBg != null)
                        {
                            existingBg.AliasChanged -= HandleAliasChanged;
                            Apps.Remove(existingBg);
                            existingBg.Dispose();
                        }
                        
                        continue;
                    }
                }

                // Skip if this app is hidden by the user
                if (HiddenApps.Any(a => string.Equals(a, sessionData.DisplayName, StringComparison.OrdinalIgnoreCase)))
                {
                    var existingHidden = Apps.FirstOrDefault(a => string.Equals(a.RawProcessName, sessionData.RawProcessName, StringComparison.OrdinalIgnoreCase));
                    if (existingHidden != null)
                    {
                        existingHidden.AliasChanged -= HandleAliasChanged;
                        Apps.Remove(existingHidden);
                        existingHidden.Dispose();
                    }
                    continue;
                }

                // If this app is not in our current UI list, create a new AudioAppModel for it
                if (!Apps.Any(x => string.Equals(x.RawProcessName, sessionData.RawProcessName, StringComparison.OrdinalIgnoreCase)))
                {
                    // Check if there is a saved alias
                    string aliasName = _settingsService.Settings.AppAliases.TryGetValue(sessionData.RawProcessName ?? "", out var alias) ? alias : sessionData.DisplayName;

                    // ONLY place where AudioAppModel is created — for genuinely new apps
                    var newApp = new AudioAppModel(_audioService)
                    {
                        ProcessId = sessionData.ProcessId,
                        IsBackgroundApp = sessionData.IsBackgroundApp,
                        DisplayName = sessionData.DisplayName,
                        RawProcessName = sessionData.RawProcessName,
                        IconPath = sessionData.IconPath
                    };
                    
                    // Set Name BEFORE assigning AliasChanged so the initial set
                    // doesn't trigger a save to config.json for every app
                    newApp.Name = aliasName;
                    newApp.AliasChanged = HandleAliasChanged;
                    newApp.ShowName = _settingsService.Settings.ShowAppNames;

                    // Set volume/mute via backing fields to avoid triggering OS write-back
                    newApp.SyncVolumeFromOS(sessionData.Volume);
                    newApp.SyncMuteFromOS(sessionData.IsMuted);

                    Apps.Add(newApp);
                    _ = newApp.LoadIconAsync(); // Fire and forget
                }
                else
                {
                    // Update existing app (match by RawProcessName)
                    var existingApp = Apps.First(x => string.Equals(x.RawProcessName, sessionData.RawProcessName, StringComparison.OrdinalIgnoreCase));

                    // Check if the session just came back to life after being destroyed (e.g. tabbing back into a game)
                    if (!existingApp.IsSessionAlive)
                    {
                        existingApp.IsSessionAlive = true;
                        existingApp.ProcessId = sessionData.ProcessId;
                        existingApp.RawProcessName = sessionData.RawProcessName;
                        
                        // Push our cached UI volume down to the new audio session
                        existingApp.PushVolumeToOS();
                    }
                    else if ((DateTime.UtcNow - existingApp.LastModified).TotalSeconds > 2)
                    {
                        // Sync the volume from the OS (only if user hasn't recently moved the slider)
                        // Use SyncFromOS methods to avoid writing back to the OS
                        existingApp.SyncVolumeFromOS(sessionData.Volume);
                        existingApp.SyncMuteFromOS(sessionData.IsMuted);
                    }

                    // If the icon didn't load first time, try again now and then (does nothing once it has one)
                    existingApp.RetryIconIfMissing(sessionData.IconPath);
                }
            }

            // The Background Apps list is for what's running now, so let go of apps that have closed
            // or opened a window since (those are in the mixer now)
            for (int i = SystemBackgroundApps.Count - 1; i >= 0; i--)
            {
                string name = SystemBackgroundApps[i];
                if (!latestSessions.Any(s => s.IsBackgroundApp && string.Equals(s.DisplayName, name, StringComparison.OrdinalIgnoreCase)))
                {
                    SystemBackgroundApps.RemoveAt(i);
                }
            }

            AppsSnapshot = Apps.ToArray();
        }

        // Hides an app from the main view
        public void HideApp(string appName)
        {
            if (string.IsNullOrEmpty(appName) || HiddenApps.Any(a => string.Equals(a, appName, StringComparison.OrdinalIgnoreCase))) return;

            HiddenApps.Add(appName);
            _settingsService.Settings.HiddenApps = HiddenApps.ToList();

            // Ensure mutual exclusivity: remove from AllowedBackgroundApps if present
            var existingBg = AllowedBackgroundApps.FirstOrDefault(a => string.Equals(a, appName, StringComparison.OrdinalIgnoreCase));
            if (existingBg != null)
            {
                AllowedBackgroundApps.Remove(existingBg);
                _settingsService.Settings.AllowedBackgroundApps = AllowedBackgroundApps.ToList();
            }

            _settingsService.SaveSettings();

            // Check if it's currently in the Apps list and remove it
            var appToRemove = Apps.FirstOrDefault(a => string.Equals(a.DisplayName, appName, StringComparison.OrdinalIgnoreCase));
            if (appToRemove != null)
            {
                appToRemove.AliasChanged -= HandleAliasChanged;
                Apps.Remove(appToRemove);
                appToRemove.Dispose();
                AppsSnapshot = Apps.ToArray(); // So the hotkeys stop acting on it straight away
            }
        }

        // Unhides an app
        public void UnhideApp(string appName)
        {
            var existing = HiddenApps.FirstOrDefault(a => string.Equals(a, appName, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                HiddenApps.Remove(existing);
                _settingsService.Settings.HiddenApps = HiddenApps.ToList();
                _settingsService.SaveSettings();
            }
        }

        // Allows a system background app to be shown
        public void AllowBackgroundApp(string appName)
        {
            if (string.IsNullOrEmpty(appName) || AllowedBackgroundApps.Any(a => string.Equals(a, appName, StringComparison.OrdinalIgnoreCase))) return;

            AllowedBackgroundApps.Add(appName);
            _settingsService.Settings.AllowedBackgroundApps = AllowedBackgroundApps.ToList();

            // Ensure mutual exclusivity: remove from HiddenApps if present
            var existingHidden = HiddenApps.FirstOrDefault(a => string.Equals(a, appName, StringComparison.OrdinalIgnoreCase));
            if (existingHidden != null)
            {
                HiddenApps.Remove(existingHidden);
                _settingsService.Settings.HiddenApps = HiddenApps.ToList();
            }

            _settingsService.SaveSettings();

            var existing = SystemBackgroundApps.FirstOrDefault(a => string.Equals(a, appName, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                SystemBackgroundApps.Remove(existing);
            }
        }

        /// <summary>
        /// Opens the Windows System Sounds control panel so the user
        /// can manage sound schemes and programme event sounds.
        /// </summary>
        public void OpenSystemSounds()
        {
            try
            {
                using var started = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "rundll32.exe",
                    Arguments = "shell32.dll,Control_RunDLL mmsys.cpl,,2",
                    UseShellExecute = false
                });
            }
            catch { }
        }

        // --- View Modes ---
        private bool _isMusicPlayerMode = false;
        public bool IsMusicPlayerMode
        {
            get => _isMusicPlayerMode;
            set
            {
                if (_isMusicPlayerMode != value)
                {
                    _isMusicPlayerMode = value;
                    if (value)
                    {
                        // Only one view at a time
                        IsCompanionViewMode = false;
                        IsBluetoothViewMode = false;
                    }

                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MusicPlayerViewVisibility));
                    OnPropertyChanged(nameof(MixerViewVisibility));
                }
            }
        }

        private bool _isCompanionViewMode = false;
        public bool IsCompanionViewMode
        {
            get => _isCompanionViewMode;
            set
            {
                if (_isCompanionViewMode != value)
                {
                    _isCompanionViewMode = value;
                    if (value)
                    {
                        // Only one view at a time
                        IsMusicPlayerMode = false;
                        IsBluetoothViewMode = false;
                    }

                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CompanionViewVisibility));
                    OnPropertyChanged(nameof(MixerViewVisibility));
                }
            }
        }

        private bool _isBluetoothViewMode = false;
        /// <summary>
        /// The Bluetooth page. Its view model only exists while the page is open,
        /// so the device watchers it runs stop as soon as you leave.
        /// </summary>
        public bool IsBluetoothViewMode
        {
            get => _isBluetoothViewMode;
            set
            {
                if (_isBluetoothViewMode == value || _isDisposed) return;

                _isBluetoothViewMode = value;

                if (value)
                {
                    // Only one view at a time
                    IsMusicPlayerMode = false;
                    IsCompanionViewMode = false;

                    // Made before the page appears, so the page has something to show from the start
                    Bluetooth = new BluetoothViewModel(_dispatcherQueue);
                    _ = Bluetooth.InitializeAsync();
                }

                OnPropertyChanged();
                OnPropertyChanged(nameof(BluetoothViewVisibility));
                OnPropertyChanged(nameof(MixerViewVisibility));

                if (!value) CloseBluetooth();
            }
        }

        // --- Settings page groups that can be folded away ---

        public bool IsSettingsGroupFolded(string group) =>
            _settingsService.Settings.FoldedSettingsGroups.Contains(group, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Remembers whether a settings group is folded, so it stays that way next time.
        /// </summary>
        public void SetSettingsGroupFolded(string group, bool folded)
        {
            var folds = _settingsService.Settings.FoldedSettingsGroups;
            bool isFolded = IsSettingsGroupFolded(group);
            if (folded == isFolded) return;

            if (folded) folds.Add(group);
            else folds.RemoveAll(g => string.Equals(g, group, StringComparison.OrdinalIgnoreCase));

            _settingsService.SaveSettings();
        }

        // --- Settings page headings that include a count ---

        public string HiddenAppsTitle => $"Hidden Apps ({HiddenApps.Count})";

        public string BackgroundAppsTitle => $"Background Apps ({SystemBackgroundApps.Count})";

        private void HiddenApps_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
            OnPropertyChanged(nameof(HiddenAppsTitle));

        private void SystemBackgroundApps_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
            OnPropertyChanged(nameof(BackgroundAppsTitle));

        private BluetoothViewModel? _bluetooth;
        public BluetoothViewModel? Bluetooth
        {
            get => _bluetooth;
            private set
            {
                if (ReferenceEquals(_bluetooth, value)) return;
                _bluetooth = value;
                OnPropertyChanged();
            }
        }

        private void CloseBluetooth()
        {
            // Disposed while the page is still listening, so it hears that searching and loading have stopped
            // (and switches their animations off) before it lets go
            var bluetooth = Bluetooth;
            bluetooth?.Dispose();
            Bluetooth = null;
        }

        /// <summary>
        /// Windows' own Bluetooth page, for anything ours doesn't cover.
        /// </summary>
        public void OpenBluetoothSettings() => OpenInBrowser("ms-settings:bluetooth");

        public Microsoft.UI.Xaml.Visibility MusicPlayerViewVisibility => IsMusicPlayerMode ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        public Microsoft.UI.Xaml.Visibility CompanionViewVisibility => IsCompanionViewMode ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        public Microsoft.UI.Xaml.Visibility BluetoothViewVisibility => IsBluetoothViewMode ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        public Microsoft.UI.Xaml.Visibility MixerViewVisibility => (IsMusicPlayerMode || IsCompanionViewMode || IsBluetoothViewMode) ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        
        // Companion Server UI states (Power button vs QR code)
        public Microsoft.UI.Xaml.Visibility CompanionPowerButtonVisibility => IsCompanionServerRunning ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        public Microsoft.UI.Xaml.Visibility CompanionActiveUiVisibility => IsCompanionServerRunning ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        private string _currentSongTitle = "Not Playing";
        public string CurrentSongTitle
        {
            get => _currentSongTitle;
            set
            {
                if (_currentSongTitle != value)
                {
                    _currentSongTitle = value;
                    OnPropertyChanged();
                }
            }
        }

        private string _currentSongArtist = string.Empty;
        public string CurrentSongArtist
        {
            get => _currentSongArtist;
            set
            {
                if (_currentSongArtist != value)
                {
                    _currentSongArtist = value;
                    OnPropertyChanged();
                }
            }
        }

        private Microsoft.UI.Xaml.Media.ImageSource? _currentSongThumbnail;
        public Microsoft.UI.Xaml.Media.ImageSource? CurrentSongThumbnail
        {
            get => _currentSongThumbnail;
            set
            {
                if (_currentSongThumbnail != value)
                {
                    _currentSongThumbnail = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(FallbackIconVisibility));
                }
            }
        }

        public Microsoft.UI.Xaml.Visibility FallbackIconVisibility => CurrentSongThumbnail == null ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

        // --- Timeline & Scrubbing ---
        private DispatcherTimer? _progressTimer;
        private TimeSpan _basePosition;
        private DateTimeOffset _lastUpdatedTime;
        private bool _isPlaying;
        public bool IsUserScrubbing { get; set; }

        private double _currentSongPositionSeconds;
        public double CurrentSongPositionSeconds
        {
            get => _currentSongPositionSeconds;
            set
            {
                if (_currentSongPositionSeconds != value)
                {
                    _currentSongPositionSeconds = value;
                    OnPropertyChanged();
                    CurrentSongPositionText = Helpers.TimeSpanConverter.Format(value); // Shows hours for long videos, rather than 1:05:00 as "5:00"
                }
            }
        }

        /// <summary>
        /// Whether the song position bar can be moved. Live streams report no length, so there's nowhere to move to.
        /// </summary>
        public bool CanSeek => _currentSongDurationSeconds > 0;

        private double _currentSongDurationSeconds = 1;
        public double CurrentSongDurationSeconds
        {
            get => _currentSongDurationSeconds;
            set
            {
                if (_currentSongDurationSeconds != value)
                {
                    _currentSongDurationSeconds = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CanSeek));
                    CurrentSongDurationText = Helpers.TimeSpanConverter.Format(value);
                }
            }
        }

        private string _currentSongPositionText = "0:00";
        public string CurrentSongPositionText
        {
            get => _currentSongPositionText;
            set
            {
                if (_currentSongPositionText != value)
                {
                    _currentSongPositionText = value;
                    OnPropertyChanged();
                }
            }
        }

        private string _currentSongDurationText = "0:00";
        public string CurrentSongDurationText
        {
            get => _currentSongDurationText;
            set
            {
                if (_currentSongDurationText != value)
                {
                    _currentSongDurationText = value;
                    OnPropertyChanged();
                }
            }
        }

        private void MediaInfoService_TimelineInfoChanged(object? sender, TimelineInfoEventArgs e)
        {
            RunOnUIThread(() =>
            {
                _basePosition = e.Position;
                _lastUpdatedTime = e.LastUpdatedTime;
                _isPlaying = e.IsPlaying;
                IsMediaPlaying = e.IsPlaying;
                
                CurrentSongDurationSeconds = e.EndTime.TotalSeconds;
                
                if (!IsUserScrubbing)
                {
                    CurrentSongPositionSeconds = e.Position.TotalSeconds;
                }

                UpdateProgressTimer();
            });
        }

        /// <summary>
        /// Moves the song's position bar along while music plays. Nobody can see it while the window is
        /// minimised, so it stops then (and jumps to the right place when it's back). Lightweight mode moves
        /// it once a second instead of twice.
        /// </summary>
        private void UpdateProgressTimer()
        {
            if (_progressTimer == null) return;

            var interval = TimeSpan.FromMilliseconds(LightweightMode ? 1000 : 500);
            if (_progressTimer.Interval != interval) _progressTimer.Interval = interval;

            bool shouldRun = _isPlaying && !_isWindowMinimised;
            if (shouldRun && !_progressTimer.IsEnabled)
            {
                ProgressTimer_Tick(null, EventArgs.Empty); // Catch up straight away rather than on the next tick
                _progressTimer.Start();
            }
            else if (!shouldRun && _progressTimer.IsEnabled)
            {
                _progressTimer.Stop();
            }
        }

        private void ProgressTimer_Tick(object? sender, object e)
        {
            if (!IsUserScrubbing && _isPlaying)
            {
                var timeSinceUpdate = DateTimeOffset.Now - _lastUpdatedTime;
                var currentPosition = _basePosition + timeSinceUpdate;
                if (currentPosition.TotalSeconds <= CurrentSongDurationSeconds)
                {
                    CurrentSongPositionSeconds = currentPosition.TotalSeconds;
                }
            }
        }

        public void SeekToScrubPosition()
        {
            var seekPosition = TimeSpan.FromSeconds(CurrentSongPositionSeconds);
            // Update base position immediately so ProgressTimer_Tick doesn't
            // snap the slider back to the old position before the OS reports the new one
            _basePosition = seekPosition;
            _lastUpdatedTime = DateTimeOffset.Now;
            _ = _mediaInfoService.SeekAsync(seekPosition);
        }

        // Versions before 4.2.0 saved the artwork to Temp; it's shown straight from memory now
        private const string ThumbnailFilePrefix = "SoundBar_Thumbnail_";

        /// <summary>
        /// The most pixels we decode the artwork's shorter side to. It's shown at most 280 wide, so this is
        /// still sharp at 200% display scaling, while a 3000×3000 cover (some music files have them) takes
        /// about 1.4 MB of memory instead of 36 MB.
        /// </summary>
        internal const int ThumbnailDecodeSize = 600;

        // Bumped on every media change, so a slow artwork load can't overwrite a newer song's art
        private int _thumbnailVersion;
        private byte[]? _currentThumbnailBytes;

        /// <summary>Plays or pauses the player shown in the music player (or the media key, if there's none).</summary>
        public void MediaPlayPause() => _ = _mediaInfoService.PlayPauseAsync();

        /// <summary>Next track in the player shown in the music player.</summary>
        public void MediaNext() => _ = _mediaInfoService.NextAsync();

        /// <summary>Previous track in the player shown in the music player.</summary>
        public void MediaPrevious() => _ = _mediaInfoService.PreviousAsync();

        private void MediaInfoService_MediaInfoChanged(object? sender, MediaInfoEventArgs e)
        {
            RunOnUIThread(() => _ = UpdateNowPlayingAsync(e));
        }

        private async Task UpdateNowPlayingAsync(MediaInfoEventArgs e)
        {
            int version = ++_thumbnailVersion;

            CurrentSongTitle = string.IsNullOrEmpty(e.Title) ? "Not Playing" : e.Title;
            CurrentSongArtist = e.Artist;
            if (string.IsNullOrEmpty(e.Title)) IsMediaPlaying = false; // The player closed, so there's nothing to pause

            byte[]? bytes = e.Thumbnail;
            if (bytes == null)
            {
                SetThumbnail(null, null);
                return;
            }

            // Players often announce the same track several times (title first, artwork after).
            // Same picture as before means there's nothing to reload.
            if (_currentThumbnailBytes != null && CurrentSongThumbnail != null && bytes.AsSpan().SequenceEqual(_currentThumbnailBytes))
                return;

            Microsoft.UI.Xaml.Media.Imaging.BitmapImage image;
            try
            {
                image = await CreateThumbnailImageAsync(bytes);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Couldn't show the album art: {ex.Message}");
                if (version == _thumbnailVersion) SetThumbnail(null, null);
                return;
            }

            // A newer song turned up while we were decoding, so this picture is already out of date
            if (version != _thumbnailVersion || _isDisposed) return;

            SetThumbnail(image, bytes);
        }

        /// <summary>
        /// Turns the artwork into something the window can show, shrinking big covers on the way in.
        /// Must be called on the UI thread.
        /// </summary>
        private static async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage> CreateThumbnailImageAsync(byte[] bytes)
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }

            var image = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            try
            {
                // Only reads the picture's header, so it's quick
                stream.Seek(0);
                var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                uint width = decoder.OrientedPixelWidth, height = decoder.OrientedPixelHeight;

                // The artwork fills a square, so it's the shorter side that has to be big enough.
                // Setting just one side keeps the shape. Small pictures are left alone rather than blown up.
                if (Math.Min(width, height) > ThumbnailDecodeSize)
                {
                    if (width <= height) image.DecodePixelWidth = ThumbnailDecodeSize;
                    else image.DecodePixelHeight = ThumbnailDecodeSize;
                }
            }
            catch
            {
                // Couldn't read the header, so let the image work it out at full size
            }

            stream.Seek(0);
            await image.SetSourceAsync(stream);
            return image;
        }

        private void SetThumbnail(Microsoft.UI.Xaml.Media.ImageSource? image, byte[]? bytes)
        {
            _currentThumbnailBytes = bytes;
            CurrentSongThumbnail = image;
        }

        private static void TryDeleteFile(string path)
        {
            try { System.IO.File.Delete(path); } catch { }
        }

        /// <summary>
        /// Clears out artwork files that versions before 4.2.0 saved to Temp and left behind if they were
        /// closed unexpectedly.
        /// </summary>
        private static void DeleteLeftoverThumbnails()
        {
            // Temp can be huge, so do it in the background. Anything written after we start is this
            // session's own artwork and gets left alone.
            DateTime startedAt = DateTime.UtcNow;
            _ = Task.Run(() =>
            {
                try
                {
                    foreach (var file in System.IO.Directory.EnumerateFiles(System.IO.Path.GetTempPath(), $"{ThumbnailFilePrefix}*.png"))
                    {
                        if (System.IO.File.GetLastWriteTimeUtc(file) < startedAt) TryDeleteFile(file);
                    }
                }
                catch { }
            });
        }

        // Standard for MVVM updates
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        private void UpdateAudioDevices(List<AudioDeviceModel> latestDevices)
        {
            // Simple sync: just rebuild if counts differ or default changed, to avoid heavy UI churn.
            // A more complex sync could match IDs.
            bool needsRebuild = false;

            if (AudioDevices.Count != latestDevices.Count)
            {
                needsRebuild = true;
            }
            else
            {
                for (int i = 0; i < latestDevices.Count; i++)
                {
                    if (AudioDevices[i].Id != latestDevices[i].Id || AudioDevices[i].IsDefault != latestDevices[i].IsDefault)
                    {
                        needsRebuild = true;
                        break;
                    }
                }
            }

            if (needsRebuild)
            {
                _isUpdatingDeviceFromSystem = true;
                AudioDevices.Clear();
                AudioDeviceModel? newDefault = null;

                foreach (var device in latestDevices)
                {
                    AudioDevices.Add(device);
                    if (device.IsDefault)
                    {
                        newDefault = device;
                    }
                }

                if (newDefault != null && (SelectedAudioDevice == null || SelectedAudioDevice.Id != newDefault.Id))
                {
                    SelectedAudioDevice = newDefault;
                }
                else if (latestDevices.Count == 0 && SelectedAudioDevice != null)
                {
                    // No devices available — clear selection so placeholder text is shown
                    SelectedAudioDevice = null;
                }
                _isUpdatingDeviceFromSystem = false;
                AudioDevicesSnapshot = AudioDevices.ToArray();
            }
        }

        public void CreateDesktopShortcut()
        {
            try
            {
                string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                SaveShortcut(
                    System.IO.Path.Combine(desktopPath, "SoundBar.lnk"),
                    System.IO.Path.GetDirectoryName(Environment.ProcessPath),
                    "SoundBar Audio Mixer",
                    System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "SoundBar.ico"));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Failed to create shortcut: " + ex.Message);
            }
        }

        public void OpenSettingsFile()
        {
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string folder = System.IO.Path.Combine(appData, "SoundBar");
                string filePath = System.IO.Path.Combine(folder, "config.json");
                
                if (System.IO.File.Exists(filePath))
                {
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = filePath,
                        UseShellExecute = true
                    };
                    using var started = System.Diagnostics.Process.Start(psi);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to open config file: {ex.Message}");
            }
        }

        public const string ReadmeUrl = "https://github.com/levon2805/SoundBar#readme";

        public void OpenReleaseNotes() => OpenInBrowser($"https://github.com/levon2805/SoundBar/releases/tag/{UpdateService.CurrentVersion}");

        /// <summary>
        /// Opens the user guide (the README on GitHub), which walks through every feature with pictures.
        /// </summary>
        public void OpenReadme() => OpenInBrowser(ReadmeUrl);

        private static void OpenInBrowser(string url)
        {
            try
            {
                // Process.Start hands back a Process for the browser, which we don't need to keep hold of
                using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to open {url}: {ex.Message}");
            }
        }

        private volatile bool _isDisposed;

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            _updateCheckTimer?.Dispose();
            _updateCheckTimer = null;

            _changeWatcher?.Dispose();
            _changeWatcher = null;

            // Don't lose a slider change that was still waiting to be saved
            if (_isSettingsSavePending)
            {
                _isSettingsSavePending = false;
                _settingsService.SaveSettings();
            }

            _companionServer?.Dispose();
            _companionServer = null;

            // Stops any Bluetooth device watchers if the window closes with the Bluetooth page open
            var bluetooth = _bluetooth;
            _bluetooth = null;
            bluetooth?.Dispose();

            _settingsService.ChangedExternally -= SettingsService_ChangedExternally;

            HiddenApps.CollectionChanged -= HiddenApps_CollectionChanged;
            SystemBackgroundApps.CollectionChanged -= SystemBackgroundApps_CollectionChanged;

            _pollingCts?.Cancel();
            _pollingCts?.Dispose();
            _pollingCts = null;

            _masterVolumeDebounce?.Cancel();
            _masterVolumeDebounce?.Dispose();
            _masterVolumeDebounce = null;

            if (_progressTimer != null)
            {
                _progressTimer.Tick -= ProgressTimer_Tick;
                _progressTimer.Stop();
            }

            if (_mediaInfoService != null)
            {
                _mediaInfoService.MediaInfoChanged -= MediaInfoService_MediaInfoChanged;
                _mediaInfoService.TimelineInfoChanged -= MediaInfoService_TimelineInfoChanged;
                _mediaInfoService.Dispose();
            }

            if (_hotkeyService != null)
            {
                _hotkeyService.KeyPressed -= HotkeyService_KeyPressed;
                _hotkeyService.Dispose();
            }

            // Dispose all AudioAppModels to cancel any in-flight debounce tasks
            foreach (var app in Apps)
            {
                app.Dispose();
            }

            if (_audioService is IDisposable disposable)
            {
                disposable.Dispose();
            }

            if (_updateService is IDisposable updateDisposable)
            {
                updateDisposable.Dispose();
            }

            // Let go of the album art
            _currentThumbnailBytes = null;
            _currentSongThumbnail = null;
        }
    }
}


