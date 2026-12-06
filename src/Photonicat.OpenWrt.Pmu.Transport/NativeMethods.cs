using System;
using System.Runtime.InteropServices;

namespace Photonicat.OpenWrt.Pmu.Transport;

/// <summary>
/// Termios attribute block as defined by the Linux kernel ABI.
/// </summary>
/// <remarks>
/// The kernel layout is identical for every libc on the same architecture, which is why the port
/// uses <c>TCGETS</c> and <c>TCSETS</c> instead of the libc helpers: glibc mirrors this layout,
/// while musl uses a different one (32 control characters plus private speed fields) and converts
/// internally. The block is 44 bytes: four flag words, the line discipline, nineteen control
/// characters and the two speed fields.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct KernelTermios
{
    /// <summary>Input mode flags.</summary>
    public uint InputFlags;

    /// <summary>Output mode flags.</summary>
    public uint OutputFlags;

    /// <summary>Control mode flags.</summary>
    public uint ControlFlags;

    /// <summary>Local mode flags.</summary>
    public uint LocalFlags;

    /// <summary>Line discipline.</summary>
    public byte Line;

    /// <summary>Control characters; the kernel defines nineteen of them.</summary>
    public fixed byte ControlCharacters[NativeMethods.KernelControlCharacterCount];

    /// <summary>Input speed.</summary>
    public uint InputSpeed;

    /// <summary>Output speed.</summary>
    public uint OutputSpeed;
}

/// <summary>
/// P/Invoke declarations for the POSIX functions used by the serial port implementation.
/// </summary>
internal static partial class NativeMethods
{
    /// <summary>Number of control characters in the kernel termios block.</summary>
    internal const int KernelControlCharacterCount = 19;

    /// <summary>Expected size of <see cref="KernelTermios"/>.</summary>
    internal const int ExpectedTermiosSize = 44;

    /// <summary>Index of the minimum read character count in the control character array.</summary>
    internal const int VMinIndex = 6;

    /// <summary>Index of the read timeout in the control character array.</summary>
    internal const int VTimeIndex = 5;

    /// <summary>Open for reading and writing.</summary>
    internal const int OpenReadWrite = 0x02;

    /// <summary>Do not make the device the controlling terminal.</summary>
    internal const int OpenNoControlTerminal = 0x100;

    /// <summary>Open in non-blocking mode.</summary>
    internal const int OpenNonBlocking = 0x800;

    /// <summary>Discard both the input and the output buffer.</summary>
    internal const int FlushBoth = 2;

    /// <summary>Poll event: data is available for reading.</summary>
    internal const short PollIn = 0x01;

    /// <summary>Poll event: the descriptor is writable.</summary>
    internal const short PollOut = 0x04;

    /// <summary>Error number returned when an operation would block.</summary>
    internal const int WouldBlock = 11;

    /// <summary>Mask of the baud rate bits in the control flags.</summary>
    internal const uint BaudRateMask = 0x100F;

    /// <summary>Character size mask of the control flags.</summary>
    internal const uint CharacterSizeMask = 0x30;

    /// <summary>Eight bit characters.</summary>
    internal const uint CharacterSize8 = 0x30;

    /// <summary>Parity enable bit of the control flags.</summary>
    internal const uint ParityEnable = 0x100;

    /// <summary>Odd parity bit of the control flags.</summary>
    internal const uint ParityOdd = 0x200;

    /// <summary>Two stop bits instead of one.</summary>
    internal const uint StopBits = 0x40;

    /// <summary>Hardware flow control bit of the control flags.</summary>
    internal const uint HardwareFlowControl = 0x80000000;

    /// <summary>Ignore the modem control lines.</summary>
    internal const uint LocalLine = 0x800;

    /// <summary>Enable the receiver.</summary>
    internal const uint ReadEnable = 0x80;

    /// <summary>Input flags cleared by the PMU port configuration.</summary>
    internal const uint InputFlagsToClear =
        0x01 | 0x02 | 0x08 | 0x20 | 0x40 | 0x80 | 0x100 | 0x400 | 0x800 | 0x1000;

    /// <summary>Local flags cleared by the PMU port configuration.</summary>
    internal const uint LocalFlagsToClear = 0x01 | 0x02 | 0x08 | 0x40 | 0x8000;

    /// <summary>Output flags cleared by the PMU port configuration.</summary>
    internal const uint OutputFlagsToClear = 0x01;

    /// <summary>Request code that reads the termios attributes.</summary>
    internal const nuint GetTermiosRequest = 0x5401;

    /// <summary>Request code that writes the termios attributes.</summary>
    internal const nuint SetTermiosRequest = 0x5402;

    /// <summary>
    /// Opens a file descriptor.
    /// </summary>
    /// <param name="path">Path of the device.</param>
    /// <param name="flags">Open flags.</param>
    /// <returns>The file descriptor, or a negative value on error.</returns>
    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int Open(string path, int flags);

    /// <summary>
    /// Closes a file descriptor.
    /// </summary>
    /// <param name="descriptor">Descriptor to close.</param>
    /// <returns>Zero on success, or a negative value on error.</returns>
    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    internal static partial int Close(int descriptor);

    /// <summary>
    /// Reads from a file descriptor.
    /// </summary>
    /// <param name="descriptor">Descriptor to read from.</param>
    /// <param name="buffer">Buffer that receives the bytes.</param>
    /// <param name="count">Maximum number of bytes to read.</param>
    /// <returns>The number of bytes read, or a negative value on error.</returns>
    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    internal static unsafe partial nint Read(int descriptor, byte* buffer, nuint count);

    /// <summary>
    /// Writes to a file descriptor.
    /// </summary>
    /// <param name="descriptor">Descriptor to write to.</param>
    /// <param name="buffer">Bytes to write.</param>
    /// <param name="count">Number of bytes to write.</param>
    /// <returns>The number of bytes written, or a negative value on error.</returns>
    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    internal static unsafe partial nint Write(int descriptor, byte* buffer, nuint count);

    /// <summary>
    /// Waits for readiness of one or more descriptors.
    /// </summary>
    /// <param name="descriptors">Descriptors to poll.</param>
    /// <param name="count">Number of descriptors.</param>
    /// <param name="timeoutMilliseconds">Timeout in milliseconds.</param>
    /// <returns>The number of ready descriptors, zero on timeout, or a negative value on error.</returns>
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    internal static unsafe partial int Poll(PollDescriptor* descriptors, nuint count, int timeoutMilliseconds);

    /// <summary>
    /// Performs a device control operation.
    /// </summary>
    /// <param name="descriptor">Descriptor to operate on.</param>
    /// <param name="request">Request code.</param>
    /// <param name="termios">Termios block passed to the kernel.</param>
    /// <returns>Zero on success, or a negative value on error.</returns>
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    internal static partial int IoctlTermios(int descriptor, nuint request, ref KernelTermios termios);

    /// <summary>
    /// Discards buffered data.
    /// </summary>
    /// <param name="descriptor">Descriptor to flush.</param>
    /// <param name="queue">Queues to flush.</param>
    /// <returns>Zero on success, or a negative value on error.</returns>
    [LibraryImport("libc", EntryPoint = "tcflush", SetLastError = true)]
    internal static partial int Flush(int descriptor, int queue);

    /// <summary>
    /// Translates a baud rate into the kernel speed constant.
    /// </summary>
    /// <param name="baudRate">Baud rate to translate.</param>
    /// <param name="speed">Receives the speed constant when the rate is supported.</param>
    /// <returns><see langword="true"/> when the baud rate is supported.</returns>
    internal static bool TryGetSpeed(uint baudRate, out uint speed)
    {
        switch (baudRate)
        {
            case 4800:
                speed = 12;
                return true;
            case 9600:
                speed = 13;
                return true;
            case 19200:
                speed = 14;
                return true;
            case 38400:
                speed = 15;
                return true;
            case 57600:
                speed = 4097;
                return true;
            case 115200:
                speed = 4098;
                return true;
            default:
                speed = 0;
                return false;
        }
    }
}

/// <summary>
/// Descriptor entry of a <c>poll</c> call.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PollDescriptor
{
    /// <summary>Descriptor to poll.</summary>
    public int Descriptor;

    /// <summary>Events to wait for.</summary>
    public short Events;

    /// <summary>Events that occurred.</summary>
    public short Revents;
}
