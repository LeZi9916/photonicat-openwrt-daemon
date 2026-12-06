using System;
using System.IO;

namespace Photonicat.OpenWrt.Pmu.Transport;

/// <summary>
/// Abstraction of the serial port connected to the PMU.
/// </summary>
/// <remarks>
/// The abstraction exists so that the link state machine can be tested without hardware. The
/// production implementation is <see cref="PosixSerialPort"/>.
/// </remarks>
public interface ISerialPort : IDisposable
{
    /// <summary>Gets a value indicating whether the port is currently open.</summary>
    bool IsOpen { get; }

    /// <summary>Gets the file descriptor of the open port, or -1 when the port is closed.</summary>
    int Descriptor { get; }

    /// <summary>
    /// Opens the serial port and applies the raw 8N1 configuration used by the PMU.
    /// </summary>
    /// <param name="devicePath">Path of the serial device, for example <c>/dev/ttyS4</c>.</param>
    /// <param name="baudRate">Baud rate to configure.</param>
    /// <exception cref="IOException">Thrown when the device cannot be opened or configured.</exception>
    /// <exception cref="PlatformNotSupportedException">Thrown on platforms without POSIX termios support.</exception>
    void Open(string devicePath, int baudRate);

    /// <summary>
    /// Closes the port. Closing an already closed port has no effect.
    /// </summary>
    void Close();

    /// <summary>
    /// Reads the bytes that are currently available.
    /// </summary>
    /// <param name="buffer">Buffer that receives the bytes.</param>
    /// <returns>
    /// The number of bytes read, zero when no data is available right now, or a negative value on error.
    /// </returns>
    int Read(Span<byte> buffer);

    /// <summary>
    /// Writes bytes to the port without blocking.
    /// </summary>
    /// <param name="buffer">Bytes to write.</param>
    /// <returns>
    /// The number of bytes written, zero when the port would block, or a negative value on error.
    /// </returns>
    int Write(ReadOnlySpan<byte> buffer);

    /// <summary>
    /// Waits until the port becomes readable or writable, or until the timeout expires.
    /// </summary>
    /// <param name="timeoutMilliseconds">Maximum time to wait in milliseconds.</param>
    /// <param name="waitForWritable">Whether the call should also return when the port becomes writable.</param>
    /// <returns>
    /// A bit mask of the poll events that occurred, zero on timeout, or a negative value on error.
    /// </returns>
    int Poll(int timeoutMilliseconds, bool waitForWritable);
}
