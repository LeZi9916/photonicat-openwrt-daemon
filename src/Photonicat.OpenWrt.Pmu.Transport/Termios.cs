using System;
using System.Runtime.InteropServices;

namespace Photonicat.OpenWrt.Pmu.Transport;

/// <summary>
/// Termios attribute block used by the POSIX serial port implementation.
/// </summary>
/// <remarks>
/// The layout matches the generic Linux <c>struct termios</c>: four flag words, the line
/// discipline byte, nineteen control characters and the input and output speeds. The expected
/// size is asserted at run time because the layout is architecture specific.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Termios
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

    /// <summary>Control characters.</summary>
    public fixed byte ControlCharacters[NativeMethods.ControlCharacterCount];

    /// <summary>Input speed.</summary>
    public uint InputSpeed;

    /// <summary>Output speed.</summary>
    public uint OutputSpeed;
}
