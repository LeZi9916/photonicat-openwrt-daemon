using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Photonicat.OpenWrt.Pmu.Transport;

/// <summary>
/// Serial port implementation that talks to the PMU through POSIX termios calls.
/// </summary>
/// <remarks>
/// The port is configured as raw 8N1 without flow control, with <c>VMIN = 1</c> and
/// <c>VTIME = 0</c>, and is opened in non-blocking mode. Unsupported baud rates fall back to
/// 115200, which matches the baseline daemon.
/// </remarks>
public sealed unsafe class PosixSerialPort : ISerialPort
{
    private int _descriptor = -1;

    /// <inheritdoc />
    public bool IsOpen => _descriptor >= 0;

    /// <inheritdoc />
    public int Descriptor => _descriptor;

    /// <inheritdoc />
    public void Open(string devicePath, int baudRate)
    {
        ArgumentException.ThrowIfNullOrEmpty(devicePath);

        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("The PMU serial port is only supported on Linux.");
        }

        if (Marshal.SizeOf<Termios>() != NativeMethods.ExpectedTermiosSize)
        {
            throw new PlatformNotSupportedException(
                $"Unsupported termios layout size {Marshal.SizeOf<Termios>()}.");
        }

        Close();

        var flags = NativeMethods.OpenReadWrite | NativeMethods.OpenNoControlTerminal | NativeMethods.OpenNonBlocking;
        var descriptor = NativeMethods.Open(devicePath, flags);

        if (descriptor < 0)
        {
            throw new IOException(
                $"Failed to open serial port {devicePath} (errno {Marshal.GetLastPInvokeError()}).");
        }

        try
        {
            Configure(descriptor, baudRate);
        }
        catch
        {
            NativeMethods.Close(descriptor);
            throw;
        }

        _descriptor = descriptor;
    }

    /// <inheritdoc />
    public void Close()
    {
        if (_descriptor < 0)
        {
            return;
        }

        NativeMethods.Close(_descriptor);
        _descriptor = -1;
    }

    /// <inheritdoc />
    public int Read(Span<byte> buffer)
    {
        if (_descriptor < 0)
        {
            return -1;
        }

        nint read;

        fixed (byte* pointer = buffer)
        {
            read = NativeMethods.Read(_descriptor, pointer, (nuint)buffer.Length);
        }

        if (read >= 0)
        {
            return (int)read;
        }

        return Marshal.GetLastPInvokeError() == NativeMethods.WouldBlock ? 0 : -1;
    }

    /// <inheritdoc />
    public int Write(ReadOnlySpan<byte> buffer)
    {
        if (_descriptor < 0)
        {
            return -1;
        }

        nint written;

        fixed (byte* pointer = buffer)
        {
            written = NativeMethods.Write(_descriptor, pointer, (nuint)buffer.Length);
        }

        if (written >= 0)
        {
            return (int)written;
        }

        return Marshal.GetLastPInvokeError() == NativeMethods.WouldBlock ? 0 : -1;
    }

    /// <inheritdoc />
    public int Poll(int timeoutMilliseconds, bool waitForWritable)
    {
        if (_descriptor < 0)
        {
            return -1;
        }

        var descriptor = new PollDescriptor
        {
            Descriptor = _descriptor,
            Events = (short)(NativeMethods.PollIn | (waitForWritable ? NativeMethods.PollOut : 0)),
            Revents = 0,
        };

        int result = NativeMethods.Poll(&descriptor, 1, timeoutMilliseconds);

        if (result < 0)
        {
            return Marshal.GetLastPInvokeError() == NativeMethods.WouldBlock ? 0 : -1;
        }

        return descriptor.Revents;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Close();
    }

    private static void Configure(int descriptor, int baudRate)
    {
        if (NativeMethods.GetAttributes(descriptor, out var attributes) != 0)
        {
            throw new IOException($"Failed to read serial port attributes (errno {Marshal.GetLastPInvokeError()}).");
        }

        NativeMethods.MakeRaw(ref attributes);

        if (!NativeMethods.TryGetSpeed((uint)baudRate, out var speed))
        {
            NativeMethods.TryGetSpeed(115200, out speed);
        }

        if (NativeMethods.SetInputSpeed(ref attributes, speed) != 0 ||
            NativeMethods.SetOutputSpeed(ref attributes, speed) != 0)
        {
            throw new IOException($"Failed to set the serial port speed (errno {Marshal.GetLastPInvokeError()}).");
        }

        attributes.ControlFlags &= ~(
            NativeMethods.CharacterSizeMask |
            NativeMethods.ParityEnable |
            NativeMethods.ParityOdd |
            NativeMethods.StopBits |
            NativeMethods.HardwareFlowControl);
        attributes.ControlFlags |= NativeMethods.CharacterSize8 | NativeMethods.LocalLine | NativeMethods.ReadEnable;
        attributes.InputFlags &= ~NativeMethods.InputFlagsToClear;
        attributes.LocalFlags &= ~NativeMethods.LocalFlagsToClear;
        attributes.OutputFlags &= ~NativeMethods.OutputFlagsToClear;
        attributes.ControlCharacters[NativeMethods.VMinIndex] = 1;
        attributes.ControlCharacters[NativeMethods.VTimeIndex] = 0;

        if (NativeMethods.Flush(descriptor, NativeMethods.FlushBoth) != 0)
        {
            throw new IOException($"Failed to flush the serial port (errno {Marshal.GetLastPInvokeError()}).");
        }

        if (NativeMethods.SetAttributes(descriptor, ref attributes) != 0)
        {
            throw new IOException($"Failed to apply serial port attributes (errno {Marshal.GetLastPInvokeError()}).");
        }
    }
}
