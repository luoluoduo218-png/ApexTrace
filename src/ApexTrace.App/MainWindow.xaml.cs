using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ApexTrace.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        LocalizationBehavior.Enable(this);
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainViewModel.CurrentPage) or nameof(MainViewModel.SettingsSection) or nameof(MainViewModel.SetupSection))
                Dispatcher.BeginInvoke(() => LocalizationBehavior.Refresh(this), System.Windows.Threading.DispatcherPriority.Loaded);
        };
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += (_, _) => _viewModel.StopRoadMonitor();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var work = FindDisplay1WorkArea();
        if (work is null) return;

        var width = Math.Min(1672, work.Value.Right - work.Value.Left - 48);
        var height = Math.Min(941, work.Value.Bottom - work.Value.Top - 48);
        var handle = new WindowInteropHelper(this).Handle;
        SetWindowPos(handle, IntPtr.Zero, work.Value.Left + 24, work.Value.Top + 24, width, height,
            SetWindowPosNoZOrder | SetWindowPosNoActivate);
    }

    private static NativeRect? FindDisplay1WorkArea()
    {
        NativeRect? display1 = null;
        NativeRect? primary = null;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            if ((info.Flags & MonitorInfoPrimary) != 0) primary = info.WorkArea;
            if (string.Equals(info.DeviceName, @"\\.\DISPLAY1", StringComparison.OrdinalIgnoreCase))
                display1 = info.WorkArea;
            return true;
        }, IntPtr.Zero);
        return display1 ?? primary;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var arguments = Environment.GetCommandLineArgs();
        var argument = arguments.FirstOrDefault(value => value.StartsWith("--capture-ui=", StringComparison.OrdinalIgnoreCase));
        _viewModel.IsCapturingScreenshots = argument != null;
        if (argument != null && arguments.Contains("--capture-compact", StringComparer.OrdinalIgnoreCase))
        {
            Width = MinWidth;
            Height = MinHeight;
        }
        var session = arguments.FirstOrDefault(v => v.StartsWith("--capture-session=", StringComparison.OrdinalIgnoreCase));
        var initialPath = argument == null
            ? arguments.Skip(1).FirstOrDefault(v => !v.StartsWith("--") && v.EndsWith(".apextrace", StringComparison.OrdinalIgnoreCase))
            : session?["--capture-session=".Length..].Trim('"');
        await _viewModel.InitializeAsync(initialPath);
        if (argument == null && arguments.Contains("--coach", StringComparer.OrdinalIgnoreCase))
            _viewModel.OpenCoachCommand.Execute(null);
        if (argument == null && arguments.Contains("--compare", StringComparer.OrdinalIgnoreCase))
        {
            if (_viewModel.LapComparison.IsAvailable)
            {
                OpenComparisonPreview();
            }
            else _viewModel.OpenCoachCommand.Execute(null);
        }
        var captureLanguage = arguments.FirstOrDefault(value => value.StartsWith("--capture-language=", StringComparison.OrdinalIgnoreCase));
        if (captureLanguage is not null)
        {
            _viewModel.SetLanguage(captureLanguage[19..].Trim('"'));
        }
        if (arguments.Contains("--runs", StringComparer.OrdinalIgnoreCase))
            _viewModel.OpenSetupCommand.Execute("Runs");
        if (arguments.Any(value => string.Equals(value, "--recover-latest", StringComparison.OrdinalIgnoreCase)))
        {
            await _viewModel.RecoverLatestCommand.ExecuteAsync(null);
            _viewModel.CurrentPage = PageKind.Setup;
        }

        if (arguments.Any(value => string.Equals(value, "--start-live", StringComparison.OrdinalIgnoreCase)))
        {
            await _viewModel.StartRecordingCommand.ExecuteAsync(null);
            _viewModel.CurrentPage = PageKind.Realtime;
        }

        if (argument is not null)
        {
            var output = argument[13..].Trim('"');
            if (arguments.Contains("--capture-runs", StringComparer.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(output);
                _viewModel.OpenSetupCommand.Execute("Runs");
                await WaitForLayoutAsync();
                Capture(Path.Combine(output, "61_runs.png"));
                if (_viewModel.SelectedRun?.CanCompare == true)
                {
                    _viewModel.CompareRunsCommand.Execute(null);
                    await WaitForLayoutAsync();
                    Capture(Path.Combine(output, "62_pair.png"));
                    Descendants(this).OfType<Pages.ComparePage>().FirstOrDefault()?.SetMapExpanded(true);
                    await WaitForLayoutAsync();
                    Capture(Path.Combine(output, "63_close.png"));
                }
            }
            else if (arguments.Contains("--capture-garage", StringComparer.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(output);
                await CaptureSetupAsync(output);
            }
            else if (arguments.Contains("--capture-performance", StringComparer.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(output);
                await CaptureComparisonTimingAsync(output);
            }
            else if (arguments.Contains("--capture-drive", StringComparer.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(output);
                await CaptureDriveAsync(output);
            }
            else if (arguments.Contains("--capture-coach", StringComparer.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(output);
                await CaptureCoachAsync(output);
            }
            else if (arguments.Contains("--capture-analysis", StringComparer.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(output);
                await CaptureAnalysisAsync(output);
            }
            else if (session is not null)
            {
                var position = arguments.FirstOrDefault(v => v.StartsWith("--capture-progress=", StringComparison.OrdinalIgnoreCase));
                var value = double.TryParse(position?["--capture-progress=".Length..], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? Math.Clamp(parsed, 0, 1) : 0;
                Directory.CreateDirectory(output);
                _viewModel.CurrentPage = PageKind.Replay;
                _viewModel.UseThreeDimensionalMaps = true;
                await WaitForLayoutAsync();
                _viewModel.ReplayProgress = value;
                await WaitForLayoutAsync();
                Capture(Path.Combine(output, "04_single_lap_replay.png"));
                await CaptureSurfaceAsync(output, allCameras: true);
                if (arguments.Contains("--capture-library", StringComparer.OrdinalIgnoreCase))
                {
                    await _viewModel.RefreshLibraryCommand.ExecuteAsync(null);
                    _viewModel.CurrentPage = PageKind.Settings;
                    _viewModel.SettingsSection = "Tracks";
                    await _viewModel.PendingTrackPreview;
                    await WaitForLayoutAsync();
                    Capture(Path.Combine(output, "14_track_catalog.png"));
                }
            }
            else await CaptureAllPagesAsync(output);
            Close();
        }
    }

    private async Task CaptureAllPagesAsync(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var pages = new[]
        {
            (PageKind.Realtime, "01_realtime_capture.png"), (PageKind.Home, "02_home_ready.png"),
            (PageKind.MultiLap, "03_multi_lap_overview.png"), (PageKind.Replay, "04_single_lap_replay.png"),
            (PageKind.Compare, "05_two_lap_compare.png"), (PageKind.Setup, "07_setup_recommendations.png"),
            (PageKind.Coach, "21_drill.png"),
            (PageKind.Library, "09_session_library.png"),
            (PageKind.Settings, "10_settings.png")
        };
        foreach (var (page, file) in pages)
        {
            _viewModel.CurrentPage = page;
            _viewModel.IsEndModalVisible = false;
            await WaitForLayoutAsync();
            Capture(Path.Combine(outputDirectory, file));
            if (page == PageKind.Setup) await CaptureSetupTabsAsync(outputDirectory);
            if (page == PageKind.Replay) await CaptureSurfaceAsync(outputDirectory, allCameras: false);
            if (page == PageKind.Compare && _viewModel.LapComparison.IsAvailable)
            {
                await CaptureCornerDetailsAsync(outputDirectory);
                var initialMode = _viewModel.UseThreeDimensionalMaps;
                _viewModel.UseThreeDimensionalMaps = !initialMode;
                _viewModel.SwapComparisonLapsCommand.Execute(null);
                await WaitForLayoutAsync();
                Capture(Path.Combine(outputDirectory, "06_reverse_comparison.png"));
                _viewModel.SwapComparisonLapsCommand.Execute(null);
                _viewModel.UseThreeDimensionalMaps = initialMode;
            }
        }
        _viewModel.CurrentPage = PageKind.Settings;
        _viewModel.SettingsSection = "Display";
        await WaitForLayoutAsync();
        Capture(Path.Combine(outputDirectory, "10_settings_display.png"));
        _viewModel.SettingsSection = "Tracks";
        await _viewModel.PendingTrackPreview;
        await WaitForLayoutAsync();
        Capture(Path.Combine(outputDirectory, "14_track_catalog.png"));
        _viewModel.SettingsSection = "Storage";
        await WaitForLayoutAsync();
        Capture(Path.Combine(outputDirectory, "10_settings_storage.png"));
        _viewModel.SettingsSection = "About";
        await WaitForLayoutAsync();
        Capture(Path.Combine(outputDirectory, "11_settings_about.png"));
        _viewModel.CurrentPage = PageKind.Realtime;
        _viewModel.IsEndModalVisible = true;
        await WaitForLayoutAsync();
        Capture(Path.Combine(outputDirectory, "08_end_session_modal.png"));
    }

    private void OpenComparisonPreview()
    {
        _viewModel.OpenHomeComparisonCommand.Execute(null);
        _viewModel.CompareAtSameDistance = true;
        UpdateLayout();
        Descendants(this).OfType<Pages.ComparePage>().FirstOrDefault()?.SetMapExpanded(true);
    }

    private async Task CaptureDriveAsync(string output)
    {
        var vm = _viewModel;
        vm.UseThreeDimensionalMaps = true;
        OpenComparisonPreview();
        await WaitForLayoutAsync();
        var page = Descendants(this).OfType<Pages.ComparePage>().First();
        var view = Descendants(page.ComparisonTrack).OfType<Rendering.TrackReplay3DControl>().First();
        if (view.CameraMode != Rendering.Track3DCameraMode.Chase) throw new InvalidOperationException("Expected chase view");
        async Task Snap(string name)
        {
            await WaitForLayoutAsync();
            Capture(Path.Combine(output, name + ".png"));
        }
        void Expand() => page.ExpandMap.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        static void Press(UIElement scene, Key key)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(scene),
                Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent };
            scene.RaiseEvent(args);
            if (!args.Handled) throw new InvalidOperationException($"Camera ignored {key}");
        }
        await Snap("33_close");
        if (!page.Inputs.IsVisible) throw new InvalidOperationException("Expanded view is missing car inputs");
        page.ShowInputs.IsChecked = false;
        if (page.Inputs.IsVisible) throw new InvalidOperationException("Car inputs did not close");
        page.ShowInputs.IsChecked = true;
        if (System.Windows.Controls.Grid.GetColumnSpan(page.MapColumn) != 2)
            throw new InvalidOperationException("Comparison preview should start with a large map.");
        Expand();
        await Snap("31_pair");
        if (page.Inputs.IsVisible) throw new InvalidOperationException("Split view should use the full chart");
        vm.CompareAtSameDistance = false;
        await Snap("32_race");
        Expand();
        await Snap("33_expanded");
        if (view.InputHitTest(new Point(view.ActualWidth / 2, view.ActualHeight / 2)) != view)
            throw new InvalidOperationException("The map cannot receive pointer input.");
        if (Environment.GetCommandLineArgs().Contains("--capture-playback"))
            await MeasurePlaybackAsync(output);
        view.MoveCamera(new(140, 80), new(400, 175), false);
        await Snap("34_side");
        Press(view, Key.R);
        await Snap("35_reference");
        view.MoveCamera(new(40, 180), new(1200, 220), true);
        await Snap("36_pan");
        Press(view, Key.F);
        await Snap("37_current");
        page.Overview.IsChecked = true;
        page.FullMode.IsChecked = true;
        await Snap("38_map");
        view.MoveCamera(new(10, 10), new(310, 80), false);
        view.ZoomBy(2.8);
        await Snap("39_orbit");
        view.CenterVehicle();
        await Snap("40_locate");
        Press(view, Key.Home);
        Expand();
        await Snap("41_reset");
        vm.CurrentPage = PageKind.Replay;
        await WaitForLayoutAsync();
        var singlePage = Descendants(this).OfType<Pages.ReplayPage>().First();
        var single = singlePage.ReplayTrack;
        var radio = Descendants(singlePage).OfType<System.Windows.Controls.RadioButton>()
            .First(b => b.Tag is Rendering.Track3DCameraMode.Overview);
        radio.IsChecked = true;
        radio.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        if (single.CameraMode != Rendering.Track3DCameraMode.Overview)
            throw new InvalidOperationException("The overview selector did not change the camera.");
        await Snap("42_single");
        var replay = Descendants(single).OfType<Rendering.TrackReplay3DControl>().First();
        replay.MoveCamera(new(0, 0), new(-440, 90), false);
        replay.ZoomBy(4);
        await Snap("43_single_orbit");
        Press(replay, Key.F);
        await Snap("44_single_locate");
    }

    private async Task CaptureCoachAsync(string output)
    {
        var vm = _viewModel;
        if (vm.CurrentSession is { } session)
            await File.WriteAllTextAsync(Path.Combine(output, "review.md"),
                Analysis.ReviewReport.Write(session, vm.LapComparison, vm.CornerAnalyses, vm.Diagnosis, [], [], vm.Practice));
        vm.CurrentPage = PageKind.Home;
        await WaitForLayoutAsync();
        Capture(Path.Combine(output, "02_home_ready.png"));
        vm.OpenCoachCommand.Execute("Drill");
        await WaitForLayoutAsync();
        Capture(Path.Combine(output, "21_drill.png"));
        if (vm.HasDrills)
        {
            var page = Descendants(this).OfType<Pages.CoachPage>().First();
            var position = vm.PracticeMeters;
            void Play() => page.Play.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            page.Follow.IsChecked = true;
            Play();
            await WaitForLayoutAsync();
            Play();
            if (!double.IsFinite(vm.PracticeMeters) || Math.Abs(vm.PracticeMeters - position) < .01)
                throw new InvalidOperationException("Drill clock did not advance");
            Capture(Path.Combine(output, "22_drill_chase.png"));
            page.Overhead.IsChecked = true;
            var initial = vm.UseThreeDimensionalMaps;
            vm.UseThreeDimensionalMaps = false;
            await WaitForLayoutAsync();
            Capture(Path.Combine(output, "22_drill_2d.png"));
            vm.UseThreeDimensionalMaps = initial;
            if (vm.Drills.Count > 1)
            {
                vm.SelectedDrill = vm.Drills[1];
                await WaitForLayoutAsync();
                Capture(Path.Combine(output, "22_second.png"));
                vm.SelectedDrill = vm.Drills[0];
            }
        }
        vm.OpenCoachCommand.Execute("Target");
        if (vm.Practice.Target.Segments.FirstOrDefault(s => s.IsTransition) is { } join)
        {
            vm.PracticeMeters = (join.StartMeters + join.EndMeters) / 2;
            if (vm.CanReplaySource || vm.CanCompareDrill || vm.PracticePlot is not { } combined
                || double.IsFinite(combined.Read(vm.PracticeMeters).ReferenceThrottle))
                throw new InvalidOperationException("A transition must not borrow recorded controls");
            await WaitForLayoutAsync();
            Capture(Path.Combine(output, "23_transition.png"));
        }
        if (vm.PracticePlot is { } plot) vm.PracticeMeters = plot.End * .43;
        await WaitForLayoutAsync();
        Capture(Path.Combine(output, "23_target.png"));
        if (vm.Practice.Fastest is { } fastest && vm.CoachCurrentLap is { } selected && fastest != selected)
        {
            var at = vm.PracticeMeters;
            vm.SelectStintBestCommand.Execute(null);
            if (vm.CoachCurrentLap != fastest || Math.Abs(vm.PracticeMeters - at) > 1)
                throw new InvalidOperationException("Changing lap moved the practice cursor");
            vm.CoachCurrentLap = selected;
        }
        if (vm.CurrentPart is { Segment.IsTransition: false } part && !vm.IsPracticeGap)
        {
            var source = Analysis.SessionAnalysisEngine.AlignLap(vm.CurrentSession!, part.Segment.Lap);
            var expected = (source.Lap.Timing?.StartSeconds ?? part.Segment.Lap.StartedAtSeconds) + source.TimeAt(vm.PracticeMeters);
            vm.ReplayPracticeCommand.Execute("Source");
            await WaitForLayoutAsync();
            double elapsed = vm.ReplayStartSeconds + vm.ReplayProgress * vm.ReplayDurationSeconds;
            if (vm.CurrentPage != PageKind.Replay || vm.SelectedReplayLap != part.Segment.Lap ||
                !double.IsFinite(elapsed - expected) || Math.Abs(elapsed - expected) > .05)
                throw new InvalidOperationException("Source lap did not open");
            Capture(Path.Combine(output, "23_replay.png"));
        }
        if (!vm.HasDrills) return;
        vm.OpenCoachCommand.Execute("Drill");
        await WaitForLayoutAsync();
        var drill = vm.SelectedDrill!.Card;
        var distance = vm.PracticeMeters = Math.Min(drill.EndMeters, drill.FocusMeters + 5);
        vm.CompareDrillCommand.Execute(null);
        await WaitForLayoutAsync();
        if (vm.CurrentPage != PageKind.Compare || vm.SelectedComparisonCurrentLap != drill.CurrentLap ||
            vm.SelectedComparisonReferenceLap != drill.ReferenceLap || !double.IsFinite(vm.ComparisonDistanceMeters)
            || Math.Abs(vm.ComparisonDistanceMeters - distance) > 1)
            throw new InvalidOperationException($"Drill seek failed: {vm.ComparisonDistanceMeters} != {distance}");
        Capture(Path.Combine(output, "24_coach_compare.png"));
    }

    private async Task CaptureCornerDetailsAsync(string output)
    {
        var page = Descendants(this).OfType<Pages.ComparePage>().First();
        page.DetailsMode.IsChecked = true;
        await WaitForLayoutAsync();
        Capture(Path.Combine(output, "15_corner_details.png"));
        page.TracesMode.IsChecked = true;
    }

    private async Task CaptureAnalysisAsync(string output)
    {
        _viewModel.CurrentPage = PageKind.Home;
        await WaitForLayoutAsync();
        Capture(Path.Combine(output, "02_home_ready.png"));
        _viewModel.CurrentPage = PageKind.Compare;
        await WaitForLayoutAsync();
        Capture(Path.Combine(output, "05_two_lap_compare.png"));
        if (_viewModel.LapComparison.IsAvailable) await CaptureCornerDetailsAsync(output);
        _viewModel.CurrentPage = PageKind.Setup;
        await WaitForLayoutAsync();
        Capture(Path.Combine(output, "07_setup_recommendations.png"));
        await CaptureSetupTabsAsync(output);
        if (_viewModel.HasFindings)
        {
            _viewModel.ReviewFindingCommand.Execute(null);
            await WaitForLayoutAsync();
            if (_viewModel.CurrentPage != PageKind.Replay || _viewModel.SelectedReplayLap != _viewModel.FindingLap)
                throw new InvalidOperationException("The evidence lap could not be opened.");
            Capture(Path.Combine(output, "19_evidence_replay.png"));
            _viewModel.CurrentPage = PageKind.Setup;
            await WaitForLayoutAsync();
            _viewModel.CompareFindingCommand.Execute(null);
            await WaitForLayoutAsync();
            var location = _viewModel.SelectedFinding!;
            if (_viewModel.CurrentPage != PageKind.Compare || !_viewModel.LapComparison.IsAvailable ||
                _viewModel.SelectedComparisonCurrentLap != _viewModel.FindingLap ||
                !double.IsFinite(_viewModel.ComparisonDistanceMeters) ||
                _viewModel.ComparisonDistanceMeters < location.StartMeters || _viewModel.ComparisonDistanceMeters > location.EndMeters)
                throw new InvalidOperationException("Failed to synchronize evidence and comparison positions.");
            Capture(Path.Combine(output, "20_evidence_comparison.png"));
        }
    }

    private async Task CaptureSetupTabsAsync(string output)
    {
        _viewModel.FillTrialCommand.Execute("A");
        foreach (var (tab, file) in new[] { ("Trial", "16_setup_trial.png"), ("Guide", "17_setup_guide.png"), ("Snapshot", "18_setup_values.png") })
        {
            _viewModel.SetupSection = tab;
            await WaitForLayoutAsync();
            Capture(Path.Combine(output, file));
        }
        _viewModel.FillTrialCommand.Execute("Clear");
        _viewModel.SetupSection = "Diagnosis";
    }

    private async Task CaptureSurfaceAsync(string directory, bool allCameras)
    {
        var initialMode = _viewModel.UseThreeDimensionalMaps;
        _viewModel.UseThreeDimensionalMaps = true;
        await WaitForLayoutAsync();
        var page = Descendants(this).OfType<Pages.ReplayPage>().First();
        page.ShowSurfaceInspector();
        await WaitForLayoutAsync();
        Capture(Path.Combine(directory, "12_surface_inspector.png"));
        if (allCameras && Environment.GetCommandLineArgs().Contains("--capture-playback"))
            await MeasurePlaybackAsync(directory);
        if (allCameras)
        {
            foreach (var mode in new[] { Rendering.Track3DCameraMode.Corner, Rendering.Track3DCameraMode.Overview })
            {
                var button = Descendants(page).OfType<System.Windows.Controls.RadioButton>()
                    .First(b => Equals(b.Tag, mode));
                button.IsChecked = true;
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));
                await WaitForLayoutAsync();
                Capture(Path.Combine(directory, $"13_{mode}.png"));
            }
        }
        page.ShowSurfaceInspector(false);
        _viewModel.UseThreeDimensionalMaps = initialMode;
    }

    private async Task CaptureSetupAsync(string output)
    {
        var vm = _viewModel;
        vm.OpenSetupCommand.Execute("Diagnosis");
        await WaitForLayoutAsync();
        Capture(Path.Combine(output, "51_review.png"));
        vm.OpenSetupCommand.Execute("Garage");
        await WaitForLayoutAsync();
        Capture(Path.Combine(output, "52_options.png"));
        if (vm.CurrentSession is not { } session || vm.Garage == null) return;
        // Exercise the complete fixed-event path in memory only. Preview
        // fixtures cannot write garage confirmations into the live library.
        vm.Garage.FixedSetup = true;
        await vm.ApplyGarageCommand.ExecuteAsync(null);
        await WaitForLayoutAsync();
        if (vm.Diagnosis.Garage?.FixedSetup != true || vm.ActionCount != 0)
            throw new InvalidOperationException("A fixed event must never suggest a setting change");
        Capture(Path.Combine(output, "53_locked.png"));
        var report = Analysis.ReviewReport.Write(session, vm.LapComparison, vm.CornerAnalyses, vm.Diagnosis, [], [], vm.Practice);
        await File.WriteAllTextAsync(Path.Combine(output, "locked.md"), report);

        // Simulate ONE selectable direction without presuming it is available
        // on this particular car. Native limits still take precedence.
        vm.ResetGarageCommand.Execute(null);
        var bar = vm.Garage.Options.Single(o => o.Parameter == Analysis.SetupParameter.FrontAntiRollBar);
        if (!bar.AllowsLess || !vm.Garage.Editable) return;
        foreach (var option in vm.Garage.Options) option.More = option.Less = false;
        bar.Less = true;
        await vm.ApplyGarageCommand.ExecuteAsync(null);
        await WaitForLayoutAsync();
        if (vm.Diagnosis.Garage is not { FixedSetup: false, Ranges.Count: 1 } ||
            vm.Diagnosis.Findings.Any(f => f.Actionable &&
                (f.Parameter != Analysis.SetupParameter.FrontAntiRollBar || f.Increase != false)))
            throw new InvalidOperationException("Garage selection escaped its allowed direction");
        Capture(Path.Combine(output, "54_simulated_front_bar.png"));
        report = Analysis.ReviewReport.Write(session, vm.LapComparison, vm.CornerAnalyses, vm.Diagnosis, [], [], vm.Practice);
        await File.WriteAllTextAsync(Path.Combine(output, "simulated_front_bar.md"), report);
    }

    private async Task CaptureComparisonTimingAsync(string output)
    {
        _viewModel.UseThreeDimensionalMaps = true;
        OpenComparisonPreview();
        await WaitForLayoutAsync();
        var page = Descendants(this).OfType<Pages.ComparePage>().First();
        page.FullMode.IsChecked = true;
        foreach (var (expanded, sameDistance, name) in new[]
            { (true, true, "full-position"), (true, false, "full-time"), (false, false, "chart-time") })
        {
            page.SetMapExpanded(expanded);
            _viewModel.CompareAtSameDistance = sameDistance;
            await WaitForLayoutAsync();
            await MeasurePlaybackAsync(output, name);
        }
    }

    private async Task MeasurePlaybackAsync(string directory, string name = "playback")
    {
        var start = _viewModel.ReplayProgress;
        var intervals = new List<double>(2048);
        var previousRender = TimeSpan.MinValue;
        long firstBytes = 0, firstCpu = 0, lastCpu = 0, lastBytes = 0;
        int firstCollections = 0;
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var previous = 0d;
        void Frame(object? sender, EventArgs args)
        {
            if (args is RenderingEventArgs frame)
            {
                if (frame.RenderingTime <= previousRender) return;
                previousRender = frame.RenderingTime;
            }
            var ms = watch.Elapsed.TotalMilliseconds;
            if (previous > 400)
            {
                if (intervals.Count == 0)
                {
                    firstBytes = GC.GetAllocatedBytesForCurrentThread();
                    firstCollections = GC.CollectionCount(0);
                    firstCpu = process.TotalProcessorTime.Ticks;
                }
                intervals.Add(ms - previous);
            }
            previous = ms;
        }
        CompositionTarget.Rendering += Frame;
        try
        {
            _viewModel.ToggleReplayCommand.Execute(null);
            await Task.Delay(4400);
        }
        finally
        {
            CompositionTarget.Rendering -= Frame;
            lastBytes = GC.GetAllocatedBytesForCurrentThread();
            lastCpu = process.TotalProcessorTime.Ticks;
            if (_viewModel.IsPlaying) _viewModel.ToggleReplayCommand.Execute(null);
        }
        var end = _viewModel.ReplayProgress;
        if (intervals.Count < 2 || start == end) throw new InvalidOperationException("No playback frames observed.");
        intervals.Sort();
        File.WriteAllText(Path.Combine(directory, name + ".txt"),
            $"WPF tier {RenderCapability.Tier >> 16}, {intervals.Count} frame callbacks, " +
            $"median {intervals[intervals.Count / 2]:F2} ms, P95 {intervals[(int)(intervals.Count * 0.95)]:F2} ms, " +
            $"P99 {intervals[(int)(intervals.Count * 0.99)]:F2} ms, peak {intervals[^1]:F2} ms, " +
            $">25ms {intervals.Count(dt => dt > 25)}, {(lastBytes - firstBytes) / intervals.Count:N0} UI bytes/frame, " +
            $"{TimeSpan.FromTicks(lastCpu - firstCpu).TotalMilliseconds / intervals.Count:F2} process CPU ms/frame, " +
            $"GC0 {GC.CollectionCount(0) - firstCollections}, progress {start:F5} -> {end:F5} in {watch.Elapsed.TotalSeconds:F3} s.");
        _viewModel.ReplayProgress = start;
        await WaitForLayoutAsync();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var inner in Descendants(child)) yield return inner;
        }
    }

    private async Task WaitForLayoutAsync()
    {
        await Dispatcher.InvokeAsync(() =>
        {
            UpdateLayout();
            LocalizationBehavior.Refresh(this);
            UpdateLayout();
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        await Task.Delay(300);
    }

    private void Capture(string path)
    {
        var source = PresentationSource.FromVisual(this);
        var dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        var dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        var bitmap = new RenderTargetBitmap((int)(ActualWidth * dpiX), (int)(ActualHeight * dpiY), 96 * dpiX, 96 * dpiY, PixelFormats.Pbgra32);
        bitmap.Render(this);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private void TitleBar_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private void Minimize_OnClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_OnClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_OnClick(object sender, RoutedEventArgs e) => Close();

    private const uint SetWindowPosNoZOrder = 0x0004;
    private const uint SetWindowPosNoActivate = 0x0010;
    private const uint MonitorInfoPrimary = 0x0001;

    private delegate bool MonitorEnumCallback(IntPtr monitor, IntPtr deviceContext, IntPtr monitorRect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect MonitorArea;
        public NativeRect WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(
        IntPtr deviceContext,
        IntPtr clipRect,
        MonitorEnumCallback callback,
        IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);
}
