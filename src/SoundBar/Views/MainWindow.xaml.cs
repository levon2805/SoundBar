using SoundBar.Models;
using SoundBar.Services;
using SoundBar.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Runtime.InteropServices;
using Windows.Graphics;
using WinRT.Interop;

using SoundBar.Helpers;

namespace SoundBar.Views
{
    /// <summary>
    /// The main window of our application where all the action happens.
    /// It handles all the UI interactions, dragging, and passing commands down to the ViewModel.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        /// <summary>
        /// Our connection to the brains of the operation.
        /// </summary>
        public MainViewModel ViewModel { get; }

        private readonly SettingsService _settingsService;
        private AppWindow _appWindow;
        private IntPtr _hWnd;
        private MinimumWindowSize? _minimumSize;

        /// <summary>
        /// What the user wants the pin to be. We track this ourselves rather than asking Windows,
        /// because Windows can briefly disagree during startup.
        /// </summary>
        private bool _isPinned;
/// <summary>
        /// Sets up the window, wires up the ViewModel, and restores our saved settings.
        /// </summary>
        public MainWindow()
        {
            try
            {
                this.InitializeComponent();

                _settingsService = new SettingsService();
                ViewModel = new MainViewModel(_settingsService);
                ((FrameworkElement)this.Content).DataContext = ViewModel;

                // Hide the top-bar DND button since we moved it into settings
                DndToggleButton.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            }
            catch (Exception ex)
            {
#if DEBUG
                var localFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                System.IO.File.WriteAllText(System.IO.Path.Combine(localFolder, "soundbar_crash_log.txt"), ex.ToString());
#endif
                throw;
            }

            // Apply initial theme and listen for changes
            ApplyTheme(ViewModel.SelectedTheme);
            ViewModel.ThemeChanged += ViewModel_ThemeChanged;
            ViewModel.DeviceSwitchFailed += ViewModel_DeviceSwitchFailed;

            // Handle layout changes for I/O strip
            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            UpdateIODeviceLayout(); // Initial setup

            // Title bar is configured in RestoreWindowPosition()

            IntPtr hWnd = WindowNative.GetWindowHandle(this);
            _hWnd = hWnd;
            _minimumSize = new MinimumWindowSize(hWnd); // Too thin and the buttons pile on top of each other
            WindowId wndId = Win32Interop.GetWindowIdFromWindow(hWnd);
            _appWindow = AppWindow.GetFromWindowId(wndId);
            
            this.Title = "SoundBar";
            _appWindow.Title = "SoundBar";

            // We do NOT use _appWindow.SetIcon() here.
            // WinUI 3 has a bug where setting the icon dynamically forces a UWP "plate" (white square) behind the taskbar icon.
            // The taskbar button pulls the transparent SoundBar.ico straight from the .exe, but the hover preview
            // and Alt+Tab ask the window itself, so we hand it the same icon the old-fashioned Win32 way.
            ApplyWindowIcon();

            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsMaximizable = false;
                presenter.IsResizable = true;
                presenter.SetBorderAndTitleBar(true, false);
            }

            this.Activated += MainWindow_Activated;
            RestoreWindowPosition();
            ApplyWindowOpacity(ViewModel.EffectiveWindowOpacity);

            // Reload the background at a bigger size if the window outgrows it (see LoadBackgroundAsync)
            _backgroundResizeTimer = DispatcherQueue.CreateTimer();
            _backgroundResizeTimer.Interval = TimeSpan.FromMilliseconds(300);
            _backgroundResizeTimer.IsRepeating = false;
            _backgroundResizeTimer.Tick += BackgroundResizeTimer_Tick;
            _appWindow.Changed += AppWindow_Changed;
            _ = LoadBackgroundAsync();

            // Apply edits made to config.json while we're running, instead of overwriting them on our next save
            _settingsService.StartWatchingForExternalChanges();
        }

        private void BackgroundResizeTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
        {
            _ = LoadBackgroundAsync();
        }

        /// <summary>
        /// Gives the window its small and large icons, sized for the monitor it's on. Without these
        /// the taskbar hover preview and Alt+Tab show the default blank application icon.
        /// The icons stay alive as long as the window does, and Windows frees them when we exit.
        /// </summary>
        private void ApplyWindowIcon()
        {
            try
            {
                uint dpi = NativeMethods.GetDpiForWindow(_hWnd);
                if (dpi == 0) dpi = 96;

                IntPtr small = LoadAppIcon(NativeMethods.SM_CXSMICON, NativeMethods.SM_CYSMICON, dpi);
                IntPtr big = LoadAppIcon(NativeMethods.SM_CXICON, NativeMethods.SM_CYICON, dpi);

                if (small != IntPtr.Zero)
                    NativeMethods.SendMessage(_hWnd, NativeMethods.WM_SETICON, (IntPtr)NativeMethods.ICON_SMALL, small);
                if (big != IntPtr.Zero)
                    NativeMethods.SendMessage(_hWnd, NativeMethods.WM_SETICON, (IntPtr)NativeMethods.ICON_BIG, big);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Couldn't set the window icon: {ex.Message}");
            }
        }

        private static IntPtr LoadAppIcon(int widthMetric, int heightMetric, uint dpi)
        {
            int cx = NativeMethods.GetSystemMetricsForDpi(widthMetric, dpi);
            int cy = NativeMethods.GetSystemMetricsForDpi(heightMetric, dpi);

            // The icon baked into SoundBar.exe, picking the best-matching size from the .ico
            IntPtr icon = NativeMethods.LoadImage(NativeMethods.GetModuleHandle(null), (IntPtr)NativeMethods.AppIconResourceId, NativeMethods.IMAGE_ICON, cx, cy, 0);
            if (icon != IntPtr.Zero) return icon;

            // Fall back to the copy that ships next to the exe
            string icoPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "SoundBar.ico");
            return System.IO.File.Exists(icoPath)
                ? NativeMethods.LoadImage(IntPtr.Zero, icoPath, NativeMethods.IMAGE_ICON, cx, cy, NativeMethods.LR_LOADFROMFILE)
                : IntPtr.Zero;
        }

        // --- Custom Background ---

        /// <summary>
        /// How much bigger than the window we make the background, so small resizes don't need a reload.
        /// </summary>
        private const double BackgroundHeadroom = 1.25;

        private int _backgroundLoadVersion;
        private int _backgroundCoversWidth;
        private int _backgroundCoversHeight;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _backgroundResizeTimer;

        /// <summary>
        /// Shows the custom background. Rather than holding a full-size photo in memory (an 8K wallpaper is
        /// over 130 MB once decoded), we shrink it to just bigger than the window and keep a small compressed
        /// copy. You can't see the difference, because the window never shows more pixels than that anyway.
        /// </summary>
        private async Task LoadBackgroundAsync()
        {
            // Not set up yet; the constructor loads it once the window exists
            if (_appWindow is null) return;

            int version = ++_backgroundLoadVersion;
            string? path = ViewModel.BackgroundImage;

            if (string.IsNullOrEmpty(path))
            {
                BackgroundImageControl.Source = null;
                _backgroundCoversWidth = _backgroundCoversHeight = 0;
                return;
            }

            // The window's size in real screen pixels, plus some room to grow
            var client = _appWindow.ClientSize;
            int coverWidth = (int)Math.Ceiling(Math.Max(1, client.Width) * BackgroundHeadroom);
            int coverHeight = (int)Math.Ceiling(Math.Max(1, client.Height) * BackgroundHeadroom);

            try
            {
                var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                bool fullSize;

                // Read through a stream we close ourselves, so the file isn't kept locked and can be swapped while we run
                using (var file = await Windows.Storage.Streams.FileRandomAccessStream.OpenAsync(path, Windows.Storage.FileAccessMode.Read))
                {
                    // Only reads the header, so this is quick even for huge pictures
                    var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(file);

                    // UniformToFill grows the picture until it covers the window, so that's how big it needs to be
                    double scale = BackgroundImageHelper.GetCoverScale(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight, coverWidth, coverHeight);

                    // Already small enough, or an animated GIF (shrinking would freeze it on its first frame)
                    fullSize = scale >= 1 || decoder.FrameCount > 1;

                    if (fullSize)
                    {
                        file.Seek(0);
                        await bitmap.SetSourceAsync(file);
                    }
                    else
                    {
                        using var shrunk = await BackgroundImageHelper.ShrinkAsync(decoder, scale);
                        await bitmap.SetSourceAsync(shrunk);
                    }
                }

                // The window was resized or a different picture was picked while we worked, so a newer load wins
                if (version != _backgroundLoadVersion) return;

                BackgroundImageControl.Source = bitmap;
                _backgroundCoversWidth = fullSize ? int.MaxValue : coverWidth;
                _backgroundCoversHeight = fullSize ? int.MaxValue : coverHeight;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Couldn't load the background image: {ex.Message}");

                if (version == _backgroundLoadVersion)
                {
                    BackgroundImageControl.Source = null;
                    _backgroundCoversWidth = _backgroundCoversHeight = 0;
                }
            }
        }

        private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
        {
            // SoundBar checks for changes less often while it's minimised
            ViewModel.IsWindowMinimised = _appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };

            // Full Screen's tick and button follow the window, however it got there
            if (args.DidPresenterChange || args.DidSizeChange) UpdateFullScreenVisual();

            if (!args.DidSizeChange || string.IsNullOrEmpty(ViewModel.BackgroundImage)) return;

            // Only bother reloading once the window outgrows the picture we've got. Waiting for the resize
            // to settle means dragging the edge doesn't reload it dozens of times.
            var client = _appWindow.ClientSize;
            if (client.Width > _backgroundCoversWidth || client.Height > _backgroundCoversHeight)
            {
                _backgroundResizeTimer?.Stop();
                _backgroundResizeTimer?.Start();
            }
        }

        private bool _hasAppliedInitialPin = false;
        private bool _hasStartedTaskbarInfo = false;

        /// <summary>
        /// Starts the taskbar info if it's turned on but not running. The first time anyone opens a version with
        /// it (an update from any older version, or a fresh install), it's turned on and we say what's new, with
        /// a one-click way to turn it off again.
        /// </summary>
        private async Task StartTaskbarInfoAsync()
        {
            try
            {
                var taskbar = ViewModel.TaskbarHelper;
                if (!TaskbarHelperService.ShouldOfferTaskbarInfo(_settingsService.Settings.HasSeenTaskbarOffer, taskbar.IsAvailable))
                {
                    taskbar.EnsureRunningIfEnabled();
                    return;
                }

                // Remember straight away, so a crash or closing the message can never show it twice
                _settingsService.Settings.HasSeenTaskbarOffer = true;
                _settingsService.SaveSettings();

                ViewModel.ShowOnTaskbar = true;

                var dialog = new ContentDialog
                {
                    Title = "New: your sound on the taskbar",
                    Content = new TextBlock
                    {
                        Text = "Your volume and microphone now show next to the clock, even when SoundBar is closed.\n\n" +
                               "Scroll over it to change the volume, or right-click it for more. " +
                               "Don't want it? Choose Turn off, or later Hide from Taskbar.",
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = "Keep it",
                    SecondaryButtonText = "Turn off",
                    DefaultButton = ContentDialogButton.Primary,
                    RequestedTheme = ((FrameworkElement)this.Content).ActualTheme,
                    XamlRoot = this.Content.XamlRoot
                };

                // Only the Turn off button turns it off. Pressing Esc just closes the message.
                if (await dialog.ShowAsync() == ContentDialogResult.Secondary)
                {
                    ViewModel.ShowOnTaskbar = false;
                }
            }
            catch (Exception ex)
            {
                // Another message was already showing, for example. The taskbar info stays on either way.
                System.Diagnostics.Debug.WriteLine($"Taskbar info start-up: {ex.Message}");
            }
        }

        private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                // "Hide from Taskbar" on the taskbar itself may have turned it off while we were in the background
                ViewModel.RefreshShowOnTaskbar();

                // Run at startup may have been switched on or off in Windows' Settings or Task Manager
                ViewModel.RefreshRunAtStartup();

                // In case restoring didn't report a change, so the checks speed back up
                ViewModel.IsWindowMinimised = _appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };

                if (!_hasStartedTaskbarInfo)
                {
                    _hasStartedTaskbarInfo = true;
                    // Once the window has finished showing, so the "New" message has somewhere to appear
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
                    {
                        await StartTaskbarInfoAsync();
                        await ShowUnfinishedUpdateMessageAsync();
                    });
                }
            }

            if (!_hasAppliedInitialPin)
            {
                _hasAppliedInitialPin = true;
                if (_isPinned)
                {
                    // Apply now, and again once the window has finished showing. Windows can ignore
                    // a topmost request made too early, so the second call makes sure it sticks.
                    SetTopmost(true);
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        if (_isPinned) SetTopmost(true);
                    });
                }
            }
        }


        private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // Everything changed at once, which happens when config.json is edited by hand. The pin lives here
            // rather than in the ViewModel, so pick up any change to it ourselves.
            if (string.IsNullOrEmpty(e.PropertyName) && _settingsService.Settings.IsPinned != _isPinned)
            {
                _isPinned = _settingsService.Settings.IsPinned;
                SetTopmost(_isPinned);
                UpdatePinButtonVisual(_isPinned);
            }

            if (e.PropertyName == nameof(MainViewModel.ShowOutputDevice) || 
                e.PropertyName == nameof(MainViewModel.ShowInputDevice))
            {
                UpdateIODeviceLayout();
            }
            if (e.PropertyName == nameof(MainViewModel.IsBluetoothViewMode) && !ViewModel.IsBluetoothViewMode && BluetoothPinBox != null)
            {
                // The page stays built while hidden, so don't leave a half-typed PIN in it for next time
                BluetoothPinBox.Text = string.Empty;
            }
            // Raised whenever the opacity setting or Lightweight mode changes
            if (e.PropertyName == nameof(MainViewModel.EffectiveWindowOpacity))
            {
                ApplyWindowOpacity(ViewModel.EffectiveWindowOpacity);
            }
            if (e.PropertyName == nameof(MainViewModel.BackgroundImage))
            {
                _ = LoadBackgroundAsync();
            }
        }

        private void UpdateIODeviceLayout()
        {
            if (ViewModel == null) return;

            if (ViewModel.ShowOutputDevice && ViewModel.ShowInputDevice)
            {
                OutputColumnDef.Width = new GridLength(1, GridUnitType.Star);
                MuteButtonColumnDef.Width = GridLength.Auto;
                InputColumnDef.Width = new GridLength(1, GridUnitType.Star);
                DeviceComboBox.Margin = new Thickness(0, 0, 6, 0);
                MicMuteButton.Margin = new Thickness(0, 0, 6, 0);
            }
            else if (ViewModel.ShowOutputDevice && !ViewModel.ShowInputDevice)
            {
                OutputColumnDef.Width = new GridLength(1, GridUnitType.Star);
                MuteButtonColumnDef.Width = GridLength.Auto;
                InputColumnDef.Width = GridLength.Auto;
                DeviceComboBox.Margin = new Thickness(0);
            }
            else if (!ViewModel.ShowOutputDevice && ViewModel.ShowInputDevice)
            {
                OutputColumnDef.Width = GridLength.Auto;
                MuteButtonColumnDef.Width = GridLength.Auto;
                InputColumnDef.Width = new GridLength(1, GridUnitType.Star);
                MicMuteButton.Margin = new Thickness(0, 0, 6, 0);
            }
            else
            {
                OutputColumnDef.Width = GridLength.Auto;
                MuteButtonColumnDef.Width = GridLength.Auto;
                InputColumnDef.Width = GridLength.Auto;
            }
        }

        
        private void RecordVolumeUpHotkey_Click(object sender, RoutedEventArgs e) => RecordHotkey_Click("VolumeUpHotkey", "Edit Volume Up Hotkey");
        private void RecordVolumeDownHotkey_Click(object sender, RoutedEventArgs e) => RecordHotkey_Click("VolumeDownHotkey", "Edit Volume Down Hotkey");
        private void RecordMuteHotkey_Click(object sender, RoutedEventArgs e) => RecordHotkey_Click("MuteHotkey", "Edit Mute Hotkey");
        private void RecordInputMuteHotkey_Click(object sender, RoutedEventArgs e) => RecordHotkey_Click("InputMuteHotkey", "Edit Mute Microphone Hotkey");

        private async void RecordHotkey_Click(string propertyName, string title)
        {
            if (ViewModel == null) return;
            
            ViewModel.IsRecordingHotkey = true;

            var dialog = new ContentDialog
            {
                Title = title,
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                XamlRoot = this.Content.XamlRoot,
                RequestedTheme = ((FrameworkElement)this.Content).ActualTheme
            };

            var stack = new StackPanel { Spacing = 10 };
            stack.Children.Add(new TextBlock { Text = "Press any key combination now..." });
            
            var recordedText = new TextBlock 
            { 
                FontSize = 24, 
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 20, 0, 20)
            };
            recordedText.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding 
            { 
                Path = new PropertyPath("RecordedHotkeyString"),
                Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay 
            });
            
            stack.Children.Add(recordedText);

            // Says why Save is greyed out, for keys without Ctrl or Alt
            var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
            hint.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding
            {
                Path = new PropertyPath("RecordedHotkeyHint"),
                Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay
            });
            stack.Children.Add(hint);
            dialog.SetBinding(ContentDialog.IsPrimaryButtonEnabledProperty, new Microsoft.UI.Xaml.Data.Binding
            {
                Path = new PropertyPath("CanSaveRecordedHotkey"),
                Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay
            });

            dialog.Content = stack;
            dialog.DataContext = ViewModel;

            ContentDialogResult result;
            try
            {
                result = await dialog.ShowAsync();
            }
            catch (Exception ex)
            {
                // ShowAsync throws if another dialog is already open
                System.Diagnostics.Debug.WriteLine($"Couldn't open the hotkey dialog: {ex.Message}");
                result = ContentDialogResult.None;
            }
            finally
            {
                // Otherwise every key press would keep going to the (closed) dialog and the hotkeys would stop working
                ViewModel.IsRecordingHotkey = false;
            }

            if (result == ContentDialogResult.Primary)
            {
                if (ViewModel.RecordedHotkeyString != "Listening..." && SoundBar.Services.HotkeyRules.IsAllowed(ViewModel.RecordedHotkeyString))
                {
                    ViewModel.SetHotkey(propertyName, ViewModel.RecordedHotkeyString);
                }
            }
        }

        // Clicking an app's icon (or Space/Enter on it) mutes or unmutes it
        private void AppIcon_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement elem && elem.DataContext is AudioAppModel app)
            {
                app.IsMuted = !app.IsMuted;
            }
        }

        private void ApplyTheme(AppTheme theme)
        {
            if (this.Content is FrameworkElement rootElement)
            {
                rootElement.RequestedTheme = theme switch
                {
                    AppTheme.Light => ElementTheme.Light,
                    AppTheme.Dark => ElementTheme.Dark,
                    _ => ElementTheme.Default,
                };
            }
        }

        private void RestoreWindowPosition()
        {
            LoadWindowSettings();
            
            this.ExtendsContentIntoTitleBar = true;
            this.SetTitleBar(TitleBarGrid);

            this.Closed += MainWindow_Closed;

            SongPositionSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SongPositionSlider_PointerPressed), true);
            // The slider handles the arrow keys itself, so listen for them even once it has
            SongPositionSlider.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler(SongPositionSlider_KeyDown), true);

            CreateDesktopShortcut();
        }

        // Windows didn't accept the device picked in the list. Say so, rather than the list just doing nothing.
        private void ViewModel_DeviceSwitchFailed(object? sender, string deviceName)
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    var dialog = new ContentDialog
                    {
                        Title = "Couldn't switch device",
                        Content = new TextBlock
                        {
                            Text = $"Windows didn't switch to {deviceName}. You can choose it in Windows' Sound settings instead.",
                            TextWrapping = TextWrapping.Wrap
                        },
                        PrimaryButtonText = "Open Sound settings",
                        CloseButtonText = "OK",
                        DefaultButton = ContentDialogButton.Primary,
                        RequestedTheme = ((FrameworkElement)this.Content).ActualTheme,
                        XamlRoot = this.Content.XamlRoot
                    };
                    if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:sound"));
                }
                catch (Exception ex)
                {
                    // Another message was already showing, for example
                    System.Diagnostics.Debug.WriteLine($"Device switch message: {ex.Message}");
                }
            });
        }

        private void ViewModel_ThemeChanged(object? sender, AppTheme theme)
        {
            ApplyTheme(theme);
        }

        private void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            SaveWindowSettings();

            _minimumSize?.Dispose();
            _minimumSize = null;

            SongPositionSlider.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SongPositionSlider_PointerPressed));
            SongPositionSlider.RemoveHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler(SongPositionSlider_KeyDown));
            _keyboardSeekTimer?.Stop();

            _appWindow.Changed -= AppWindow_Changed;
            if (_backgroundResizeTimer != null)
            {
                _backgroundResizeTimer.Stop();
                _backgroundResizeTimer.Tick -= BackgroundResizeTimer_Tick;
            }

            if (ViewModel != null)
            {
                ViewModel.ThemeChanged -= ViewModel_ThemeChanged;
                ViewModel.DeviceSwitchFailed -= ViewModel_DeviceSwitchFailed;
                ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
                ViewModel.Dispose();
            }

            _settingsService.Dispose();
        }

        // Makes a desktop shortcut the first time SoundBar runs. If the user deletes it, we respect that.
        private void CreateDesktopShortcut()
        {
            if (_settingsService.Settings.HasCreatedDesktopShortcut) return;

            _settingsService.Settings.HasCreatedDesktopShortcut = true;
            _settingsService.SaveSettings();

            try
            {
                string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string lnkPath = System.IO.Path.Combine(desktopPath, "SoundBar.lnk");

                if (!System.IO.File.Exists(lnkPath))
                {
                    // Through Windows' own shortcut object, rather than a hidden PowerShell window
                    // (antivirus tools are suspicious of apps that start one)
                    ViewModel.CreateDesktopShortcut();
                }
            }
            catch
            {
                // Ignore if it fails
            }
        }

        // Loads saved settings like window position and pinned state
        private void LoadWindowSettings()
        {
            var settings = _settingsService.Settings;
            var defaults = new AppSettings();

            // Fall back to defaults if the saved spot is the "minimised" parking position or nonsense
            bool validPosition = !WindowPlacementHelper.IsMinimisedPosition(settings.WindowLeft, settings.WindowTop);
            bool validSize = settings.WindowWidth > 0 && settings.WindowHeight > 0;

            var saved = new RectInt32(
                (int)(validPosition ? settings.WindowLeft : defaults.WindowLeft),
                (int)(validPosition ? settings.WindowTop : defaults.WindowTop),
                validSize ? settings.WindowWidth : defaults.WindowWidth,
                validSize ? settings.WindowHeight : defaults.WindowHeight);

            // Make sure it lands fully on a monitor that's actually connected right now
            var workArea = DisplayArea.GetFromRect(saved, DisplayAreaFallback.Nearest).WorkArea;
            _appWindow.MoveAndResize(WindowPlacementHelper.ClampToWorkArea(saved, workArea));

            // The pin itself is applied once the window is shown (see MainWindow_Activated)
            _isPinned = settings.IsPinned;
            UpdatePinButtonVisual(_isPinned);
        }

        // Saves current window state before closing
        private void SaveWindowSettings()
        {
            // While minimised, Windows reports a bogus off-screen position, so keep the last good one. In full
            // screen, keep the size it was before, so it opens next time at that size rather than filling the screen.
            bool isMinimised = _appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };

            if (!isMinimised && !IsFullScreen)
            {
                var position = _appWindow.Position;
                var size = _appWindow.Size;

                // Update the existing settings object so we don't erase HiddenApps/BackgroundApps
                _settingsService.Settings.WindowTop = position.Y;
                _settingsService.Settings.WindowLeft = position.X;
                _settingsService.Settings.WindowWidth = size.Width;
                _settingsService.Settings.WindowHeight = size.Height;
            }

            _settingsService.Settings.IsPinned = _isPinned;

            _settingsService.SaveSettings();
        }

        // Shows whether Always on Top is on: a tick in the ⋯ menu, and a lit-up pin on the classic title bar
        private void UpdatePinButtonVisual(bool isPinned)
        {
            if (PinMenuItem != null)
            {
                PinMenuItem.IsChecked = isPinned;
            }
            if (PinButton != null)
            {
                PinButton.Opacity = isPinned ? 1.0 : 0.6; // Dimmed when off, but still easy to see in light mode
            }
        }

        // Updates the DND icon colour based on state
        private void DndToggleButton_Changed(object sender, RoutedEventArgs e)
        {
            if (DndToggleButton != null)
            {
                if (DndToggleButton.IsChecked == true)
                {
                    DndToggleButton.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 204, 0)); // Yellow Moon
                }
                else
                {
                    // Back to the style's grey. The app-wide resources would give Windows' light/dark grey,
                    // which is wrong when SoundBar is set to the other one.
                    DndToggleButton.ClearValue(Control.ForegroundProperty);
                }
            }
        }

        

        private void RefreshApps_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.ForceRefreshAudioSessions();
        }

        // Triggered when clicking the Hide button next to an app
        private void HideAppButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is AudioAppModel app)
            {
                ViewModel.HideApp(app.DisplayName ?? string.Empty);
            }
        }

        // Triggered when clicking the Unhide button inside the hidden apps menu
        private void UnhideAppButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is string appName)
            {
                ViewModel.UnhideApp(appName);
            }
        }

        // Triggered when clicking the Allow button inside the background apps menu
        private void AllowBackgroundAppButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is string appName)
            {
                ViewModel.AllowBackgroundApp(appName);
            }
        }

        // Toggle Settings Menu
        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            MainContentGrid.Visibility = Visibility.Collapsed;
            SettingsContentGrid.Visibility = Visibility.Visible;
            SettingsButton.Visibility = Visibility.Collapsed;
            FooterPanel.Visibility = Visibility.Collapsed;

            // Fold away the groups the user folded last time
            FilterSettings(SettingsSearchBox.Text);
        }

        private void CloseSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            SettingsContentGrid.Visibility = Visibility.Collapsed;
            MainContentGrid.Visibility = Visibility.Visible;
            SettingsButton.Visibility = Visibility.Visible;
            FooterPanel.Visibility = Visibility.Visible;

            // Start fresh next time (this also folds back any sections the search opened)
            SettingsSearchBox.Text = string.Empty;
        }

        // --- Settings search ---

        /// <summary>
        /// Every searchable word for each card, built the first time someone searches.
        /// </summary>
        private Dictionary<FrameworkElement, string>? _settingsSearchText;

        /// <summary>
        /// Sections the search opened, so they can be folded away again when the search is cleared.
        /// </summary>
        private readonly HashSet<Expander> _expandedBySearch = new();

        private void SettingsSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            FilterSettings(sender.Text);
        }

        /// <summary>
        /// Clicking a group heading (Look, Sound...) folds it away or opens it again. SoundBar remembers this.
        /// While searching, every match is shown regardless, so the headings don't fold then.
        /// </summary>
        private void SettingsGroupHeader_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button header || !string.IsNullOrWhiteSpace(SettingsSearchBox.Text)) return;

            string group = GetSettingsGroupName(header);
            ViewModel.SetSettingsGroupFolded(group, !ViewModel.IsSettingsGroupFolded(group));
            FilterSettings(SettingsSearchBox.Text);
        }

        private static string GetSettingsGroupName(FrameworkElement header) =>
            Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(header);

        /// <summary>
        /// Decides what's showing on the settings page. With no search, folded groups are hidden.
        /// With a search, only cards containing every word typed are shown (even in folded groups),
        /// and matching sections are opened. A card matches on its own text, its group name and its Tag words.
        /// </summary>
        private void FilterSettings(string? query)
        {
            var words = (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool searching = words.Length > 0;
            _settingsSearchText ??= BuildSettingsSearchText();

            bool anyMatch = false;
            FrameworkElement? groupHeader = null;
            bool groupHasMatch = false;
            bool groupFolded = false;

            foreach (var child in SettingsStackPanel.Children.OfType<FrameworkElement>())
            {
                if (ReferenceEquals(child, NoSettingsMatchText)) continue;

                if (child.Tag is "#group")
                {
                    FinishSettingsGroup(groupHeader, groupHasMatch, searching);
                    groupHeader = child;
                    groupHasMatch = false;
                    groupFolded = !searching && ViewModel.IsSettingsGroupFolded(GetSettingsGroupName(child));
                    SetSettingsGroupArrow(child, groupFolded);
                    continue;
                }

                string text = _settingsSearchText.TryGetValue(child, out var found) ? found : string.Empty;
                bool matches = words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
                child.Visibility = matches && !groupFolded ? Visibility.Visible : Visibility.Collapsed;

                if (matches)
                {
                    groupHasMatch = true;
                    anyMatch = true;

                    if (searching && child is Expander { IsExpanded: false } expander)
                    {
                        expander.IsExpanded = true;
                        _expandedBySearch.Add(expander);
                    }
                }
            }

            FinishSettingsGroup(groupHeader, groupHasMatch, searching);

            if (words.Length == 0)
            {
                foreach (var expander in _expandedBySearch) expander.IsExpanded = false;
                _expandedBySearch.Clear();
            }

            NoSettingsMatchText.Visibility = anyMatch ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>
        /// A group heading always shows when not searching (so folded groups can be opened),
        /// and only when something in it matches while searching.
        /// </summary>
        private static void FinishSettingsGroup(FrameworkElement? header, bool hasMatch, bool searching)
        {
            if (header != null) header.Visibility = !searching || hasMatch ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// Points the heading's arrow down when the group is open and right when it's folded.
        /// </summary>
        private static void SetSettingsGroupArrow(FrameworkElement header, bool folded)
        {
            if ((header as Button)?.Content is Panel panel && panel.Children.OfType<FontIcon>().FirstOrDefault() is { } arrow)
            {
                arrow.Glyph = folded ? "" : "";
            }
        }

        private Dictionary<FrameworkElement, string> BuildSettingsSearchText()
        {
            var result = new Dictionary<FrameworkElement, string>();
            string groupName = string.Empty;

            foreach (var child in SettingsStackPanel.Children.OfType<FrameworkElement>())
            {
                if (child.Tag is "#group")
                {
                    groupName = GetSettingsGroupName(child);
                    continue;
                }

                var text = new System.Text.StringBuilder(groupName);
                if (child.Tag is string keywords) text.Append(' ').Append(keywords);
                CollectSearchText(child, text, 0);
                result[child] = text.ToString();
            }

            return result;
        }

        /// <summary>
        /// Gathers the words on a settings card: titles, descriptions, switch and button labels.
        /// Walks the card's own content rather than what's on screen, so closed sections are searchable too.
        /// </summary>
        private static void CollectSearchText(object? node, System.Text.StringBuilder text, int depth)
        {
            if (node == null || depth > 12) return;

            switch (node)
            {
                case string s:
                    text.Append(' ').Append(s);
                    break;
                case TextBlock textBlock:
                    text.Append(' ').Append(textBlock.Text);
                    break;
                case ToggleSwitch toggle:
                    CollectSearchText(toggle.Header, text, depth + 1);
                    break;
                case Expander expander:
                    CollectSearchText(expander.Header, text, depth + 1);
                    CollectSearchText(expander.Content, text, depth + 1);
                    break;
                case ItemsControl:
                    // Lists of app names would make every search match these cards
                    break;
                case ContentControl content: // Buttons, check boxes
                    CollectSearchText(content.Content, text, depth + 1);
                    break;
                case Border border:
                    CollectSearchText(border.Child, text, depth + 1);
                    break;
                case Panel panel:
                    foreach (var child in panel.Children) CollectSearchText(child, text, depth + 1);
                    break;
            }
        }

        private void OpenBackgroundFolder_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenBackgroundFolder();
        }

        private void ReloadBackground_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.ReloadBackground();
        }

        private async void UpdateBanner_Click(object sender, RoutedEventArgs e)
        {
            var stack = new Microsoft.UI.Xaml.Controls.StackPanel { Spacing = 15, Padding = new Microsoft.UI.Xaml.Thickness(0, 10, 0, 0) };
            stack.Children.Add(new Microsoft.UI.Xaml.Controls.TextBlock { Text = "Downloading and installing the latest version. SoundBar will restart automatically in a few moments...", TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap });
            var progressBar = new Microsoft.UI.Xaml.Controls.ProgressBar { IsIndeterminate = true, Maximum = 100 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(progressBar, "Download progress");
            stack.Children.Add(progressBar);
            var percentText = new Microsoft.UI.Xaml.Controls.TextBlock { HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed };
            stack.Children.Add(percentText);

            // Shown if the update takes much longer than usual, so nobody is left waiting on a stuck download
            var slowHelp = new Microsoft.UI.Xaml.Controls.StackPanel { Spacing = 4, Visibility = Microsoft.UI.Xaml.Visibility.Collapsed };
            slowHelp.Children.Add(new Microsoft.UI.Xaml.Controls.TextBlock
            {
                Text = "This is taking longer than usual. If it doesn't finish soon, you can download the new version yourself from the GitHub release page instead.",
                TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap
            });
            slowHelp.Children.Add(new Microsoft.UI.Xaml.Controls.HyperlinkButton
            {
                Content = "Open the GitHub release page",
                NavigateUri = new Uri(ViewModel.UpdateDownloadPageUrl),
                Padding = new Microsoft.UI.Xaml.Thickness(0)
            });
            stack.Children.Add(slowHelp);

            var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog
            {
                Title = "Updating SoundBar...",
                Content = stack,
                CloseButtonText = "Cancel",
                XamlRoot = this.Content.XamlRoot,
                RequestedTheme = ((FrameworkElement)this.Content).ActualTheme
            };

            // Cancel (or Esc) closes the dialog, and closing it any way but by us stops the download
            using var cancel = new System.Threading.CancellationTokenSource();
            bool finished = false;
            dialog.Closed += (_, _) =>
            {
                if (!finished) cancel.Cancel();
            };

            // Progress<T> reports back on this (the window's) thread
            var progress = new Progress<double>(fraction =>
            {
                progressBar.IsIndeterminate = false;
                progressBar.Value = fraction * 100;
                percentText.Text = $"{(int)(fraction * 100)}%";
                percentText.Visibility = Visibility.Visible;
            });

            var slowTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            slowTimer.Tick += (_, _) =>
            {
                slowTimer.Stop();
                slowHelp.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            };
            slowTimer.Start();

            var progressDialogTask = dialog.ShowAsync();

            // On success the app closes and restarts, so we only get past this if something went wrong or it was cancelled
            string? error;
            try
            {
                error = await ViewModel.ApplyUpdate(progress, cancel.Token);
            }
            finally
            {
                finished = true;
                slowTimer.Stop();
            }
            dialog.Hide();

            // Only one dialog can be open at once, so wait for this one to finish closing before
            // showing the error, otherwise WinUI throws and takes the app down with it
            await progressDialogTask;

            if (error != null)
            {
                var errorDialog = new Microsoft.UI.Xaml.Controls.ContentDialog
                {
                    Title = "Update didn't work",
                    Content = new Microsoft.UI.Xaml.Controls.TextBlock { Text = error, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap },
                    CloseButtonText = "OK",
                    XamlRoot = this.Content.XamlRoot,
                    RequestedTheme = ((FrameworkElement)this.Content).ActualTheme
                };
                await errorDialog.ShowAsync();
            }
        }

        /// <summary>
        /// Says so if the last update couldn't copy its files (the update script leaves a note). The app may be
        /// partly old and partly new, so it points to trying again or downloading it by hand.
        /// </summary>
        private async Task ShowUnfinishedUpdateMessageAsync()
        {
            if (!UpdateService.TakeUnfinishedUpdateNotice()) return;
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "The last update didn't finish",
                    Content = new TextBlock
                    {
                        Text = "SoundBar couldn't replace some of its files, possibly because another program had them open. " +
                               "If anything doesn't work properly, update again from the banner, or download the latest version from the release page.",
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = "Open release page",
                    CloseButtonText = "OK",
                    DefaultButton = ContentDialogButton.Close,
                    RequestedTheme = ((FrameworkElement)this.Content).ActualTheme,
                    XamlRoot = this.Content.XamlRoot
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    await Windows.System.Launcher.LaunchUriAsync(new Uri(ViewModel.UpdateDownloadPageUrl));
                }
            }
            catch (Exception ex)
            {
                // Another message was already showing, for example
                System.Diagnostics.Debug.WriteLine($"Unfinished update message: {ex.Message}");
            }
        }

        /// <summary>
        /// Brings the window back up when someone launches SoundBar again while it's already running.
        /// Activate() alone leaves a minimised window sitting in the taskbar.
        /// </summary>
        public void BringToFront()
        {
            if (_appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            {
                presenter.Restore();
            }
            Activate();
        }

        private void DismissLoudnessWarning_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.DismissLoudnessWarning();
        }

        private void OpenSystemSounds_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenSystemSounds();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            SaveWindowSettings();
            this.Close();
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Minimize();
            }
        }

        private void PinButton_Click(object sender, RoutedEventArgs e)
        {
            _isPinned = !_isPinned;
            SetTopmost(_isPinned);
            UpdatePinButtonVisual(_isPinned);
        }

        private bool? _shownFullScreen;

        /// <summary>Whether the window is filling the screen (maximised).</summary>
        private bool IsFullScreen => _appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };

        /// <summary>
        /// Full Screen (issue #169): fills the screen, or goes back to the size it was. Dragging the window to the
        /// top of the screen still doesn't do this, on purpose, so the window stays marked as not maximisable except
        /// for the moment it's asked to fill the screen.
        /// </summary>
        private void FullScreenButton_Click(object sender, RoutedEventArgs e)
        {
            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                if (presenter.State == OverlappedPresenterState.Maximized)
                {
                    presenter.Restore();
                }
                else
                {
                    presenter.IsMaximizable = true;
                    presenter.Maximize();
                    presenter.IsMaximizable = false;
                }
            }
            UpdateFullScreenVisual();
        }

        // Shows whether Full Screen is on: a tick in the ⋯ menu, and the "exit" icon on the classic title bar
        private void UpdateFullScreenVisual()
        {
            bool isFullScreen = IsFullScreen;

            // Always, since clicking the menu item ticks or unticks it by itself, even if the window didn't change
            if (FullScreenMenuItem != null)
            {
                FullScreenMenuItem.IsChecked = isFullScreen;
            }

            // Called on every step of a resize, so only redo the button when it actually changes
            if (isFullScreen == _shownFullScreen) return;
            _shownFullScreen = isFullScreen;

            if (FullScreenButton != null)
            {
                string name = isFullScreen ? "Exit Full Screen" : "Full Screen";
                FullScreenButton.Content = isFullScreen ? "\uE73F" : "\uE740";
                ToolTipService.SetToolTip(FullScreenButton, name);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(FullScreenButton, name);
            }
        }

        private void CompanionButton_Click(object sender, RoutedEventArgs e)
        {
            // The companion screen lives in the main view, so leave Settings first or nothing would appear
            if (SettingsContentGrid.Visibility == Visibility.Visible)
            {
                CloseSettingsButton_Click(sender, e);
            }

            ViewModel.IsCompanionViewMode = true;
        }

        private void CloseCompanionButton_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.IsCompanionViewMode = false;
        }

        // --- Bluetooth page ---

        private void BluetoothButton_Click(object sender, RoutedEventArgs e)
        {
            // Like the companion screen, the Bluetooth page lives in the main view
            if (SettingsContentGrid.Visibility == Visibility.Visible)
            {
                CloseSettingsButton_Click(sender, e);
            }

            ViewModel.IsBluetoothViewMode = true;
        }

        private void CloseBluetoothButton_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.IsBluetoothViewMode = false;
        }

        private async void BluetoothRadioToggle_Toggled(object sender, RoutedEventArgs e)
        {
            // Also fires when the page itself moves the switch to match Windows, so only act on a real change
            var bluetooth = ViewModel.Bluetooth;
            if (bluetooth == null || sender is not ToggleSwitch toggle || toggle.IsOn == bluetooth.IsRadioOn) return;

            try
            {
                await bluetooth.SetRadioAsync(toggle.IsOn);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Bluetooth switch failed: {ex.Message}");
            }
        }

        private void BluetoothMessage_CloseButtonClick(InfoBar sender, object args)
        {
            ViewModel.Bluetooth?.ClearMessage();
        }

        private void BluetoothScan_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.Bluetooth?.ToggleScan();
        }

        private async void BluetoothConnect_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Bluetooth is not { } bluetooth || (sender as FrameworkElement)?.DataContext is not BluetoothDeviceItem device) return;

            try
            {
                await bluetooth.ToggleConnectionAsync(device);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Bluetooth connect failed: {ex.Message}");
            }
        }

        private async void BluetoothPair_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Bluetooth is not { } bluetooth || (sender as FrameworkElement)?.DataContext is not BluetoothDeviceItem device) return;

            try
            {
                await bluetooth.PairAsync(device);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Bluetooth pairing failed: {ex.Message}");
            }
        }

        /// <summary>
        /// The ⋯ button on a paired device. The menu is built here so it always knows which device it's for.
        /// </summary>
        private void BluetoothDeviceMore_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement button || button.DataContext is not BluetoothDeviceItem device) return;

            var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };

            // Speakers and headsets can be connected and disconnected without unpairing them.
            // Other devices (mice, keyboards, controllers) connect by themselves when they're switched on.
            var connect = new MenuFlyoutItem
            {
                Text = device.IsAudio ? device.ConnectButtonText : "Connects when switched on",
                Icon = new FontIcon { Glyph = "" },
                IsEnabled = device.IsAudio && device.CanAct
            };
            connect.Click += (_, _) => BluetoothConnect_Click(button, new RoutedEventArgs());
            menu.Items.Add(connect);

            var remove = new MenuFlyoutItem { Text = "Remove device", Icon = new FontIcon { Glyph = "" } };
            remove.Click += async (_, _) => await RemoveBluetoothDeviceAsync(device);
            menu.Items.Add(remove);

            menu.ShowAt(button);
        }

        private async Task RemoveBluetoothDeviceAsync(BluetoothDeviceItem device)
        {
            try
            {
                var dialog = new ContentDialog
                {
                    Title = $"Remove {device.Name}?",
                    Content = new TextBlock
                    {
                        Text = "It will need to be paired again before it can connect to this PC.",
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = "Remove",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    RequestedTheme = ((FrameworkElement)this.Content).ActualTheme,
                    XamlRoot = this.Content.XamlRoot
                };

                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

                // The page may have been closed while the question was up
                if (ViewModel.Bluetooth is { } bluetooth) await bluetooth.RemoveAsync(device);
            }
            catch (Exception ex)
            {
                // ShowAsync throws if another dialog is already open
                System.Diagnostics.Debug.WriteLine($"Couldn't remove the Bluetooth device: {ex.Message}");
            }
        }

        private void BluetoothPromptAccept_Click(object sender, RoutedEventArgs e) => AnswerBluetoothPrompt(true);

        private void BluetoothPromptCancel_Click(object sender, RoutedEventArgs e) => AnswerBluetoothPrompt(false);

        private void BluetoothPinBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                AnswerBluetoothPrompt(true);
            }
        }

        private void AnswerBluetoothPrompt(bool accepted)
        {
            var bluetooth = ViewModel.Bluetooth;
            if (bluetooth == null) return;

            bluetooth.AnswerPrompt(accepted, BluetoothPinBox?.Text);

            // Once the question has gone, clear the PIN so it's not sitting there next time
            if (bluetooth.PromptKind != BluetoothPromptKind.EnterPin && BluetoothPinBox != null)
            {
                BluetoothPinBox.Text = string.Empty;
            }
        }

        private void OpenBluetoothSettings_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenBluetoothSettings();
        }

        private void ResetOpacity_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.ResetWindowOpacity();
        }

        /// <summary>
        /// Makes the whole window see-through. At 100% we switch transparency off entirely,
        /// so people who never touch the slider get exactly the same window as before.
        /// </summary>
        private void ApplyWindowOpacity(double percent)
        {
            if (_hWnd == IntPtr.Zero) return;

            long exStyle = NativeMethods.GetWindowLongPtr(_hWnd, NativeMethods.GWL_EXSTYLE).ToInt64();

            if (percent >= 100)
            {
                if ((exStyle & NativeMethods.WS_EX_LAYERED) != 0)
                {
                    NativeMethods.SetWindowLongPtr(_hWnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle & ~(long)NativeMethods.WS_EX_LAYERED));
                }
                return;
            }

            if ((exStyle & NativeMethods.WS_EX_LAYERED) == 0)
            {
                NativeMethods.SetWindowLongPtr(_hWnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle | NativeMethods.WS_EX_LAYERED));
            }

            byte alpha = (byte)Math.Round(Math.Clamp(percent, AppSettings.MinWindowOpacity, 100) / 100.0 * 255);
            NativeMethods.SetLayeredWindowAttributes(_hWnd, 0, alpha, NativeMethods.LWA_ALPHA);
        }

        private void MicMuteButton_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.ToggleInputMute();
        }

        private bool _isCheckingNetwork;

        private async void CompanionPowerOn_Click(object sender, RoutedEventArgs e)
        {
            // Stops a double-click opening two warnings, which WinUI doesn't allow
            if (_isCheckingNetwork) return;
            _isCheckingNetwork = true;

            try
            {
                if (await Task.Run(NetworkHelper.IsOnPublicNetwork) && !await ConfirmPublicNetworkAsync())
                    return;

                ViewModel.EnableCompanionServer = true;
            }
            finally
            {
                _isCheckingNetwork = false;
            }
        }

        /// <summary>
        /// Warns that anyone else on a Public network (café, hotel, airport Wi-Fi) could reach the server.
        /// Returns true if the user still wants to turn it on.
        /// </summary>
        private async Task<bool> ConfirmPublicNetworkAsync()
        {
            var dialog = new ContentDialog
            {
                Title = "You're on a public network",
                Content = new TextBlock
                {
                    Text = "Windows has this network set to Public, like you'd use for café, hotel or airport Wi-Fi.\n\n" +
                           "This might not be a secure connection. Anyone else on this network could reach the companion server, " +
                           "and the connection to your phone isn't encrypted, so someone nearby could try to guess the pairing code or see what's sent.\n\n" +
                           "Only turn it on if you trust this network. If it's your home network, you can set it to Private in " +
                           "Windows Settings > Network & internet.",
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = "Turn On Anyway",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = ((FrameworkElement)this.Content).ActualTheme,
                XamlRoot = this.Content.XamlRoot
            };

            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }

        private void CompanionPowerOff_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.EnableCompanionServer = false;
        }

        private void SetTopmost(bool topmost)
        {
            // Keep WinUI's own flag in sync...
            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsAlwaysOnTop = topmost;
            }

            // ...but also tell Windows directly. If WinUI's flag already says "true" it treats
            // setting it again as a no-op, which is what left the pin looking on but not working.
            if (_hWnd != IntPtr.Zero)
            {
                NativeMethods.SetWindowPos(_hWnd,
                    topmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
        }

        private void MediaPrevious_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.MediaPrevious();
        }

        private void MediaPlayPause_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.MediaPlayPause();
        }

        private void MediaNext_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.MediaNext();
        }

        private void MediaMute_Click(object sender, RoutedEventArgs e)
        {
            MediaHelper.Mute();
        }

        /// <summary>
        /// On a narrow window the song's title would shrink to a letter or two, so show just the album art instead.
        /// The space it gets doesn't depend on the text, so hiding it can't make it flicker back.
        /// </summary>
        private void NowPlayingSong_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            const double artAndGap = 34 + 8;
            const double minTextWidth = 48;
            NowPlayingSongText.Visibility = e.NewSize.Width - artAndGap >= minTextWidth
                ? Microsoft.UI.Xaml.Visibility.Visible
                : Microsoft.UI.Xaml.Visibility.Collapsed;
        }

        private void ToggleMusicPlayerMode_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.IsMusicPlayerMode = !ViewModel.IsMusicPlayerMode;
        }

        private void SongPositionSlider_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            ViewModel.IsUserScrubbing = true;
        }

        private void SongPositionSlider_PointerCaptureLost(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            ViewModel.IsUserScrubbing = false;
            ViewModel.SeekToScrubPosition();
        }

        private DispatcherTimer? _keyboardSeekTimer;

        // Moving the position bar with the keyboard seeks too. It waits until the keys have stopped for a moment,
        // so holding an arrow key seeks once at the end rather than on every step.
        private void SongPositionSlider_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Left:
                case Windows.System.VirtualKey.Right:
                case Windows.System.VirtualKey.Up:
                case Windows.System.VirtualKey.Down:
                case Windows.System.VirtualKey.PageUp:
                case Windows.System.VirtualKey.PageDown:
                case Windows.System.VirtualKey.Home:
                case Windows.System.VirtualKey.End:
                    break;
                default:
                    return;
            }

            ViewModel.IsUserScrubbing = true; // Stops the playing song moving the bar back meanwhile
            if (_keyboardSeekTimer == null)
            {
                _keyboardSeekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                _keyboardSeekTimer.Tick += (_, _) =>
                {
                    _keyboardSeekTimer.Stop();
                    ViewModel.IsUserScrubbing = false;
                    ViewModel.SeekToScrubPosition();
                };
            }
            _keyboardSeekTimer.Stop();
            _keyboardSeekTimer.Start();
        }

        // ------------------------------------------------------------------
        // Renaming an app from its icon (right-click). Works whichever way names are shown.
        // ------------------------------------------------------------------

        private AudioAppModel? _renameTarget;
        private Flyout? _renameFlyout;
        private bool _renameCancelled;

        private static TextBox? RenameBoxOf(Flyout flyout) =>
            (flyout.Content as Panel)?.Children.OfType<TextBox>().FirstOrDefault();

        private void RenameFlyout_Opening(object sender, object e)
        {
            if (sender is not Flyout flyout || RenameBoxOf(flyout) is not TextBox box) return;
            _renameTarget = (flyout.Target as FrameworkElement)?.DataContext as AudioAppModel;
            _renameFlyout = flyout;
            _renameCancelled = false;
            box.Text = _renameTarget?.Name ?? "";
        }

        private void RenameFlyout_Opened(object sender, object e)
        {
            if (sender is Flyout flyout && RenameBoxOf(flyout) is TextBox box)
            {
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            }
        }

        private void RenameFlyout_Closed(object sender, object e)
        {
            var app = _renameTarget;
            _renameTarget = null;
            _renameFlyout = null;
            if (app == null || _renameCancelled || sender is not Flyout flyout || RenameBoxOf(flyout) is not TextBox box) return;

            // Empty goes back to the app's own name (the view model handles that)
            string name = box.Text.Trim();
            if (name != app.Name) app.Name = name;
        }

        private void RenameBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Enter && e.Key != Windows.System.VirtualKey.Escape) return;
            _renameCancelled = e.Key == Windows.System.VirtualKey.Escape;
            e.Handled = true;
            _renameFlyout?.Hide(); // Enter saves (in Closed), Escape doesn't
        }

        private void TextBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                // Force focus back to the main content grid to trigger LostFocus binding update
                MainContentGrid.Focus(FocusState.Programmatic);
                e.Handled = true;
            }
        }

        private void VersionHyperlink_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenReleaseNotes();
        }

        private void UserGuide_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenReadme();
        }
    }
}
