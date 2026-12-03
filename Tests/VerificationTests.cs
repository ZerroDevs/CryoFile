using System.IO;
using System.Windows;
using CryoFile.Models;
using CryoFile.Services;
using CryoFile.ViewModels;
using CryoFile.Views;

namespace CryoFile.Tests;

public static class VerificationTests
{
    public static int RunAll() => RunCore(unitOnly: false);

    public static int RunUnitSafe() => RunCore(unitOnly: true);

    private static int RunCore(bool unitOnly)
    {
        Console.WriteLine("==================================================");
        Console.WriteLine("           CryoFile Verification Tests            ");
        Console.WriteLine("==================================================");

        bool allPassed = true;
        allPassed &= RunTest("PageFile mode & custom entry parsing", TestPageFileParsing);
        allPassed &= RunTest("Drive headroom safety guard", TestDiskSpaceGuard);
        allPassed &= RunTest("Slider scale ticks & collision prevention", TestScaleTicks);
        allPassed &= RunTest("MemoryTrimService coalescing & idle threshold", TestMemoryTrimService);
        allPassed &= RunTest("SettingsService roundtrip", TestSettingsRoundtrip);
        allPassed &= RunTest("MainViewModel presets & growth bounds", TestViewModelLogic);
        allPassed &= RunTest("WPF MainWindow Light/Dark STA render", TestMainWindowSta);

        if (!unitOnly)
        {
            allPassed &= RunTest("Live DiskHealthService & MemoryTelemetry", TestLiveSystemTelemetry);
        }

        Console.WriteLine("==================================================");
        Console.WriteLine(allPassed ? ">>> ALL VERIFICATION TESTS PASSED! <<<" : ">>> SOME TESTS FAILED! <<<");
        return allPassed ? 0 : 1;
    }

    private static bool RunTest(string name, Action action)
    {
        Console.Write($"[TEST] {name}... ");
        try
        {
            action();
            Console.WriteLine("PASSED");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED: {ex.Message}");
            return false;
        }
    }

    private static void TestPageFileParsing()
    {
        Assert(PageFileService.DetermineMode(Array.Empty<string>()) == PageFileMode.Disabled);
        Assert(PageFileService.DetermineMode([@"?:\pagefile.sys"]) == PageFileMode.EnabledAuto);
        Assert(PageFileService.DetermineMode([@" ?:\PAGEFILE.SYS "]) == PageFileMode.EnabledAuto);
        Assert(PageFileService.DetermineMode([@"E:\pagefile.sys 24576 32768"]) == PageFileMode.EnabledCustom);

        (string? drive, int? initMb, int? maxMb) = PageFileService.ParseCustomEntry(@"E:\pagefile.sys 24576 32768");
        Assert(drive == @"E:\" && initMb == 24576 && maxMb == 32768);

        (string? _, int? badInit, int? badMax) = PageFileService.ParseCustomEntry(@"E:\pagefile.sys 32768 16384");
        Assert(badInit is null && badMax is null);
    }

    private static void TestDiskSpaceGuard()
    {
        Assert(PageFileService.CalculateMaxSliderGb(15UL * 1024 * 1024 * 1024, 4, 64, 2) == 4);
        Assert(PageFileService.CalculateMaxSliderGb(226UL * 1024 * 1024 * 1024, 4, 64, 2) == 64);

        bool threw = false;
        try
        {
            new PageFileService().SetCustomPageFile(@"C:\", 500_000_000, 500_000_000);
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        Assert(threw, "Expected headroom exception for huge page file.");
    }

    private static void TestScaleTicks()
    {
        IReadOnlyList<ScaleTick> ticks = MainViewModel.BuildScaleTicks(4, 64, 12, 2);
        Assert(ticks.Count(static t => t.IsDefault) == 1);
        Assert(ticks.Any(static t => t.ValueGb == 12 && t.IsDefault));
        Assert(ticks.All(static t => t.NormalizedPosition is >= 0.0 and <= 1.0));

        IReadOnlyList<ScaleTick> ticksAt16 = MainViewModel.BuildScaleTicks(4, 64, 16, 2);
        Assert(ticksAt16.Count(static t => t.ValueGb == 16) == 1);
        Assert(ticksAt16.Single(static t => t.ValueGb == 16).IsDefault);
    }

    private static void TestMemoryTrimService()
    {
        MemoryTrimService trim = MemoryTrimService.Instance;
        trim.ResetForTest();

        int count = 0;
        trim.TrimExecutorForTest = () => Interlocked.Increment(ref count);
        trim.ScheduleTrim(TimeSpan.FromMilliseconds(80));
        trim.ScheduleTrim(TimeSpan.FromMilliseconds(80));
        Assert(trim.HasPendingTrim);

        Thread.Sleep(250);
        Assert(count == 1, $"Expected 1 coalesced trim, got {count}");
        Assert(!MemoryTrimService.ShouldTrimIdleWorkingSet(10L * 1024 * 1024, isInteractive: false));
        Assert(MemoryTrimService.ShouldTrimIdleWorkingSet(24L * 1024 * 1024, isInteractive: false));
        Assert(!MemoryTrimService.ShouldTrimIdleWorkingSet(24L * 1024 * 1024, isInteractive: true));

        trim.ResetForTest();
    }

    private static void TestSettingsRoundtrip()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "CryoFileTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string path = Path.Combine(tempDir, "settings.json");
            var svc = new SettingsService(path);
            svc.Current.Theme = "Dark";
            svc.Current.UpdateChannel = "Preview";
            svc.Save();

            var reloaded = new SettingsService(path);
            Assert(reloaded.Current.Theme == "Dark");
            Assert(reloaded.Current.UpdateChannel == "Preview");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    private static void TestViewModelLogic()
    {
        using var vm = new MainViewModel(
            new PageFileService(),
            new DiskHealthService(),
            new MemoryTweaksService(),
            new PowerService(),
            () => false,
            enableTimer: false);

        vm.RefreshStatus();
        vm.ApplyPresetCommand.Execute(24);
        Assert(vm.SelectedSizeGb == 24);

        vm.IsAllowGrowth = true;
        vm.SelectedMaxGb = 32;
        Assert(vm.SelectedSizeLabel == "24 - 32 GB");

        vm.SelectedSizeGb = 40;
        Assert(vm.SelectedMaxGb == 40);

        vm.SnapToDefaultCommand.Execute(null);
        Assert(!vm.IsAllowGrowth && vm.IsAtDefaultSize);
    }

    private static void TestMainWindowSta()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                var themeService = new ThemeService();
                var app = Application.Current;
                if (app == null)
                {
                    app = new App();
                }

                themeService.ApplyTheme(AppTheme.Light);
                var window = new MainWindow(
                    new PageFileService(),
                    new DiskHealthService(),
                    new MemoryTweaksService(),
                    new PowerService(),
                    themeService);

                window.Measure(new Size(810, 900));
                window.Arrange(new Rect(0, 0, 810, window.DesiredSize.Height));

                themeService.ToggleTheme(window);
                Assert(themeService.CurrentTheme == AppTheme.Dark);
                themeService.ToggleTheme(window);
                Assert(themeService.CurrentTheme == AppTheme.Light);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (staException != null)
        {
            throw staException;
        }
    }

    private static void TestLiveSystemTelemetry()
    {
        var pageFileService = new PageFileService();
        MemoryTelemetry telemetry = pageFileService.GetMemoryTelemetry(includeWmiPageFileUsage: true);
        Assert(telemetry.TotalPhysicalBytes > 0);
        Assert(telemetry.CommitLimitBytes >= telemetry.TotalPhysicalBytes);

        var diskService = new DiskHealthService();
        IReadOnlyList<DiskHealthInfo> disks = diskService.GetDisksHealth();
        Assert(disks.Count >= 1);

        IReadOnlyList<DriveOption> drives = pageFileService.GetEligibleDrives(disks);
        Assert(drives.Count >= 1);
    }

    private static void Assert(bool condition, string message = "Assertion failed.")
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
