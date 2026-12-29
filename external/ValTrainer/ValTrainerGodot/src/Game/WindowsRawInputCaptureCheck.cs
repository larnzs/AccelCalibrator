using ValTrainer.Core;

namespace ValTrainer.Game;

/// <summary>Headless checks for the pure parsing and Raw Accel device-mapping parts of Windows Raw Input capture.</summary>
public static class WindowsRawInputCaptureCheck
{
    public static int Run()
    {
        int failures = 0;
        void Check(string name, bool pass)
        {
            Console.WriteLine($"[raw-input-check] {(pass ? "PASS" : "FAIL")} {name}");
            if (!pass) failures++;
        }

        var positive = WindowsRawInputCapture.DecodeRawAccelOriginalInput(0xFFFE0003u);
        Check("decode packed signed X/Y (3, -2)", positive.X == 3 && positive.Y == -2);

        var negative = WindowsRawInputCapture.DecodeRawAccelOriginalInput(0x8000FFFFu);
        Check("decode packed signed X/Y (-1, -32768)", negative.X == -1 && negative.Y == -32768);

        const string rawPath = @"\\?\HID#VID_046D&PID_C52B#INSTANCE#{12345678-0000-0000-0000-000000000000}";
        Check("normalize Raw Input HID interface path",
            WindowsRawInputCapture.NormalizeRawInputDevicePath(rawPath) ==
            @"hid#vid_046d&pid_c52b#instance#{12345678-0000-0000-0000-000000000000}");
        Check("match Raw Accel BusQueryDeviceID prefix",
            WindowsRawInputCapture.RawInputPathMatchesDeviceId(rawPath, @"HID\VID_046D&PID_C52B"));
        Check("reject a different mouse hardware ID",
            !WindowsRawInputCapture.RawInputPathMatchesDeviceId(rawPath, @"HID\VID_046D&PID_C52C"));
        Check("reject missing device path",
            !WindowsRawInputCapture.RawInputPathMatchesDeviceId(null, @"HID\VID_046D&PID_C52B"));

        var settings = new RawAccelSettingsService.State(
            new RawAccelSettingsService.Discovery(null, false, "self-test", null, null, null, false, "test"),
            "valid", "1.7.0", false, false, false, 0, 0,
            Array.Empty<RawAccelSettingsService.Profile>(),
            new[]
            {
                new RawAccelSettingsService.Device(
                    "Test mouse", @"HID\VID_046D&PID_C52B", "Default", false, true, 0, 0)
            },
            null);

        var resolved = WindowsRawInputCapture.ResolveRawAccelDeviceConfiguration(settings, rawPath);
        Check("resolve per-device setExtraInfo mapping",
            resolved.Resolved && resolved.DeviceMatched && resolved.SetExtraInfo == true
            && resolved.ProfileName == "Default");

        var fallback = WindowsRawInputCapture.ResolveRawAccelDeviceConfiguration(settings,
            @"\\?\HID#VID_1234&PID_5678#INSTANCE#{00000000-0000-0000-0000-000000000000}");
        Check("resolve default config for unmatched known device path",
            fallback.Resolved && !fallback.DeviceMatched && fallback.Source == "default_device_config_fallback"
            && fallback.SetExtraInfo == false);

        var unknown = WindowsRawInputCapture.ResolveRawAccelDeviceConfiguration(settings, null);
        Check("do not infer config without a device path",
            !unknown.Resolved && unknown.Source == "device_path_unavailable");

        Console.WriteLine($"[raw-input-check] {failures} failure(s)");
        return failures;
    }
}
