using System;

namespace Photonicat.OpenWrt.Pmu.Protocol;

/// <summary>
/// Derives the battery percentage from the battery voltage reported by the PMU.
/// </summary>
/// <remarks>
/// The gauge averages the last <see cref="SampleCount"/> voltages, picks a curve depending on the
/// charging state and the modem power class, interpolates the percentage and applies a monotonic
/// clamp while the device runs on battery.
/// </remarks>
public sealed class BatteryGauge
{
    /// <summary>Number of voltage samples kept for the moving average.</summary>
    public const int SampleCount = 128;

    /// <summary>Scale factor applied to the percentage for callers that need two decimals.</summary>
    public const int ScaleFactor = 100;

    /// <summary>Highest value the scaled percentage can reach.</summary>
    public const int MaximumScaledPercentage = 100 * ScaleFactor;

    private readonly int[] _samples = new int[SampleCount];
    private readonly BatteryTable _chargeTable;
    private readonly BatteryTable _dischargeTable;
    private readonly BatteryTable _discharge5GTable;

    private bool _hasLastOnBattery;
    private bool _lastOnBattery;
    private int _scaledCap = MaximumScaledPercentage;
    private int _scaledPercentage;
    private double _percentage;

    /// <summary>
    /// Initializes a new instance of the <see cref="BatteryGauge"/> class.
    /// </summary>
    /// <param name="chargeTable">Curve used while the battery is charging.</param>
    /// <param name="dischargeTable">Curve used while the device runs on battery.</param>
    /// <param name="discharge5GTable">Curve used while the device runs on battery with a 5G modem.</param>
    /// <exception cref="ArgumentNullException">Thrown when one of the tables is <see langword="null"/>.</exception>
    public BatteryGauge(BatteryTable chargeTable, BatteryTable dischargeTable, BatteryTable discharge5GTable)
    {
        ArgumentNullException.ThrowIfNull(chargeTable);
        ArgumentNullException.ThrowIfNull(dischargeTable);
        ArgumentNullException.ThrowIfNull(discharge5GTable);

        _chargeTable = chargeTable;
        _dischargeTable = dischargeTable;
        _discharge5GTable = discharge5GTable;

        ResetSamples();
    }

    /// <summary>Gets the unclamped percentage of the last update, in the range 0 to 100.</summary>
    public double Percentage => _percentage;

    /// <summary>
    /// Gets the scaled percentage of the last update, in the range 0 to <see cref="MaximumScaledPercentage"/>.
    /// While the device runs on battery the value never increases.
    /// </summary>
    public int ScaledPercentage => _scaledPercentage;

    /// <summary>Gets the averaged battery voltage of the last update in millivolts.</summary>
    public int AverageVoltageMillivolts { get; private set; }

    /// <summary>
    /// Adds a voltage sample and recomputes the percentage.
    /// </summary>
    /// <param name="batteryVoltageMillivolts">Raw battery voltage reported by the PMU.</param>
    /// <param name="onBattery">Whether the device currently runs on battery.</param>
    /// <param name="modemPowerClass">Modem power class; values of 2 or more select the 5G curve.</param>
    /// <returns>The unclamped percentage in the range 0 to 100.</returns>
    public double Update(ushort batteryVoltageMillivolts, bool onBattery, int modemPowerClass)
    {
        if (_hasLastOnBattery && _lastOnBattery != onBattery)
        {
            ResetSamples();
        }

        _hasLastOnBattery = true;
        _lastOnBattery = onBattery;

        AddSample(batteryVoltageMillivolts);
        AverageVoltageMillivolts = ComputeAverage(batteryVoltageMillivolts);

        var table = SelectTable(onBattery, modemPowerClass);
        _percentage = Interpolate(table, AverageVoltageMillivolts);

        var scaled = (int)(_percentage * ScaleFactor);

        if (onBattery)
        {
            if (scaled < _scaledCap)
            {
                _scaledCap = scaled;
                _scaledPercentage = scaled;
            }
            else
            {
                _scaledPercentage = _scaledCap;
            }
        }
        else
        {
            _scaledCap = MaximumScaledPercentage;
            _scaledPercentage = scaled;
        }

        return _percentage;
    }

    /// <summary>
    /// Discards every collected voltage sample and the monotonic clamp.
    /// </summary>
    public void Reset()
    {
        ResetSamples();
        _hasLastOnBattery = false;
        _scaledCap = MaximumScaledPercentage;
        _scaledPercentage = 0;
        _percentage = 0;
        AverageVoltageMillivolts = 0;
    }

    private static double Interpolate(BatteryTable table, int averageVoltage)
    {
        if (averageVoltage > table[0])
        {
            return 100.0;
        }

        if (averageVoltage <= table[BatteryTable.EntryCount - 1])
        {
            return 0.0;
        }

        for (var index = 0; index < BatteryTable.EntryCount - 1; index++)
        {
            var upper = table[index];
            var lower = table[index + 1];

            if (averageVoltage >= lower)
            {
                return 90.0 - (10 * index) + ((averageVoltage - lower) * 10.0 / (upper - lower));
            }
        }

        return 0.0;
    }

    private BatteryTable SelectTable(bool onBattery, int modemPowerClass)
    {
        if (!onBattery)
        {
            return _chargeTable;
        }

        return modemPowerClass >= 2 ? _discharge5GTable : _dischargeTable;
    }

    private void AddSample(int voltage)
    {
        var index = Array.IndexOf(_samples, -1);

        if (index < 0)
        {
            Array.Copy(_samples, 1, _samples, 0, SampleCount - 1);
            index = SampleCount - 1;
        }

        _samples[index] = voltage;
    }

    private int ComputeAverage(int fallback)
    {
        long sum = 0;
        var count = 0;

        foreach (var sample in _samples)
        {
            if (sample < 0)
            {
                continue;
            }

            sum += sample;
            count++;
        }

        return count > 0 ? (int)(sum / count) : fallback;
    }

    private void ResetSamples()
    {
        Array.Fill(_samples, -1);
    }
}
