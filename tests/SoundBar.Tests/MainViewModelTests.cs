using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using SoundBar.Models;
using SoundBar.Services;
using SoundBar.ViewModels;
using Xunit;

namespace SoundBar.Tests
{
    [Collection("StartupFolder")]
    public class MainViewModelTests : System.IDisposable
    {
        // Opening SoundBar checks its startup shortcut, so give every test its own Startup folder rather than the real one
        private readonly string _startupFolder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"test_startup_{System.Guid.NewGuid():N}");

        public MainViewModelTests()
        {
            System.IO.Directory.CreateDirectory(_startupFolder);
            MainViewModel.StartupFolderOverride = _startupFolder;
        }

        public void Dispose()
        {
            MainViewModel.StartupFolderOverride = null;
            MainViewModel.StartupApprovedKeyOverride = null;
            try { System.IO.Directory.Delete(_startupFolder, true); } catch { }
            try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(_startupApprovedKey, false); } catch { }
        }

        // A scratch stand-in for Windows' Startup apps switches, only used by the tests that set it up
        private readonly string _startupApprovedKey = $@"Software\SoundBar.Tests\StartupApproved_{System.Guid.NewGuid():N}";

        [Fact]
        public async Task PollSystemAudioState_WhenDevicesDisconnected_ClearsSelectedDevices()
        {
            // Arrange
            var mockAudioService = new Mock<IAudioMixerService>();
            
            // We can pass null or mocks for these if we don't strictly need them to be mocked for this test,
            // but let's mock what we can or just use the concrete SettingsService if needed.
            // Wait, MainViewModel internal constructor expects:
            // SettingsService settingsService, IAudioMixerService audioService, UpdateService updateService = null, MediaInfoService mediaInfoService = null, HotkeyService hotkeyService = null
            
            // We need a real SettingsService or a mocked wrapper, but SettingsService doesn't have an interface.
            // Since it takes a filepath, we can just pass a dummy one.
            var dummySettings = new SettingsService("dummy_path.json");

            var initialOutputDevices = new List<AudioDeviceModel>
            {
                new AudioDeviceModel { Id = "out1", Name = "Speakers", IsDefault = true }
            };
            var initialInputDevices = new List<AudioDeviceModel>
            {
                new AudioDeviceModel { Id = "in1", Name = "Microphone", IsDefault = true }
            };

            // Setup audio service to return our mock devices initially
            mockAudioService.Setup(s => s.GetAudioDevices()).Returns(initialOutputDevices);
            mockAudioService.Setup(s => s.GetInputDevices()).Returns(initialInputDevices);
            mockAudioService.Setup(s => s.GetActiveAudioSessions()).Returns(new List<AudioSessionData>());

            var viewModel = new MainViewModel(
                dummySettings,
                mockAudioService.Object);

            // Give the polling loop a moment to pick up the initial devices
            await WaitUntilAsync(() => viewModel.SelectedAudioDevice != null && viewModel.SelectedInputDevice != null);

            // Assert initial state: devices are selected
            Assert.NotNull(viewModel.SelectedAudioDevice);
            Assert.Equal("out1", viewModel.SelectedAudioDevice?.Id);
            Assert.NotNull(viewModel.SelectedInputDevice);
            Assert.Equal("in1", viewModel.SelectedInputDevice?.Id);

            // Act: Simulate user unplugging devices (empty lists returned)
            mockAudioService.Setup(s => s.GetAudioDevices()).Returns(new List<AudioDeviceModel>());
            mockAudioService.Setup(s => s.GetInputDevices()).Returns(new List<AudioDeviceModel>());

            // Wait for the next poll cycle to pick up the empty lists
            await WaitUntilAsync(() => viewModel.SelectedAudioDevice == null && viewModel.SelectedInputDevice == null);

            // Assert final state: selections are cleared to show placeholder text
            Assert.Null(viewModel.SelectedAudioDevice);
            Assert.Null(viewModel.SelectedInputDevice);

            viewModel.Dispose();
        }

        /// <summary>
        /// The poll runs by itself once a second on another thread, so wait for it to deliver rather than
        /// guessing a delay. A fixed wait could land halfway through a poll and catch it half done.
        /// </summary>
        private static async Task WaitUntilAsync(System.Func<bool> condition, int timeoutMs = 3000)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                await Task.Delay(25);
            }
        }

        // --- New v4.1.0 Tests ---

        private static (MainViewModel ViewModel, SettingsService Settings, string Path) CreateViewModel(string? settingsPath = null)
        {
            string path = settingsPath ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"test_vm_{System.Guid.NewGuid()}.json");
            var settings = new SettingsService(path);

            var mockAudioService = new Mock<IAudioMixerService>();
            mockAudioService.Setup(s => s.GetAudioDevices()).Returns(new List<AudioDeviceModel>());
            mockAudioService.Setup(s => s.GetInputDevices()).Returns(new List<AudioDeviceModel>());
            mockAudioService.Setup(s => s.GetActiveAudioSessions()).Returns(new List<AudioSessionData>());

            return (new MainViewModel(settings, mockAudioService.Object), settings, path);
        }

        [Theory]
        [InlineData(65, 65)]
        [InlineData(10, 30)]   // Can't go below 30%, or the window could vanish
        [InlineData(150, 100)]
        [InlineData(72.6, 73)] // Slider values are rounded to whole percentages
        public void WindowOpacity_IsClampedAndSaved(double requested, int expected)
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                viewModel.WindowOpacity = requested;

                Assert.Equal(expected, viewModel.WindowOpacity);
                Assert.Equal($"{expected}%", viewModel.WindowOpacityText);

                // Saving waits for the slider to settle, and closing the app saves anything still waiting
                viewModel.Dispose();
                Assert.Equal(expected, new SettingsService(path).Settings.WindowOpacity);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void ResetWindowOpacity_GoesBackToFullySolid()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                viewModel.WindowOpacity = 50;
                viewModel.ResetWindowOpacity();

                Assert.Equal(100, viewModel.WindowOpacity);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        // --- New v4.1.2 Tests ---

        [Fact]
        public async Task DraggingOpacitySlider_SavesTheFinalValueOnceItSettles()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                // A drag sends lots of values in quick succession
                for (int value = 90; value >= 40; value -= 5)
                {
                    viewModel.WindowOpacity = value;
                }

                await WaitUntilAsync(() => System.IO.File.Exists(path) && new SettingsService(path).Settings.WindowOpacity == 40);
                Assert.Equal(40, new SettingsService(path).Settings.WindowOpacity);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void PinAndCompanionButtons_AreVisibleByDefault()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.PinButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.CompanionButtonVisibility);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void HidingPinAndCompanionButtons_IsSavedAndCollapsesThem()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                viewModel.ShowPinButton = false;
                viewModel.ShowCompanionButton = false;

                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.PinButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.CompanionButtonVisibility);

                var reloaded = new SettingsService(path).Settings;
                Assert.False(reloaded.ShowPinButton);
                Assert.False(reloaded.ShowCompanionButton);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        // --- v4.3.0: the title bar's ⋯ menu ---

        [Fact]
        public void MoreMenu_IsVisibleByDefault_WithBluetoothInIt()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.MoreMenuVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.BluetoothButtonVisibility);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public async Task MoreMenu_DisappearsOnlyWhenEverythingInItIsHidden()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                // A Debug build run with SOUNDBAR_FAKE_UPDATE=1 always finds an update, which would keep the menu up; this test is about its other items
                await viewModel.UpdateCheck;
                viewModel.UpdateAvailable = false;

                viewModel.ShowPinButton = false;
                viewModel.ShowCompanionButton = false;
                viewModel.ShowBluetoothButton = false;
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.BluetoothButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.MoreMenuVisibility);
                Assert.False(new SettingsService(path).Settings.ShowBluetoothButton);

                viewModel.ShowFullScreenButton = false;
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.FullScreenButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.MoreMenuVisibility);
                Assert.False(new SettingsService(path).Settings.ShowFullScreenButton);

                viewModel.ShowCompanionButton = true;
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.MoreMenuVisibility);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void ClassicTitleBar_SwapsTheMenuForSeparateButtons_AndIsSaved()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                // Off by default: everything's in the ⋯ menu
                Assert.False(viewModel.UseClassicTitleBar);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.ClassicPinButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.ClassicCompanionButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.ClassicBluetoothButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.ClassicFullScreenButtonVisibility);

                viewModel.UseClassicTitleBar = true;

                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.MoreMenuVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.ClassicPinButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.ClassicCompanionButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.ClassicBluetoothButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.ClassicFullScreenButtonVisibility);
                Assert.True(new SettingsService(path).Settings.UseClassicTitleBar);

                // The individual show/hide switches still apply
                viewModel.ShowCompanionButton = false;
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.ClassicCompanionButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.ClassicPinButtonVisibility);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public async Task Update_IsTuckedInTheMoreMenu_UnlessTheClassicTitleBarIsOn()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                await viewModel.UpdateCheck;
                viewModel.UpdateAvailable = false;
                viewModel.LatestVersion = "v9.9.9";

                // No update: plain title, plain ⋯ button
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.AppTitleVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.ClassicUpdateButtonVisibility);
                Assert.Equal("More", viewModel.MoreButtonToolTip);

                // Update with the ⋯ menu: the title stays, the update is in the menu (with the green dot)
                viewModel.UpdateAvailable = true;
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.AppTitleVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.ClassicUpdateButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.UpdateBannerVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.UpdateMenuSeparatorVisibility);
                Assert.Equal("Update to v9.9.9", viewModel.UpdateMenuText);
                Assert.Equal("More (update available)", viewModel.MoreButtonToolTip);

                // Even with every other item hidden, the menu stays so the update can be reached
                viewModel.ShowPinButton = false;
                viewModel.ShowCompanionButton = false;
                viewModel.ShowBluetoothButton = false;
                viewModel.ShowFullScreenButton = false;
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.MoreMenuVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.UpdateMenuSeparatorVisibility);

                // Classic title bar: the big green button takes the title's place, as before
                viewModel.UseClassicTitleBar = true;
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.ClassicUpdateButtonVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.AppTitleVisibility);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.MoreMenuVisibility);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public async Task UpdateDownloadPage_PointsAtTheNewVersionsRelease()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                await viewModel.UpdateCheck;   // so the real check can't change LatestVersion part-way through
                viewModel.LatestVersion = "";
                Assert.Equal("https://github.com/levon2805/SoundBar/releases/latest", viewModel.UpdateDownloadPageUrl);

                viewModel.LatestVersion = "v4.4.0";
                Assert.Equal("https://github.com/levon2805/SoundBar/releases/tag/v4.4.0", viewModel.UpdateDownloadPageUrl);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void SettingsGroups_StartOpen_AndFoldingIsRemembered()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                Assert.False(viewModel.IsSettingsGroupFolded("Sound"));

                viewModel.SetSettingsGroupFolded("Sound", true);
                viewModel.SetSettingsGroupFolded("Sound", true); // Folding twice doesn't add it twice
                Assert.True(viewModel.IsSettingsGroupFolded("sound"));
                Assert.Equal(new[] { "Sound" }, new SettingsService(path).Settings.FoldedSettingsGroups);

                viewModel.SetSettingsGroupFolded("Sound", false);
                Assert.False(viewModel.IsSettingsGroupFolded("Sound"));
                Assert.Empty(new SettingsService(path).Settings.FoldedSettingsGroups);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void BluetoothPage_IsClosedByDefault_AndOtherPagesKeepItClosed()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                Assert.False(viewModel.IsBluetoothViewMode);
                Assert.Null(viewModel.Bluetooth);

                viewModel.IsCompanionViewMode = true;
                viewModel.IsMusicPlayerMode = true;

                Assert.False(viewModel.IsBluetoothViewMode);
                Assert.Null(viewModel.Bluetooth);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.BluetoothViewVisibility);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void SettingsEditedByHand_AreAppliedAndNotOverwritten()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                var fresh = new AppSettings
                {
                    CompanionServerPort = 8123,
                    ShowPinButton = false,
                    HiddenApps = new List<string> { "Spotify" }
                };

                viewModel.ApplySettingsEditedByHand(fresh);

                Assert.Same(fresh, settings.Settings);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.PinButtonVisibility);
                Assert.Equal(new[] { "Spotify" }, viewModel.HiddenApps);
                Assert.Contains(":8123", viewModel.CompanionServerUrl);

                // The next save (closing the window, say) keeps the edit rather than writing the old values back
                settings.SaveSettings();
                Assert.Equal(8123, new SettingsService(path).Settings.CompanionServerPort);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void CloseCompanionView_ReturnsToMixer()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                viewModel.IsCompanionViewMode = true;
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.MixerViewVisibility);

                viewModel.IsCompanionViewMode = false;
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.MixerViewVisibility);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        // --- v4.3.0 review ---

        [Fact]
        public async Task BackgroundApps_LeaveTheList_OnceTheyCloseOrOpenAWindow()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"test_vm_{System.Guid.NewGuid()}.json");
            var settings = new SettingsService(path);

            var helper = new AudioSessionData { ProcessId = 101, DisplayName = "Helper", RawProcessName = "helper", IsBackgroundApp = true };
            var game = new AudioSessionData { ProcessId = 102, DisplayName = "Game", RawProcessName = "game", IsBackgroundApp = true };
            var sessions = new List<AudioSessionData> { helper, game };

            var mockAudioService = new Mock<IAudioMixerService>();
            mockAudioService.Setup(s => s.GetAudioDevices()).Returns(new List<AudioDeviceModel>());
            mockAudioService.Setup(s => s.GetInputDevices()).Returns(new List<AudioDeviceModel>());
            mockAudioService.Setup(s => s.GetActiveAudioSessions()).Returns(() => new List<AudioSessionData>(Volatile.Read(ref sessions)));

            var viewModel = new MainViewModel(settings, mockAudioService.Object);
            try
            {
                await WaitUntilAsync(() => viewModel.SystemBackgroundApps.Count == 2);
                Assert.Equal(new[] { "Helper", "Game" }, viewModel.SystemBackgroundApps);
                Assert.Equal("Background Apps (2)", viewModel.BackgroundAppsTitle);

                // The helper closes, and the game opens its window (so it's a normal app in the mixer now)
                var gameWithWindow = new AudioSessionData { ProcessId = 102, DisplayName = "Game", RawProcessName = "game", IsBackgroundApp = false };
                Volatile.Write(ref sessions, new List<AudioSessionData> { gameWithWindow });

                await WaitUntilAsync(() => viewModel.SystemBackgroundApps.Count == 0);
                Assert.Empty(viewModel.SystemBackgroundApps);
                Assert.Equal("Background Apps (0)", viewModel.BackgroundAppsTitle);
                Assert.Contains(viewModel.AppsSnapshot, a => a.RawProcessName == "game");
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        // --- v4.5.0: app names above the slider, or on hover only ---

        [Fact]
        public async Task AppNames_ShowAboveByDefault_AndOnHoverHidesThemForEveryApp()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"test_vm_{System.Guid.NewGuid()}.json");
            var settings = new SettingsService(path);

            var game = new AudioSessionData { ProcessId = 201, DisplayName = "Game", RawProcessName = "game" };
            var sessions = new List<AudioSessionData> { game };

            var mockAudioService = new Mock<IAudioMixerService>();
            mockAudioService.Setup(s => s.GetAudioDevices()).Returns(new List<AudioDeviceModel>());
            mockAudioService.Setup(s => s.GetInputDevices()).Returns(new List<AudioDeviceModel>());
            mockAudioService.Setup(s => s.GetActiveAudioSessions()).Returns(() => new List<AudioSessionData>(Volatile.Read(ref sessions)));

            var viewModel = new MainViewModel(settings, mockAudioService.Object);
            try
            {
                await WaitUntilAsync(() => viewModel.AppsSnapshot.Any(a => a.RawProcessName == "game"));
                var gameApp = viewModel.AppsSnapshot.First(a => a.RawProcessName == "game");

                // Names above the slider, as before
                Assert.True(viewModel.ShowAppNames);
                Assert.Equal(0, viewModel.AppNamesModeIndex);
                Assert.True(gameApp.ShowName);

                // "On hover" hides the name line for apps already in the list, and is saved
                viewModel.AppNamesModeIndex = 1;
                Assert.False(viewModel.ShowAppNames);
                Assert.False(gameApp.ShowName);
                Assert.False(new SettingsService(path).Settings.ShowAppNames);

                // Apps that start playing later follow the setting too
                var music = new AudioSessionData { ProcessId = 202, DisplayName = "Music", RawProcessName = "music" };
                Volatile.Write(ref sessions, new List<AudioSessionData> { game, music });
                await WaitUntilAsync(() => viewModel.AppsSnapshot.Any(a => a.RawProcessName == "music"));
                Assert.False(viewModel.AppsSnapshot.First(a => a.RawProcessName == "music").ShowName);

                // Editing config.json by hand switches them back
                viewModel.ApplySettingsEditedByHand(new AppSettings { ShowAppNames = true });
                Assert.All(viewModel.AppsSnapshot, a => Assert.True(a.ShowName));
                Assert.Equal(0, viewModel.AppNamesModeIndex);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void RefreshInterval_SlowsDownWhenMinimisedAndInLightweightMode()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                Assert.Equal(MainViewModel.RefreshIntervalMs, viewModel.RefreshIntervalNowMs);

                viewModel.IsWindowMinimised = true;
                Assert.Equal(MainViewModel.MinimisedRefreshIntervalMs, viewModel.RefreshIntervalNowMs);

                viewModel.LightweightMode = true;
                Assert.Equal(MainViewModel.LightweightMinimisedRefreshIntervalMs, viewModel.RefreshIntervalNowMs);

                viewModel.IsWindowMinimised = false;
                Assert.Equal(MainViewModel.LightweightRefreshIntervalMs, viewModel.RefreshIntervalNowMs);

                // Each step really is slower than the one before
                Assert.True(MainViewModel.RefreshIntervalMs < MainViewModel.LightweightRefreshIntervalMs);
                Assert.True(MainViewModel.LightweightRefreshIntervalMs <= MainViewModel.MinimisedRefreshIntervalMs);
                Assert.True(MainViewModel.MinimisedRefreshIntervalMs < MainViewModel.LightweightMinimisedRefreshIntervalMs);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void LightweightMode_TurnsOffTheLookEffects_AndBringsThemBackWhenOff()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                viewModel.WindowOpacity = 65;
                Assert.Equal(65, viewModel.EffectiveWindowOpacity);
                Assert.True(viewModel.CanChangeLookEffects);

                viewModel.LightweightMode = true;
                Assert.Equal(100, viewModel.EffectiveWindowOpacity);
                Assert.False(viewModel.CanChangeLookEffects);
                Assert.True(new SettingsService(path).Settings.LightweightMode);

                // The user's own choices are kept, not overwritten
                Assert.Equal(65, viewModel.WindowOpacity);
                Assert.Equal(65, new SettingsService(path).Settings.WindowOpacity);
                Assert.True(viewModel.EnableFocusHighlight);

                viewModel.LightweightMode = false;
                Assert.Equal(65, viewModel.EffectiveWindowOpacity);
                Assert.True(viewModel.CanChangeLookEffects);

                // Editing config.json by hand switches it too
                viewModel.ApplySettingsEditedByHand(new AppSettings { LightweightMode = true, WindowOpacity = 65 });
                Assert.True(viewModel.LightweightMode);
                Assert.Equal(100, viewModel.EffectiveWindowOpacity);
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public async Task WhileMinimised_ChecksLessOften_AndCatchesUpTheMomentItsBack()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"test_vm_{System.Guid.NewGuid()}.json");
            var settings = new SettingsService(path);
            var sessions = new List<AudioSessionData>();

            var mockAudioService = new Mock<IAudioMixerService>();
            mockAudioService.Setup(s => s.GetAudioDevices()).Returns(new List<AudioDeviceModel>());
            mockAudioService.Setup(s => s.GetInputDevices()).Returns(new List<AudioDeviceModel>());
            mockAudioService.Setup(s => s.GetActiveAudioSessions()).Returns(() => new List<AudioSessionData>(Volatile.Read(ref sessions)));

            var viewModel = new MainViewModel(settings, mockAudioService.Object);
            try
            {
                viewModel.IsWindowMinimised = true;

                // Let the check that was already waiting finish, so the loop is now in its long minimised wait
                await Task.Delay(MainViewModel.RefreshIntervalMs + 300);

                var music = new AudioSessionData { ProcessId = 301, DisplayName = "Music", RawProcessName = "music" };
                Volatile.Write(ref sessions, new List<AudioSessionData> { music });

                // A second later it still hasn't looked, which an open window would have
                await Task.Delay(MainViewModel.RefreshIntervalMs + 300);
                Assert.DoesNotContain(viewModel.AppsSnapshot, a => a.RawProcessName == "music");

                // Back on screen: it looks straight away rather than finishing the wait
                viewModel.IsWindowMinimised = false;
                await WaitUntilAsync(() => viewModel.AppsSnapshot.Any(a => a.RawProcessName == "music"), timeoutMs: 1500);
                Assert.Contains(viewModel.AppsSnapshot, a => a.RawProcessName == "music");
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void MediaControlsStyle_SimpleByDefault_AndShowsOnlyTheChosenLayout()
        {
            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                var visible = Microsoft.UI.Xaml.Visibility.Visible;
                var collapsed = Microsoft.UI.Xaml.Visibility.Collapsed;

                Assert.Equal(0, viewModel.MediaBarStyleIndex);
                Assert.Equal(visible, viewModel.SimpleMediaBarVisibility);
                Assert.Equal(collapsed, viewModel.GroupedMediaBarVisibility);
                Assert.Equal(collapsed, viewModel.NowPlayingMediaBarVisibility);

                viewModel.MediaBarStyleIndex = 2;
                Assert.Equal(collapsed, viewModel.SimpleMediaBarVisibility);
                Assert.Equal(visible, viewModel.NowPlayingMediaBarVisibility);
                Assert.Equal(2, new SettingsService(path).Settings.MediaBarStyle);

                // The drop-down reports -1 while it's rebuilt, which mustn't change anything
                viewModel.MediaBarStyleIndex = -1;
                Assert.Equal(2, viewModel.MediaBarStyleIndex);

                // A nonsense value typed into config.json still shows one of the three
                viewModel.ApplySettingsEditedByHand(new AppSettings { MediaBarStyle = 7 });
                Assert.Equal(2, viewModel.MediaBarStyleIndex);
                Assert.Equal(visible, viewModel.NowPlayingMediaBarVisibility);

                // The button shows one icon for the real state. It reads this PC's own media, so either can be true,
                // and it may still be loading in the background, so compare against a reading that holds still.
                bool matches = false;
                for (int attempt = 0; attempt < 40 && !matches; attempt++)
                {
                    bool playing = viewModel.IsMediaPlaying;
                    string label = viewModel.PlayPauseLabel;
                    char glyph = viewModel.PlayPauseGlyph.Single();
                    matches = playing == viewModel.IsMediaPlaying
                        && label == (playing ? "Pause" : "Play")
                        && glyph == (playing ? (char)0xE769 : (char)0xE768);
                    if (!matches) System.Threading.Thread.Sleep(50);
                }
                Assert.True(matches, "The play button didn't match the media state");
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Theory]
        [InlineData(500, "discord", 500, "", true)]          // Same process
        [InlineData(500, "discord", 501, "Discord", true)]   // A helper process with the same name
        [InlineData(500, "discord.exe", 501, "discord", true)]
        [InlineData(500, "discord", 501, "chrome", false)]
        [InlineData(500, "discord", 0, "discord", false)]    // Nothing in front
        public void BelongsToProcess_MatchesByIdOrName(int appPid, string rawName, int activePid, string activeName, bool expected)
        {
            var app = new AudioAppModel(new Mock<IAudioMixerService>().Object) { ProcessId = appPid, RawProcessName = rawName };
            Assert.Equal(expected, MainViewModel.BelongsToProcess(app, (uint)activePid, activeName));
        }

        private const string InstalledExe = @"C:\SoundBar\win-x64\SoundBar.exe";
        private const string OtherCopyExe = @"C:\Users\Someone\Downloads\SoundBar\SoundBar.exe";

        [Theory]
        // Run at startup on: only make the shortcut if it's missing or leads nowhere
        [InlineData(true, null, false, InstalledExe, "Create")]
        [InlineData(true, "", false, InstalledExe, "Create")]
        [InlineData(true, InstalledExe, false, OtherCopyExe, "Create")]
        [InlineData(true, InstalledExe, true, InstalledExe, "None")]
        // Another copy (a test build, say) leaves the installed copy's shortcut alone
        [InlineData(true, InstalledExe, true, OtherCopyExe, "None")]
        // Run at startup off: only remove a shortcut that opens this copy
        [InlineData(false, null, false, InstalledExe, "None")]
        [InlineData(false, InstalledExe, true, InstalledExe, "Delete")]
        [InlineData(false, @"c:\soundbar\WIN-X64\soundbar.exe", true, InstalledExe, "Delete")]
        [InlineData(false, InstalledExe, true, OtherCopyExe, "None")]
        [InlineData(false, "", false, InstalledExe, "None")]
        public void StartupShortcut_IsOnlyRepairedWhenSoundBarOpens(bool runAtStartup, string? target, bool targetExists, string thisExe, string expected)
        {
            Assert.Equal(expected, MainViewModel.GetStartupShortcutFix(runAtStartup, target, targetExists, thisExe).ToString());
        }

        [Fact]
        public void OpeningSoundBar_LeavesAnotherCopysStartupShortcutAlone()
        {
            // Opening SoundBar with "Run at startup" off used to delete the startup shortcut whichever copy it
            // belonged to (running these tests removed the user's real one). Plant one for another copy.
            string shortcut = System.IO.Path.Combine(_startupFolder, "SoundBar.lnk");
            string otherCopy = System.IO.Path.Combine(_startupFolder, "Installed", "SoundBar.exe");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(otherCopy)!);
            System.IO.File.WriteAllText(otherCopy, "");

            dynamic shell = System.Activator.CreateInstance(System.Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic link = shell.CreateShortcut(shortcut);
            link.TargetPath = otherCopy;
            link.Save();
            byte[] before = System.IO.File.ReadAllBytes(shortcut);

            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                Assert.False(settings.Settings.RunAtStartup);
                Assert.True(System.IO.File.Exists(shortcut), "The other copy's startup shortcut was deleted");
                Assert.Equal(before, System.IO.File.ReadAllBytes(shortcut));
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Theory]
        [InlineData(null, null)]
        [InlineData(new byte[0], null)]
        [InlineData(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true)]
        [InlineData(new byte[] { 3, 0, 0, 0, 0x10, 0x5E, 0x3C, 0x2A, 0x6B, 0x70, 0xDB, 0x01 }, false)]
        [InlineData(new byte[] { 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true)]
        [InlineData(new byte[] { 7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, false)]
        public void WindowsStartupSwitch_IsReadFromItsFirstByte(byte[]? value, bool? expected)
        {
            Assert.Equal(expected, SoundBar.Helpers.StartupApproval.Parse(value));
        }

        [Theory]
        // Switched off or on in Windows' Startup apps: follow it (issue #170)
        [InlineData(true, true, false, false)]
        [InlineData(false, true, true, true)]
        // Already the same
        [InlineData(true, true, true, null)]
        [InlineData(false, true, false, null)]
        // Windows hasn't recorded a choice, so the setting stays as it is
        [InlineData(true, true, null, null)]
        [InlineData(false, true, null, null)]
        // Another copy's shortcut (or none) says nothing about this copy
        [InlineData(true, false, false, null)]
        [InlineData(false, false, true, null)]
        public void RunAtStartup_FollowsWindowsStartupAppsSwitch(bool runAtStartup, bool shortcutIsOurs, bool? windowsSwitch, bool? expected)
        {
            Assert.Equal(expected, MainViewModel.GetRunAtStartupFromWindows(runAtStartup, shortcutIsOurs, windowsSwitch));
        }

        [Fact]
        public void RunAtStartup_SwitchedOffAndOnInWindows_ShowsInSoundBar()
        {
            MainViewModel.StartupApprovedKeyOverride = _startupApprovedKey;
            using var approved = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(_startupApprovedKey);

            // This copy's startup shortcut, switched off in Windows' Startup apps
            string shortcut = System.IO.Path.Combine(_startupFolder, "SoundBar.lnk");
            dynamic shell = System.Activator.CreateInstance(System.Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic link = shell.CreateShortcut(shortcut);
            link.TargetPath = System.Environment.ProcessPath;
            link.Save();
            approved.SetValue("SoundBar.lnk", new byte[] { 3, 0, 0, 0, 0x10, 0x5E, 0x3C, 0x2A, 0x6B, 0x70, 0xDB, 0x01 }, Microsoft.Win32.RegistryValueKind.Binary);

            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"test_vm_{System.Guid.NewGuid()}.json");
            System.IO.File.WriteAllText(path, "{\"RunAtStartup\":true}");
            var (viewModel, settings, _) = CreateViewModel(path);
            try
            {
                // Opening SoundBar picks it up, and keeps the shortcut so Windows can switch it back on
                Assert.False(viewModel.RunAtStartup);
                Assert.False(settings.Settings.RunAtStartup);
                Assert.True(System.IO.File.Exists(shortcut), "The shortcut was deleted, so it can't be switched back on in Windows");

                // Switched back on in Windows while SoundBar is running
                approved.SetValue("SoundBar.lnk", new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, Microsoft.Win32.RegistryValueKind.Binary);
                viewModel.RefreshRunAtStartup();
                Assert.True(viewModel.RunAtStartup);
                Assert.True(settings.Settings.RunAtStartup);

                // Switching it off in SoundBar removes the shortcut and Windows' note of it
                viewModel.RunAtStartup = false;
                Assert.False(System.IO.File.Exists(shortcut));
                Assert.Null(approved.GetValue("SoundBar.lnk"));
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }

        [Fact]
        public void RunAtStartup_TurnedOnInSoundBar_IsNotSkippedByAnOldWindowsSwitch()
        {
            // Switched off in Windows long ago, then the shortcut was removed. Turning it on in SoundBar must
            // clear that, or Windows would quietly skip the new shortcut.
            MainViewModel.StartupApprovedKeyOverride = _startupApprovedKey;
            using var approved = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(_startupApprovedKey);
            approved.SetValue("SoundBar.lnk", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, Microsoft.Win32.RegistryValueKind.Binary);

            var (viewModel, settings, path) = CreateViewModel();
            try
            {
                viewModel.RunAtStartup = true;
                Assert.True(System.IO.File.Exists(System.IO.Path.Combine(_startupFolder, "SoundBar.lnk")));
                Assert.Null(approved.GetValue("SoundBar.lnk"));
            }
            finally
            {
                viewModel.Dispose();
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
        }
    }
}
