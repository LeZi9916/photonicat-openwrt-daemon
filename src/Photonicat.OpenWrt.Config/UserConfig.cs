using System;
using System.Collections.Generic;
using System.IO;

namespace Photonicat.OpenWrt.Config;

/// <summary>
/// Contents of <c>/etc/pcat-manager-userdata.conf</c>, the configuration the daemon also writes.
/// </summary>
/// <remarks>
/// Saving rewrites the whole file, exactly like the baseline daemon, so comments and keys the
/// daemon does not know about are lost. The removed <c>[Modem]</c> section is therefore dropped on
/// the next save; see <c>docs/operations.md</c> for the migration note.
/// </remarks>
public sealed class UserConfig
{
    /// <summary>Default path of the user configuration file.</summary>
    public const string DefaultPath = "/etc/pcat-manager-userdata.conf";

    private const string ScheduleSection = "Schedule";
    private const string GeneralSection = "General";

    private readonly List<PowerScheduleEntry> _schedule = [];

    /// <summary>Gets a value indicating whether the file could be read.</summary>
    public bool IsValid { get; private set; }

    /// <summary>Gets a value indicating whether the configuration has unsaved changes.</summary>
    public bool IsDirty { get; private set; }

    /// <summary>Gets the power schedule entries in file order.</summary>
    public IReadOnlyList<PowerScheduleEntry> Schedule => _schedule;

    /// <summary>Gets a value indicating whether the device powers on automatically when a charger is connected.</summary>
    public bool ChargerOnAutoStart { get; private set; }

    /// <summary>Gets the number of seconds after which the device shuts down again in charger auto start mode.</summary>
    public int ChargerOnAutoStartTimeout { get; private set; }

    /// <summary>
    /// Reads the user configuration from disk.
    /// </summary>
    /// <param name="path">Path of the user configuration file.</param>
    /// <returns>
    /// The parsed configuration, or a configuration with default values when the file cannot be read.
    /// </returns>
    public static UserConfig Load(string path)
    {
        KeyFile keyFile;

        try
        {
            keyFile = KeyFile.Load(path);
        }
        catch (IOException)
        {
            return new UserConfig();
        }
        catch (UnauthorizedAccessException)
        {
            return new UserConfig();
        }

        return FromKeyFile(keyFile);
    }

    /// <summary>
    /// Builds the user configuration from an already parsed key file.
    /// </summary>
    /// <param name="keyFile">Key file holding the configuration.</param>
    /// <returns>The parsed configuration.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="keyFile"/> is <see langword="null"/>.</exception>
    public static UserConfig FromKeyFile(KeyFile keyFile)
    {
        ArgumentNullException.ThrowIfNull(keyFile);

        var config = new UserConfig
        {
            ChargerOnAutoStart = keyFile.GetInteger(GeneralSection, "ChargerOnAutoStart") != 0,
            ChargerOnAutoStartTimeout = keyFile.GetInteger(GeneralSection, "ChargerOnAutoStartTimeout"),
            IsValid = true,
        };

        for (var index = 0; ; index++)
        {
            var enableKey = $"EnableBits{index}";

            if (!keyFile.HasKey(ScheduleSection, enableKey))
            {
                break;
            }

            var enableBits = keyFile.GetInteger(ScheduleSection, enableKey);
            var date = keyFile.GetInteger(ScheduleSection, $"Date{index}");
            var time = keyFile.GetInteger(ScheduleSection, $"Time{index}");

            config._schedule.Add(new PowerScheduleEntry
            {
                Enabled = (enableBits & (int)ScheduleEnableBits.Minute) != 0,
                EnableBits = (ScheduleEnableBits)(enableBits & 0xFF),
                Action = keyFile.GetInteger(ScheduleSection, $"Action{index}") != 0,
                Year = (short)(date / 10000 % 10000),
                Month = (byte)(date / 100 % 100),
                Day = (byte)(date % 100),
                Hour = (byte)(time / 100 % 100),
                Minute = (byte)(time % 100),
                DayOfWeekBits = (byte)(keyFile.GetInteger(ScheduleSection, $"DOWBits{index}") & 0xFF),
            });
        }

        return config;
    }

    /// <summary>
    /// Replaces the whole schedule.
    /// </summary>
    /// <param name="entries">Entries that become the new schedule.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="entries"/> is <see langword="null"/>.</exception>
    public void ReplaceSchedule(IEnumerable<PowerScheduleEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        _schedule.Clear();
        _schedule.AddRange(entries);
        IsDirty = true;
    }

    /// <summary>
    /// Sets whether the device powers on automatically when a charger is connected.
    /// </summary>
    /// <param name="state">New state of the feature.</param>
    public void SetChargerOnAutoStart(bool state)
    {
        if (ChargerOnAutoStart == state)
        {
            return;
        }

        ChargerOnAutoStart = state;
        IsDirty = true;
    }

    /// <summary>
    /// Sets the shutdown timeout of the charger auto start feature.
    /// </summary>
    /// <param name="timeout">Timeout in seconds.</param>
    public void SetChargerOnAutoStartTimeout(int timeout)
    {
        if (ChargerOnAutoStartTimeout == timeout)
        {
            return;
        }

        ChargerOnAutoStartTimeout = timeout;
        IsDirty = true;
    }

    /// <summary>
    /// Renders the configuration as a key file.
    /// </summary>
    /// <returns>The rendered key file.</returns>
    public KeyFile ToKeyFile()
    {
        var keyFile = new KeyFile();

        for (var index = 0; index < _schedule.Count; index++)
        {
            var entry = _schedule[index];
            var date = (entry.Year * 10000) + (entry.Month * 100) + entry.Day;
            var time = (entry.Hour * 100) + entry.Minute;

            keyFile.SetInteger(ScheduleSection, $"EnableBits{index}", (int)entry.EnableBits);
            keyFile.SetInteger(ScheduleSection, $"Date{index}", date);
            keyFile.SetInteger(ScheduleSection, $"Time{index}", time);
            keyFile.SetInteger(ScheduleSection, $"DOWBits{index}", entry.DayOfWeekBits);
            keyFile.SetInteger(ScheduleSection, $"Action{index}", entry.Action ? 1 : 0);
        }

        keyFile.SetInteger(GeneralSection, "ChargerOnAutoStart", ChargerOnAutoStart ? 1 : 0);
        keyFile.SetInteger(GeneralSection, "ChargerOnAutoStartTimeout", ChargerOnAutoStartTimeout);

        return keyFile;
    }

    /// <summary>
    /// Writes the configuration to disk when it has unsaved changes.
    /// </summary>
    /// <param name="path">Path of the user configuration file.</param>
    /// <returns><see langword="true"/> when the file is up to date or was written successfully.</returns>
    public bool Save(string path)
    {
        if (!IsDirty)
        {
            return true;
        }

        try
        {
            File.WriteAllText(path, ToKeyFile().ToText());
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        IsDirty = false;
        return true;
    }
}
