using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.System.Performance;
using Windows.Win32.System.Power;

namespace NeonSift.Engine.Power;

/// <summary>
/// Power source from <c>GetSystemPowerStatus</c>; thermal state from the "Thermal Zone
/// Information" performance counters, which need no elevation and no WMI. Windows reports
/// there, per thermal zone, the share of the processor it currently allows ("% Passive
/// Limit": 100 unless it is cooling the machine by slowing it).
/// </summary>
[SupportedOSPlatform("windows6.1")]
internal sealed unsafe class WindowsPowerProbe : IPowerProbe, IDisposable
{
    private const string PassiveLimitCounter = @"\Thermal Zone Information(*)\% Passive Limit";
    private const string TemperatureCounter = @"\Thermal Zone Information(*)\Temperature";
    private const byte BatterySaverOn = 1;
    private const byte AcOffline = 0;

    private readonly Lock _gate = new();
    private PDH_HQUERY _query;
    private PDH_HCOUNTER _passiveLimit;
    private PDH_HCOUNTER _temperature;
    private bool _noThermalZones;
    private bool _disposed;

    public PowerReading Read()
    {
        if (!PInvoke.GetSystemPowerStatus(out var status))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        // "Unknown" (255) is what a machine without a battery may say: mains.
        var source = status.ACLineStatus != AcOffline ? PowerSource.Mains
            : status.SystemStatusFlag == BatterySaverOn ? PowerSource.BatterySaver
            : PowerSource.Battery;

        return new PowerReading(source, PassiveLimit());
    }

    private int? PassiveLimit()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_noThermalZones || !Open() || PInvoke.PdhCollectQueryData(_query) != 0)
            {
                return null;
            }

            // Some firmware lists zones that measure nothing: temperature zero, and a limit
            // of zero that would read as "stop everything". Only zones with a temperature count.
            var temperatures = Values(_temperature);
            int? lowest = null;
            foreach (var (zone, limit) in Values(_passiveLimit))
            {
                if (temperatures.GetValueOrDefault(zone) > 0 && limit is > 0 and <= 100 && (lowest is null || limit < lowest))
                {
                    lowest = limit;
                }
            }

            return lowest;
        }
    }

    private bool Open()
    {
        if (_query != default)
        {
            return true;
        }

        if (PInvoke.PdhOpenQuery(null, 0, out var query) != 0)
        {
            _noThermalZones = true;
            return false;
        }

        if (PInvoke.PdhAddEnglishCounter(query, PassiveLimitCounter, 0, out var limit) != 0 ||
            PInvoke.PdhAddEnglishCounter(query, TemperatureCounter, 0, out var temperature) != 0)
        {
            // No such counters on this machine (a desktop, a virtual machine).
            _ = PInvoke.PdhCloseQuery(query);
            _noThermalZones = true;
            return false;
        }

        (_query, _passiveLimit, _temperature) = (query, limit, temperature);
        return true;
    }

    private static Dictionary<string, int> Values(PDH_HCOUNTER counter)
    {
        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        uint bytes = 0, count = 0;
        var status = PInvoke.PdhGetFormattedCounterArray(counter, PDH_FMT.PDH_FMT_LONG, &bytes, &count, null);
        if (status != PInvoke.PDH_MORE_DATA || bytes == 0)
        {
            return values;
        }

        var buffer = (PDH_FMT_COUNTERVALUE_ITEM_W*)NativeMemory.Alloc(bytes);
        try
        {
            if (PInvoke.PdhGetFormattedCounterArray(counter, PDH_FMT.PDH_FMT_LONG, &bytes, &count, buffer) != 0)
            {
                return values;
            }

            for (var i = 0; i < count; i++)
            {
                ref var item = ref buffer[i];
                if (item.FmtValue.CStatus is PInvoke.PDH_CSTATUS_VALID_DATA or PInvoke.PDH_CSTATUS_NEW_DATA)
                {
                    values[item.szName.ToString()] = item.FmtValue.Anonymous.longValue;
                }
            }

            return values;
        }
        finally
        {
            NativeMemory.Free(buffer);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _disposed = true;
                if (_query != default)
                {
                    _ = PInvoke.PdhCloseQuery(_query);
                    _query = default;
                }
            }
        }
    }
}
