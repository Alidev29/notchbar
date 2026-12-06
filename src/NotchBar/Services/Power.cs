using System.Runtime.InteropServices;

namespace NotchBar.Services;

/// <summary>Laptop battery: one cheap Windows call, read every few seconds.</summary>
internal static class Power
{
    public readonly record struct Battery(bool Present, int Percent, bool Charging);

    public static Battery Read()
    {
        if (!GetSystemPowerStatus(out var s)) return default;
        bool present = s.BatteryFlag != 255 && (s.BatteryFlag & 128) == 0 && s.BatteryLifePercent <= 100;
        if (!present) return default;
        bool charging = (s.BatteryFlag & 8) != 0 || (s.ACLineStatus == 1 && s.BatteryLifePercent < 100);
        return new Battery(true, s.BatteryLifePercent, charging);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
}
