using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ValTrainer.Core;

namespace ValTrainer.Game;

/// <summary>
/// Passively observes the WM_INPUT messages already delivered to Godot's own Windows window.
/// It deliberately does NOT call RegisterRawInputDevices: registering a second target for the
/// mouse usage page could replace Godot's registration and break normal gameplay input.
/// Every message is forwarded to Godot through DefSubclassProc, whether capture is enabled or not.
/// </summary>
public sealed class WindowsRawInputCapture : IDisposable
{
    const uint WmInput = 0x00FF;
    const uint RidInput = 0x10000003;
    const uint RidiDeviceName = 0x20000007;
    const uint RimTypeMouse = 0;
    const ushort MouseMoveAbsolute = 0x0001;
    const uint ErrorMarker = 0xFFFFFFFF;
    const int InitialBufferBytes = 256;
    const int MaximumBufferBytes = 4096;

    readonly Action<RawInputMouseSample> onSample;
    readonly SubclassProcedure subclassProcedure;
    readonly UIntPtr subclassId;
    readonly Dictionary<IntPtr, string?> devicePathCache = new();
    IntPtr windowHandle;
    IntPtr rawInputBuffer;
    uint rawInputBufferCapacity;
    RawAccelSettingsService.State? rawAccelSettings;
    bool attached;
    bool captureEnabled;
    bool disposed;
    long sessionStartTicks;
    int sampleIndex;
    int callbackErrors;
    int readErrors;

    public bool Available => attached;
    public bool CaptureEnabled => captureEnabled;
    public int CallbackErrors => callbackErrors;
    public int ReadErrors => readErrors;
    public string StatusMessage { get; private set; } = "";

    public WindowsRawInputCapture(
        IntPtr godotWindowHandle,
        RawAccelSettingsService.State? settings,
        Action<RawInputMouseSample> onSample)
    {
        this.onSample = onSample ?? throw new ArgumentNullException(nameof(onSample));
        rawAccelSettings = settings;
        subclassProcedure = WindowProcedure;
        subclassId = new UIntPtr(unchecked((uint)Guid.NewGuid().GetHashCode()));

        if (!OperatingSystem.IsWindows())
        {
            StatusMessage = "Windows Raw Input capture is only available on Windows.";
            return;
        }

        if (godotWindowHandle == IntPtr.Zero)
        {
            StatusMessage = "Godot did not provide a native window handle; Raw Input capture is unavailable.";
            return;
        }

        windowHandle = godotWindowHandle;
        try
        {
            rawInputBufferCapacity = InitialBufferBytes;
            rawInputBuffer = Marshal.AllocHGlobal((int)rawInputBufferCapacity);
            if (!SetWindowSubclass(windowHandle, subclassProcedure, subclassId, IntPtr.Zero))
            {
                int error = Marshal.GetLastWin32Error();
                StatusMessage = $"Could not observe Godot's WM_INPUT messages (WinError {error}).";
                Marshal.FreeHGlobal(rawInputBuffer);
                rawInputBuffer = IntPtr.Zero;
                rawInputBufferCapacity = 0;
                return;
            }

            attached = true;
            StatusMessage = "Passive WM_INPUT observer attached to the Godot window; capture starts only during a saved training session.";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
                                   or BadImageFormatException or MarshalDirectiveException)
        {
            StatusMessage = $"Windows Raw Input observer could not be installed: {ex.Message}";
            ReleaseBuffer();
        }
    }

    /// <summary>Refresh the read-only settings snapshot between runs; no driver or file writes occur.</summary>
    public void SetRawAccelSettings(RawAccelSettingsService.State? settings) =>
        rawAccelSettings = settings;

    /// <summary>
    /// Enable recording for one session. The callback is only reached for relative mouse WM_INPUT
    /// packets while ValTrainer itself owns the foreground window.
    /// </summary>
    public void SetCaptureEnabled(bool enabled, long currentSessionStartTicks = 0)
    {
        if (!attached || disposed)
        {
            captureEnabled = false;
            return;
        }

        if (enabled)
        {
            if (!captureEnabled || (currentSessionStartTicks > 0 && currentSessionStartTicks != sessionStartTicks))
            {
                if (currentSessionStartTicks > 0 && currentSessionStartTicks != sessionStartTicks)
                {
                    sampleIndex = 0;
                    callbackErrors = 0;
                    readErrors = 0;
                }
                sessionStartTicks = currentSessionStartTicks > 0
                    ? currentSessionStartTicks
                    : Stopwatch.GetTimestamp();
            }
            captureEnabled = true;
        }
        else
        {
            captureEnabled = false;
        }
    }

    IntPtr WindowProcedure(
        IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam,
        UIntPtr subclass, IntPtr referenceData)
    {
        if (message == WmInput && captureEnabled && !disposed)
        {
            try
            {
                if (ForegroundProcessIsValTrainer())
                    ReadRawInput(lParam);
            }
            catch
            {
                callbackErrors++;
                // Never let a diagnostic callback break Godot's native window message dispatch.
            }
        }

        // Critical: do not consume WM_INPUT. Godot receives the original message and keeps its normal input path.
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    bool ForegroundProcessIsValTrainer()
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        _ = GetWindowThreadProcessId(foreground, out uint processId);
        return processId == (uint)Environment.ProcessId;
    }

    void ReadRawInput(IntPtr rawInputHandle)
    {
        if (rawInputHandle == IntPtr.Zero || rawInputBuffer == IntPtr.Zero) return;

        uint headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
        uint required = 0;
        uint query = GetRawInputData(rawInputHandle, RidInput, IntPtr.Zero, ref required, headerSize);
        if (query == ErrorMarker || required < headerSize + (uint)Marshal.SizeOf<RawMouse>()
            || required > MaximumBufferBytes)
        {
            readErrors++;
            return;
        }

        EnsureBuffer(required);
        uint returned = GetRawInputData(rawInputHandle, RidInput, rawInputBuffer, ref required, headerSize);
        if (returned == ErrorMarker || returned < headerSize + (uint)Marshal.SizeOf<RawMouse>())
        {
            readErrors++;
            return;
        }

        RawInputHeader header = Marshal.PtrToStructure<RawInputHeader>(rawInputBuffer);
        if (header.Type != RimTypeMouse) return;

        RawMouse mouse = Marshal.PtrToStructure<RawMouse>(IntPtr.Add(rawInputBuffer, (int)headerSize));
        if ((mouse.Flags & MouseMoveAbsolute) != 0) return;

        if (mouse.LastX == 0 && mouse.LastY == 0 && mouse.ExtraInformation == 0) return;

        long timestamp = Stopwatch.GetTimestamp();
        string? devicePath = GetDevicePath(header.Device);
        var mapping = ResolveRawAccelDeviceConfiguration(rawAccelSettings, devicePath);
        (int candidateX, int candidateY) = DecodeRawAccelOriginalInput(mouse.ExtraInformation);
        bool hasExtraInformation = mouse.ExtraInformation != 0;

        double timeSeconds = sessionStartTicks > 0
            ? Math.Max(0, (timestamp - sessionStartTicks) / (double)Stopwatch.Frequency)
            : 0;

        onSample(new RawInputMouseSample
        {
            Index = sampleIndex++,
            MonotonicTimestampTicks = timestamp,
            MonotonicTimestampNs = QpcToNanoseconds(timestamp),
            TSeconds = timeSeconds,
            DeviceHandle = unchecked((ulong)header.Device.ToInt64()),
            DevicePath = devicePath,
            OutputDx = mouse.LastX,
            OutputDy = mouse.LastY,
            ExtraInformation = mouse.ExtraInformation,
            ForegroundProcessId = Environment.ProcessId,
            RawAccelDeviceConfigSource = mapping.Source,
            RawAccelDeviceIdMatched = mapping.DeviceMatched,
            RawAccelDeviceName = mapping.DeviceName,
            RawAccelProfileName = mapping.ProfileName,
            RawAccelDeviceDisabled = mapping.Disabled,
            RawAccelSetExtraInfoConfigured = mapping.SetExtraInfo,
            DecodedOriginalInputCandidateX = hasExtraInformation ? candidateX : null,
            DecodedOriginalInputCandidateY = hasExtraInformation ? candidateY : null,
            OriginalInputTrusted = false,
            OriginalInputTrustStatus = hasExtraInformation && mapping.SetExtraInfo == true && mapping.Disabled != true
                ? "candidate_only_user_confirmation_required"
                : hasExtraInformation
                    ? "untrusted_extra_information_configuration_not_confirmed"
                    : "no_extra_information_payload",
        });
    }

    void EnsureBuffer(uint required)
    {
        if (required <= rawInputBufferCapacity) return;
        IntPtr next = Marshal.ReAllocHGlobal(rawInputBuffer, (IntPtr)required);
        rawInputBuffer = next;
        rawInputBufferCapacity = required;
    }

    string? GetDevicePath(IntPtr deviceHandle)
    {
        if (deviceHandle == IntPtr.Zero) return null;
        if (devicePathCache.TryGetValue(deviceHandle, out string? cached)) return cached;

        uint chars = 0;
        uint first = GetRawInputDeviceInfo(deviceHandle, RidiDeviceName, IntPtr.Zero, ref chars);
        if (first == ErrorMarker || chars <= 1 || chars > 32768)
        {
            devicePathCache[deviceHandle] = null;
            return null;
        }

        var path = new StringBuilder((int)chars);
        uint result = GetRawInputDeviceInfo(deviceHandle, RidiDeviceName, path, ref chars);
        string? value = result == ErrorMarker ? null : path.ToString();
        devicePathCache[deviceHandle] = string.IsNullOrWhiteSpace(value) ? null : value;
        return devicePathCache[deviceHandle];
    }

    static long QpcToNanoseconds(long qpcTicks)
    {
        long frequency = Stopwatch.Frequency;
        if (qpcTicks <= 0 || frequency <= 0) return 0;
        long seconds = qpcTicks / frequency;
        long remainder = qpcTicks % frequency;
        return checked(seconds * 1_000_000_000L + remainder * 1_000_000_000L / frequency);
    }

    public static (int X, int Y) DecodeRawAccelOriginalInput(uint packed)
    {
        int x = unchecked((short)(packed & 0xFFFF));
        int y = unchecked((short)((packed >> 16) & 0xFFFF));
        return (x, y);
    }

    public sealed record DeviceConfiguration(
        bool Resolved,
        bool DeviceMatched,
        string Source,
        string? DeviceName,
        string? ProfileName,
        bool? Disabled,
        bool? SetExtraInfo);

    /// <summary>
    /// Resolve Raw Accel's per-device setExtraInfo configuration using the same HID interface-path
    /// prefix matching as the former recorder. The settings file is only a snapshot, not driver proof.
    /// </summary>
    public static DeviceConfiguration ResolveRawAccelDeviceConfiguration(
        RawAccelSettingsService.State? snapshot, string? rawInputDevicePath)
    {
        if (snapshot == null || snapshot.ParseStatus is not ("valid" or "valid_json_no_profiles"))
            return new(false, false, "settings_unavailable", null, null, null, null);

        string? path = NormalizeRawInputDevicePath(rawInputDevicePath);
        if (path == null)
            return new(false, false, "device_path_unavailable", null, null, null, null);

        foreach (var device in snapshot.Devices)
        {
            if (string.IsNullOrWhiteSpace(device.Id) || !RawInputPathMatchesDeviceId(path, device.Id))
                continue;

            return new(
                true,
                true,
                "per_device",
                device.Name,
                device.ProfileName,
                device.Disabled ?? snapshot.DefaultDeviceDisabled,
                device.SetExtraInfo ?? snapshot.DefaultSetExtraInfo);
        }

        return new(
            true,
            false,
            snapshot.Devices.Count > 0 ? "default_device_config_fallback" : "default_device_config",
            null,
            null,
            snapshot.DefaultDeviceDisabled,
            snapshot.DefaultSetExtraInfo);
    }

    public static string? NormalizeRawInputDevicePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string normalized = value.Trim().Replace('/', '\\').TrimEnd('\0').ToLowerInvariant();
        if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal))
            normalized = normalized[4..];
        return normalized;
    }

    public static bool RawInputPathMatchesDeviceId(string? rawInputPath, string? rawAccelDeviceId)
    {
        string? path = NormalizeRawInputDevicePath(rawInputPath);
        if (path == null || string.IsNullOrWhiteSpace(rawAccelDeviceId)) return false;

        string deviceId = rawAccelDeviceId.Trim().Replace('/', '\\').Replace('#', '\\')
            .TrimEnd('\0', '\\').ToLowerInvariant();
        string pathComponents = path.Replace('#', '\\').TrimEnd('\0', '\\');
        return pathComponents.Equals(deviceId, StringComparison.OrdinalIgnoreCase)
            || pathComponents.StartsWith(deviceId + "\\", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        captureEnabled = false;
        if (attached && windowHandle != IntPtr.Zero)
        {
            try { RemoveWindowSubclass(windowHandle, subclassProcedure, subclassId); }
            catch { }
        }
        attached = false;
        ReleaseBuffer();
        devicePathCache.Clear();
        GC.SuppressFinalize(this);
    }

    void ReleaseBuffer()
    {
        if (rawInputBuffer == IntPtr.Zero) return;
        Marshal.FreeHGlobal(rawInputBuffer);
        rawInputBuffer = IntPtr.Zero;
        rawInputBufferCapacity = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public UIntPtr WParam;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct RawMouse
    {
        [FieldOffset(0)] public ushort Flags;
        [FieldOffset(4)] public uint Buttons;
        [FieldOffset(8)] public uint RawButtons;
        [FieldOffset(12)] public int LastX;
        [FieldOffset(16)] public int LastY;
        [FieldOffset(20)] public uint ExtraInformation;
    }

    delegate IntPtr SubclassProcedure(
        IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam,
        UIntPtr subclass, IntPtr referenceData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowSubclass(
        IntPtr hwnd, SubclassProcedure procedure, UIntPtr subclassId, IntPtr referenceData);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool RemoveWindowSubclass(
        IntPtr hwnd, SubclassProcedure procedure, UIntPtr subclassId);

    [DllImport("comctl32.dll")]
    static extern IntPtr DefSubclassProc(
        IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", EntryPoint = "GetRawInputData", SetLastError = true)]
    static extern uint GetRawInputData(
        IntPtr rawInput, uint command, IntPtr data, ref uint size, uint headerSize);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetRawInputDeviceInfo(
        IntPtr device, uint command, IntPtr data, ref uint size);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetRawInputDeviceInfo(
        IntPtr device, uint command, StringBuilder data, ref uint size);
}

/// <summary>One post-driver Raw Input mouse packet observed from Windows WM_INPUT.</summary>
public sealed class RawInputMouseSample
{
    public int Index { get; init; }
    public long MonotonicTimestampTicks { get; init; }
    public long MonotonicTimestampNs { get; init; }
    public double TSeconds { get; init; }
    /// <summary>Ephemeral Windows hDevice value; use DevicePath as the stable within-system identity.</summary>
    public ulong DeviceHandle { get; init; }
    public string? DevicePath { get; init; }
    /// <summary>Post-driver RAWMOUSE lLastX/lLastY; may already include Raw Accel processing.</summary>
    public int OutputDx { get; init; }
    public int OutputDy { get; init; }
    public uint ExtraInformation { get; init; }
    public int ForegroundProcessId { get; init; }
    public string RawAccelDeviceConfigSource { get; init; } = "settings_unavailable";
    public bool RawAccelDeviceIdMatched { get; init; }
    public string? RawAccelDeviceName { get; init; }
    public string? RawAccelProfileName { get; init; }
    public bool? RawAccelDeviceDisabled { get; init; }
    public bool? RawAccelSetExtraInfoConfigured { get; init; }
    /// <summary>Decoded signed-16-bit candidate only; never trusted without device/profile confirmation.</summary>
    public int? DecodedOriginalInputCandidateX { get; init; }
    public int? DecodedOriginalInputCandidateY { get; init; }
    public bool OriginalInputTrusted { get; init; }
    public string OriginalInputTrustStatus { get; init; } = "unverified";
}
