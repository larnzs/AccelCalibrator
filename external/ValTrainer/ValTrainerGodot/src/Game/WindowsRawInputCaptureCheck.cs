namespace ValTrainer.Game;

/// <summary>Headless checks for Windows Raw Input device-path normalization; no Raw Accel original-input channel is assumed.</summary>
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

        const string path = @"\\?\HID#VID_046D&PID_C52B#INSTANCE#{12345678-0000-0000-0000-000000000000}";
        Check("normalize HID path and strip Windows device prefix",
            WindowsRawInputCapture.NormalizeRawInputDevicePath(path) ==
            @"hid#vid_046d&pid_c52b#instance#{12345678-0000-0000-0000-000000000000}");
        Check("normalize slash separators and trim whitespace",
            WindowsRawInputCapture.NormalizeRawInputDevicePath(" HID/VID_1234&PID_5678 ") ==
            "hid\\vid_1234&pid_5678");
        Check("reject an empty device path",
            WindowsRawInputCapture.NormalizeRawInputDevicePath(" ") == null);

        var signed = WindowsRawInputCapture.DecodeExtraInformationCandidate(0xFFFE0003u);
        Check("decode signed little-endian ExtraInformation X/Y candidates",
            signed.X == 3 && signed.Y == -2);
        var negatives = WindowsRawInputCapture.DecodeExtraInformationCandidate(0x8000FFFFu);
        Check("decode both negative signed 16-bit candidate words",
            negatives.X == -1 && negatives.Y == short.MinValue);

        Console.WriteLine($"[raw-input-check] {failures} failure(s)");
        return failures;
    }
}
